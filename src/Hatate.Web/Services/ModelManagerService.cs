using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Hatate;
using Hatate.Tagging;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services
{
	/// <summary>
	/// Manages the local AI model volume (<c>App.ModelsDirectory</c>): lists installed
	/// models, deletes them, and downloads new ones from a URL. Models use the Hydrui
	/// packaging (a zip containing info.json + model.onnx/.ort + selected_tags.csv), so
	/// the Hydrui model releases can be pulled straight in. A download runs detached (the
	/// files are ~1 GB) and reports progress via <see cref="Changed"/>.
	/// </summary>
	public sealed class ModelManagerService
	{
		private readonly ILocalTagger tagger;
		private readonly Dictionary<string, long> sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

		private CancellationTokenSource cts;

		public ModelManagerService(ILocalTagger tagger)
		{
			this.tagger = tagger;
			this.RecomputeSizes();
		}

		public event Action Changed;

		/// <summary>True while a download/extract is in progress (blocks a second one).</summary>
		public bool IsBusy { get; private set; }

		/// <summary>Current step, e.g. "Downloading" / "Extracting" / "Validating".</summary>
		public string Phase { get; private set; } = string.Empty;

		/// <summary>0–100 download progress, or null when the size is unknown/indeterminate.</summary>
		public int? Percent { get; private set; }

		/// <summary>Last human-readable status line (success or error).</summary>
		public string StatusMessage { get; private set; } = string.Empty;

		public bool LastWasError { get; private set; }

		public IReadOnlyList<TagModel> Installed => this.tagger.AvailableModels;

		public string ModelsDirectory => App.ModelsDirectory;

		/// <summary>Approximate on-disk size of an installed model, in bytes.</summary>
		public long SizeOf(string folderName)
		{
			return this.sizes.TryGetValue(folderName ?? string.Empty, out long n) ? n : 0;
		}

		/// <summary>Re-scan the models directory and refresh cached sizes.</summary>
		public void Refresh()
		{
			this.tagger.RefreshModels();
			this.RecomputeSizes();
			this.RaiseChanged();
		}

		/// <summary>
		/// Delete an installed model folder. Guarded against path traversal (the folder must
		/// resolve directly under the models directory). Clears the selected-model setting if
		/// it pointed at the deleted model.
		/// </summary>
		public (bool ok, string message) Delete(string folderName)
		{
			if (this.IsBusy) {
				return (false, "A download is in progress — try again when it finishes.");
			}

			string dir = this.SafeModelDir(folderName, out string err);

			if (dir == null) {
				this.SetStatus(err, error: true);
				this.RaiseChanged();
				return (false, err);
			}

			if (!Directory.Exists(dir)) {
				this.Refresh();
				return (false, "That model is no longer on disk.");
			}

			try {
				Directory.Delete(dir, true);
			} catch (Exception ex) {
				string msg = "Delete failed: " + ex.Message;
				this.SetStatus(msg, error: true);
				this.RaiseChanged();
				return (false, msg);
			}

			if (string.Equals(Options.Default.AiTaggerModel, folderName, StringComparison.OrdinalIgnoreCase)) {
				Options.Default.AiTaggerModel = string.Empty;
				Options.Default.Save();
			}

			this.SetStatus("Deleted " + folderName + ".", error: false);
			this.Refresh();
			return (true, "Deleted " + folderName + ".");
		}

		/// <summary>
		/// Kick off a background download of a Hydrui-format model zip into the models volume.
		/// Returns immediately; watch <see cref="IsBusy"/>/<see cref="Percent"/> via the
		/// <see cref="Changed"/> event. <paramref name="folderName"/> may be blank to derive
		/// it from the URL.
		/// </summary>
		public void StartDownload(string url, string folderName)
		{
			if (this.IsBusy) {
				return;
			}

			url = (url ?? string.Empty).Trim();

			if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) {
				this.SetStatus("Enter a valid http(s) URL to a model .zip.", error: true);
				this.RaiseChanged();
				return;
			}

			if (string.IsNullOrWhiteSpace(folderName)) {
				string leaf = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
				folderName = string.IsNullOrWhiteSpace(leaf) ? "model" : leaf;
			}

			folderName = folderName.Trim();

			string target = this.SafeModelDir(folderName, out string err);

			if (target == null) {
				this.SetStatus(err, error: true);
				this.RaiseChanged();
				return;
			}

			if (Directory.Exists(target)) {
				this.SetStatus($"A model folder named \"{folderName}\" already exists — pick another name or delete it first.", error: true);
				this.RaiseChanged();
				return;
			}

			this.IsBusy = true;
			this.LastWasError = false;
			this.Percent = null;
			this.Phase = "Starting";
			this.StatusMessage = string.Empty;
			this.cts = new CancellationTokenSource();
			this.RaiseChanged();

			_ = Task.Run(() => this.DownloadAsync(url, folderName, target, this.cts.Token));
		}

		/// <summary>Cancel an in-progress download.</summary>
		public void Cancel()
		{
			this.cts?.Cancel();
		}

		private async Task DownloadAsync(string url, string folderName, string target, CancellationToken ct)
		{
			string work = Path.Combine(App.ModelsDirectory, ".download-tmp");

			try {
				SafeDeleteDir(work);
				Directory.CreateDirectory(work);

				string zipPath = Path.Combine(work, "model.zip");

				this.Phase = "Downloading";
				this.RaiseChanged();

				using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
				using (HttpResponseMessage resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)) {
					resp.EnsureSuccessStatusCode();

					long? total = resp.Content.Headers.ContentLength;
					long read = 0;
					var buffer = new byte[81920];

					using (Stream src = await resp.Content.ReadAsStreamAsync(ct))
					using (var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
						int n;
						int lastPct = -1;

						while ((n = await src.ReadAsync(buffer, 0, buffer.Length, ct)) > 0) {
							await dst.WriteAsync(buffer, 0, n, ct);
							read += n;

							if (total.HasValue && total.Value > 0) {
								int pct = (int)(read * 100 / total.Value);
								if (pct != lastPct) {
									lastPct = pct;
									this.Percent = pct;
									this.RaiseChanged();
								}
							}
						}
					}
				}

				ct.ThrowIfCancellationRequested();

				this.Phase = "Extracting";
				this.Percent = null;
				this.RaiseChanged();

				string extract = Path.Combine(work, "extract");
				Directory.CreateDirectory(extract);
				ZipFile.ExtractToDirectory(zipPath, extract);

				this.Phase = "Validating";
				this.RaiseChanged();

				string modelRoot = FindModelRoot(extract);

				if (modelRoot == null) {
					this.Finish("That archive doesn't contain a valid model (need info.json + a model file + a tags CSV).", error: true);
					return;
				}

				// Move the validated model folder into place under the models volume.
				Directory.Move(modelRoot, target);

				this.tagger.RefreshModels();
				this.RecomputeSizes();
				this.Finish($"Installed \"{folderName}\".", error: false);
			} catch (OperationCanceledException) {
				this.Finish("Download cancelled.", error: true);
			} catch (Exception ex) {
				this.Finish("Download failed: " + ex.Message, error: true);
			} finally {
				SafeDeleteDir(work);
				this.RaiseChanged();
			}
		}

		/// <summary>
		/// Find the folder inside an extracted archive that is a valid model (info.json +
		/// resolvable model file + tags CSV). Handles both a flat zip and one with a single
		/// top-level folder.
		/// </summary>
		private static string FindModelRoot(string extractDir)
		{
			if (TagModel.TryLoad(extractDir) != null) {
				return extractDir;
			}

			foreach (string dir in Directory.GetDirectories(extractDir, "*", SearchOption.AllDirectories)) {
				if (TagModel.TryLoad(dir) != null) {
					return dir;
				}
			}

			return null;
		}

		private string SafeModelDir(string folderName, out string error)
		{
			error = null;
			folderName = (folderName ?? string.Empty).Trim();

			if (folderName.Length == 0) {
				error = "Enter a folder name for the model.";
				return null;
			}

			if (folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
				|| folderName.Contains("..")
				|| folderName.Contains("/")
				|| folderName.Contains("\\")) {
				error = "Folder name contains invalid characters.";
				return null;
			}

			string root = Path.GetFullPath(App.ModelsDirectory);
			string full = Path.GetFullPath(Path.Combine(root, folderName));

			// Ensure the resolved path is a direct child of the models directory.
			if (!string.Equals(Path.GetDirectoryName(full), root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) {
				error = "Invalid model folder location.";
				return null;
			}

			return full;
		}

		private void RecomputeSizes()
		{
			this.sizes.Clear();

			foreach (TagModel m in this.tagger.AvailableModels) {
				try {
					long total = Directory.EnumerateFiles(m.DirPath, "*", SearchOption.AllDirectories)
						.Sum(f => new FileInfo(f).Length);
					this.sizes[m.FolderName] = total;
				} catch {
					this.sizes[m.FolderName] = 0;
				}
			}
		}

		private void Finish(string message, bool error)
		{
			this.IsBusy = false;
			this.Phase = string.Empty;
			this.Percent = null;
			this.SetStatus(message, error);
		}

		private void SetStatus(string message, bool error)
		{
			this.StatusMessage = message;
			this.LastWasError = error;
		}

		private static void SafeDeleteDir(string dir)
		{
			try {
				if (Directory.Exists(dir)) {
					Directory.Delete(dir, true);
				}
			} catch {
				// best-effort cleanup
			}
		}

		private void RaiseChanged() => this.Changed?.Invoke();
	}
}
