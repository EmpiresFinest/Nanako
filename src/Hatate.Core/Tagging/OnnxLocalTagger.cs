using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Newtonsoft.Json.Linq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Hatate.Tagging
{
	/// <summary>
	/// Native ONNX Runtime implementation of <see cref="ILocalTagger"/>. Loads WD14/
	/// Camie/PixAI-style ONNX (or .ort) taggers in-process and predicts tags directly
	/// from image pixels. Preprocessing and tag decoding mirror Hydrui's implementation
	/// so its model releases work unchanged. Sessions are loaded once and cached.
	/// </summary>
	public sealed class OnnxLocalTagger : ILocalTagger
	{
		private static readonly HashSet<string> Kaomoji = new HashSet<string> {
			"0_0","(o)_(o)","+_+","+_-","._.","<o>_<o>","<|>_<|>","=_=",">_<","3_3",
			"6_9",">_o","@_@","^_^","o_o","u_u","x_x","|_|","||_||"
		};

		private readonly object gate = new object();
		private readonly Dictionary<string, LoadedModel> cache = new Dictionary<string, LoadedModel>();

		private List<TagModel> models;

		public IReadOnlyList<TagModel> AvailableModels
		{
			get
			{
				if (this.models == null) {
					this.RefreshModels();
				}

				return this.models;
			}
		}

		public void RefreshModels()
		{
			this.models = TagModel.Scan(App.ModelsDirectory);
		}

		public Task<IReadOnlyList<PredictedTag>> TagAsync(Stream image, string modelFolderName, double threshold, CancellationToken ct = default)
		{
			// Read the image bytes up front (cheap) so the heavy CPU work can run off the
			// request thread.
			byte[] bytes;
			using (var ms = new MemoryStream()) {
				image.CopyTo(ms);
				bytes = ms.ToArray();
			}

			return Task.Run(() => Tag(bytes, modelFolderName, (float)threshold, ct), ct);
		}

		private IReadOnlyList<PredictedTag> Tag(byte[] imageBytes, string modelFolderName, float threshold, CancellationToken ct)
		{
			LoadedModel model = this.Acquire(modelFolderName);

			try {
				ct.ThrowIfCancellationRequested();

				DenseTensor<float> input = Preprocess(imageBytes, model);

				using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
					model.Session.Run(new[] { NamedOnnxValue.CreateFromTensor(model.InputName, input) });

				float[] confidences = SelectOutput(model, results);

				return Decode(model, confidences, threshold);
			} finally {
				this.Release(model);
			}
		}

		/*
		============================================
		Model loading / caching
		============================================
		*/

		/// <summary>
		/// A loaded model holds its whole network in RAM (a large tagger is well over a
		/// gigabyte), so only ONE is kept: loading another releases the previous one, and
		/// a model nobody has used for <see cref="IdleUnloadAfter"/> is unloaded until it's
		/// needed again. Sessions are reference-counted so a model is never disposed while
		/// a prediction is still running on it.
		/// </summary>
		public static readonly TimeSpan IdleUnloadAfter = TimeSpan.FromMinutes(10);

		private Timer idleTimer;

		public string LoadedModelName
		{
			get { lock (this.gate) { return this.cache.Keys.FirstOrDefault(); } }
		}

		public void Unload()
		{
			lock (this.gate) {
				this.EvictAllExcept(null);
			}
		}

		private LoadedModel Acquire(string folderName)
		{
			lock (this.gate) {
				if (!this.cache.TryGetValue(folderName, out LoadedModel model)) {
					TagModel meta = this.FindModel(folderName);

					if (meta == null) {
						throw new InvalidOperationException($"AI model '{folderName}' is not installed in {App.ModelsDirectory}.");
					}

					// Free the previous model BEFORE loading the next, so switching models
					// doesn't briefly need room for both.
					this.EvictAllExcept(null);

					model = LoadedModel.Create(meta);
					this.cache[folderName] = model;

					if (this.idleTimer == null) {
						this.idleTimer = new Timer(_ => this.UnloadIfIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
					}
				}

				model.InUse++;
				model.LastUsedUtc = DateTime.UtcNow;

				return model;
			}
		}

		private void Release(LoadedModel model)
		{
			lock (this.gate) {
				model.InUse--;
				model.LastUsedUtc = DateTime.UtcNow;

				if (model.Evicted && model.InUse == 0) {
					model.Dispose();
				}
			}
		}

		private void UnloadIfIdle()
		{
			lock (this.gate) {
				foreach (var pair in this.cache.ToList()) {
					if (pair.Value.InUse == 0 && DateTime.UtcNow - pair.Value.LastUsedUtc >= IdleUnloadAfter) {
						this.cache.Remove(pair.Key);
						pair.Value.Evicted = true;
						pair.Value.Dispose();
					}
				}
			}
		}

		/// <summary>Drop every cached model except <paramref name="keep"/>. Caller holds the gate.</summary>
		private void EvictAllExcept(string keep)
		{
			foreach (var pair in this.cache.ToList()) {
				if (keep != null && string.Equals(pair.Key, keep, StringComparison.OrdinalIgnoreCase)) {
					continue;
				}

				this.cache.Remove(pair.Key);
				pair.Value.Evicted = true;

				// A prediction still running on it disposes it in Release().
				if (pair.Value.InUse == 0) {
					pair.Value.Dispose();
				}
			}
		}

		private TagModel FindModel(string folderName)
		{
			foreach (TagModel m in this.AvailableModels) {
				if (string.Equals(m.FolderName, folderName, StringComparison.OrdinalIgnoreCase)) {
					return m;
				}
			}

			return null;
		}

		/*
		============================================
		Preprocessing (Hydrui parity)
		============================================
		*/

		private static DenseTensor<float> Preprocess(byte[] bytes, LoadedModel model)
		{
			int target = model.TargetSize;

			// Shrink BEFORE padding: a 6000px image used to be decoded, copied twice and
			// padded to a 6000px square (~300 MB of pixels) only to be resized to ~448px.
			// Decoding straight to the target size (JPEG even decodes at reduced scale) and
			// padding the small result gives the same tensor for a fraction of the memory.
			// Fully qualified: "Image" alone would bind to our own Hatate.Image model.
			using SixLabors.ImageSharp.Image<Rgba32> img = LoadFitting(bytes, target);

			// Flatten any transparency onto white (matches drawing over a white canvas).
			img.Mutate(c => c.BackgroundColor(Color.White));

			if (img.Width > target || img.Height > target) {
				img.Mutate(c => c.Resize(new ResizeOptions {
					Mode = ResizeMode.Max,
					Size = new Size(target, target),
					Sampler = KnownResamplers.Bicubic,
				}));
			}

			// Center on a white target-sized square (smaller images are NOT upscaled).
			using var square = new SixLabors.ImageSharp.Image<Rgb24>(target, target, new Rgb24(255, 255, 255));
			int left = (target - img.Width) / 2;
			int top = (target - img.Height) / 2;

			using (SixLabors.ImageSharp.Image<Rgb24> rgb = img.CloneAs<Rgb24>()) {
				square.Mutate(c => c.DrawImage(rgb, new Point(left, top), 1f));
			}

			DenseTensor<float> tensor = model.Nchw
				? new DenseTensor<float>(new[] { 1, 3, target, target })
				: new DenseTensor<float>(new[] { 1, target, target, 3 });

			bool flipBgr = model.FlipBgr;
			bool normalize = model.Nchw; // NCHW models here lack preprocessing nodes; NHWC ones expect raw 0..255.

			square.ProcessPixelRows(accessor =>
			{
				for (int y = 0; y < target; y++) {
					Span<Rgb24> row = accessor.GetRowSpan(y);

					for (int x = 0; x < target; x++) {
						Rgb24 p = row[x];

						float r = p.R;
						float g = p.G;
						float b = p.B;

						if (model.Nchw) {
							// Planar CHW. flipBgr (cl_tagger "input0") swaps channel order.
							float c0 = flipBgr ? b : r;
							float c2 = flipBgr ? r : b;

							tensor[0, 0, y, x] = normalize ? (c0 - 127.5f) / 127.5f : c0;
							tensor[0, 1, y, x] = normalize ? (g - 127.5f) / 127.5f : g;
							tensor[0, 2, y, x] = normalize ? (c2 - 127.5f) / 127.5f : c2;
						} else {
							// Interleaved HWC, raw BGR 0..255 (model preprocesses internally).
							tensor[0, y, x, 0] = b;
							tensor[0, y, x, 1] = g;
							tensor[0, y, x, 2] = r;
						}
					}
				}
			});

			return tensor;
		}

		/// <summary>Decode an image no larger than maxEdge on its longest side.</summary>
		private static SixLabors.ImageSharp.Image<Rgba32> LoadFitting(byte[] bytes, int maxEdge)
		{
			var options = new SixLabors.ImageSharp.Formats.DecoderOptions();

			try {
				ImageInfo info = SixLabors.ImageSharp.Image.Identify(bytes);

				if (info.Width > maxEdge || info.Height > maxEdge) {
					options = new SixLabors.ImageSharp.Formats.DecoderOptions {
						TargetSize = new Size(maxEdge, maxEdge),
						Sampler = KnownResamplers.Bicubic,
					};
				}
			} catch {
				// Let Load report the real problem.
			}

			return SixLabors.ImageSharp.Image.Load<Rgba32>(options, bytes);
		}

		/*
		============================================
		Output selection + decoding
		============================================
		*/

		private static float[] SelectOutput(LoadedModel model, IReadOnlyCollection<DisposableNamedOnnxValue> results)
		{
			// Prefer known sigmoid-confidence output names, else the last float tensor.
			foreach (string name in new[] { "refined_predictions", "predictions_sigmoid", "prediction" }) {
				DisposableNamedOnnxValue hit = results.FirstOrDefault(r => r.Name == name);
				if (hit != null) {
					return hit.AsEnumerable<float>().ToArray();
				}
			}

			DisposableNamedOnnxValue last = results.LastOrDefault();
			if (last == null) {
				throw new InvalidOperationException("Model produced no outputs.");
			}

			return last.AsEnumerable<float>().ToArray();
		}

		private static IReadOnlyList<PredictedTag> Decode(LoadedModel model, float[] confidences, float threshold)
		{
			var hits = new List<PredictedTag>();
			List<DecodedTag> tags = model.Tags;
			int numRatings = Math.Min(model.NumRatings, tags.Count);

			// Ratings: keep only the single highest-confidence rating above threshold.
			PredictedTag bestRating = null;
			for (int i = 0; i < numRatings; i++) {
				if (i >= confidences.Length) {
					break;
				}

				float conf = confidences[i];
				if (conf > threshold && (bestRating == null || conf > bestRating.Confidence)) {
					bestRating = new PredictedTag(tags[i].ToTag(), conf);
				}
			}

			if (bestRating != null) {
				hits.Add(bestRating);
			}

			// General tags.
			for (int i = numRatings; i < tags.Count; i++) {
				if (i >= confidences.Length) {
					break;
				}

				float conf = confidences[i];
				if (conf <= threshold) {
					continue;
				}

				DecodedTag t = tags[i];
				hits.Add(new PredictedTag(t.ToTag(), conf));

				foreach (string ip in t.Ips) {
					hits.Add(new PredictedTag(new Tag(RewriteUnderscores(ip), "series"), conf));
				}
			}

			hits.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));

			return hits;
		}

		private static string RewriteUnderscores(string name)
		{
			return Kaomoji.Contains(name) ? name : name.Replace('_', ' ');
		}

		private static string NamespaceForCategory(string category)
		{
			switch (category) {
				case "1": return "creator";
				case "3": return "series";
				case "4": return "character";
				case "5": return "species";
				case "7": return "meta";
				case "9": return "rating";
				default: return "";
			}
		}

		/*
		============================================
		Loaded model + tag table
		============================================
		*/

		private sealed class LoadedModel : IDisposable
		{
			public InferenceSession Session;
			public int InUse;
			public DateTime LastUsedUtc;
			public bool Evicted;
			private bool disposed;

			public void Dispose()
			{
				if (this.disposed) {
					return;
				}

				this.disposed = true;
				this.Session?.Dispose();
				this.Session = null;
				this.Tags = null;
			}
			public string InputName;
			public int TargetSize;
			public bool Nchw;       // input shape [1,3,H,W] (planar) vs [1,H,W,3] (interleaved)
			public bool FlipBgr;    // cl_tagger "input0" channel swap
			public int NumRatings;
			public List<DecodedTag> Tags;

			public static LoadedModel Create(TagModel meta)
			{
				var session = new InferenceSession(meta.ModelFilePath, new SessionOptions());

				KeyValuePair<string, NodeMetadata> input = session.InputMetadata.First();
				int[] dims = input.Value.Dimensions;

				// Planar (NCHW) when the channel dim is 3 at index 1: [N,3,H,W].
				bool nchw = dims.Length == 4 && dims[1] == 3;
				int target = nchw
					? PositiveOr(dims.Length > 2 ? dims[2] : 0, 448)
					: PositiveOr(dims.Length > 1 ? dims[1] : 0, 448);

				return new LoadedModel {
					Session = session,
					InputName = input.Key,
					TargetSize = target,
					Nchw = nchw,
					FlipBgr = input.Key == "input0",
					NumRatings = meta.NumberOfRatings,
					Tags = LoadTags(meta.TagsPath),
				};
			}

			private static int PositiveOr(int value, int fallback)
			{
				return value > 0 ? value : fallback;
			}
		}

		private sealed class DecodedTag
		{
			public string Name;      // already underscore-rewritten (whitespaced)
			public string Namespace; // "" for general
			public List<string> Ips = new List<string>();

			public Tag ToTag()
			{
				return new Tag(this.Name, string.IsNullOrEmpty(this.Namespace) ? null : this.Namespace);
			}
		}

		private static List<DecodedTag> LoadTags(string csvPath)
		{
			var list = new List<DecodedTag>();
			string[] lines = File.ReadAllLines(csvPath);

			if (lines.Length == 0) {
				return list;
			}

			string[] headers = ParseCsvLine(lines[0]);
			int iName = Array.IndexOf(headers, "name");
			int iCat = Array.IndexOf(headers, "category");
			int iIps = Array.IndexOf(headers, "ips");

			for (int li = 1; li < lines.Length; li++) {
				if (string.IsNullOrWhiteSpace(lines[li])) {
					continue;
				}

				string[] f = ParseCsvLine(lines[li]);

				string rawName = iName >= 0 && iName < f.Length ? f[iName] : "";
				string ns = NamespaceForCategory(iCat >= 0 && iCat < f.Length ? f[iCat] : "");

				var tag = new DecodedTag {
					Name = RewriteUnderscores(rawName),
					Namespace = ns,
				};

				if (iIps >= 0 && iIps < f.Length && !string.IsNullOrWhiteSpace(f[iIps])) {
					try {
						JArray arr = JArray.Parse(f[iIps]);
						foreach (JToken e in arr) {
							tag.Ips.Add(e.ToString());
						}
					} catch {
						// Malformed ips cell — ignore, keep the base tag.
					}
				}

				list.Add(tag);
			}

			return list;
		}

		private static string[] ParseCsvLine(string line)
		{
			var res = new List<string>();
			var cur = new StringBuilder();
			bool inQ = false;
			int i = 0;

			while (i < line.Length) {
				char c = line[i];

				if (inQ) {
					if (c == '"') {
						if (i + 1 < line.Length && line[i + 1] == '"') {
							cur.Append('"');
							i += 2;
						} else {
							inQ = false;
							i++;
						}
					} else {
						cur.Append(c);
						i++;
					}
				} else {
					if (c == '"') {
						inQ = true;
						i++;
					} else if (c == ',') {
						res.Add(cur.ToString());
						cur.Clear();
						i++;
					} else {
						cur.Append(c);
						i++;
					}
				}
			}

			res.Add(cur.ToString());

			return res.ToArray();
		}
	}
}
