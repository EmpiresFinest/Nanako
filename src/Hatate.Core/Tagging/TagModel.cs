using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace Hatate.Tagging
{
	/// <summary>
	/// An installed tagging model on disk: a subfolder of <c>App.ModelsDirectory</c>
	/// containing an <c>info.json</c>, the model file (.onnx or .ort), and the tag
	/// list CSV. This is the same packaging Hydrui uses, so its model releases can be
	/// unzipped straight into the models volume.
	/// </summary>
	public sealed class TagModel
	{
		/// <summary>Folder name under the models directory — the stable id used in settings.</summary>
		public string FolderName { get; set; }

		/// <summary>Human-friendly name (info.json modelname, falling back to the folder name).</summary>
		public string Name { get; set; }

		public string Source { get; set; }
		public string DirPath { get; set; }
		public string ModelFilePath { get; set; }
		public string TagsPath { get; set; }
		public int NumberOfRatings { get; set; }

		/// <summary>
		/// Scan the models directory and return every folder that looks like a valid
		/// model (has info.json + a resolvable model file + tags CSV).
		/// </summary>
		public static List<TagModel> Scan(string modelsDir)
		{
			var models = new List<TagModel>();

			if (string.IsNullOrEmpty(modelsDir) || !Directory.Exists(modelsDir)) {
				return models;
			}

			foreach (string dir in Directory.GetDirectories(modelsDir)) {
				TagModel model = TryLoad(dir);

				if (model != null) {
					models.Add(model);
				}
			}

			models.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase));

			return models;
		}

		/// <summary>
		/// Build a <see cref="TagModel"/> from a folder, or null if it isn't a valid model.
		/// </summary>
		public static TagModel TryLoad(string dir)
		{
			string infoPath = Path.Combine(dir, "info.json");

			if (!File.Exists(infoPath)) {
				return null;
			}

			JObject info;

			try {
				info = JObject.Parse(File.ReadAllText(infoPath));
			} catch {
				return null;
			}

			string folderName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
			string modelFile = (string)info["modelfile"];
			string tagsFile = (string)info["tagsfile"];

			string modelPath = ResolveModelFile(dir, modelFile);
			string tagsPath = ResolveInFolder(dir, tagsFile, ".csv");

			if (modelPath == null || tagsPath == null) {
				return null;
			}

			int numRatings = 0;
			if (info["numberofratings"] != null) {
				int.TryParse((string)info["numberofratings"], out numRatings);
			}

			return new TagModel {
				FolderName = folderName,
				Name = (string)info["modelname"] ?? folderName,
				Source = (string)info["source"] ?? "",
				DirPath = dir,
				ModelFilePath = modelPath,
				TagsPath = tagsPath,
				NumberOfRatings = numRatings,
			};
		}

		/// <summary>
		/// Resolve the model file. info.json often names "model.onnx" while the packaged
		/// file is actually "model.ort" (Hydrui converts to ORT); fall back accordingly,
		/// then to any .onnx/.ort in the folder.
		/// </summary>
		private static string ResolveModelFile(string dir, string named)
		{
			if (!string.IsNullOrEmpty(named)) {
				string direct = Path.Combine(dir, named);
				if (File.Exists(direct)) {
					return direct;
				}

				// info says .onnx but the file is .ort (or vice-versa).
				string swappedToOrt = Path.Combine(dir, Path.ChangeExtension(named, ".ort"));
				if (File.Exists(swappedToOrt)) {
					return swappedToOrt;
				}

				string swappedToOnnx = Path.Combine(dir, Path.ChangeExtension(named, ".onnx"));
				if (File.Exists(swappedToOnnx)) {
					return swappedToOnnx;
				}
			}

			// Last resort: first .onnx, then first .ort in the folder.
			foreach (string ext in new[] { "*.onnx", "*.ort" }) {
				string[] hits = Directory.GetFiles(dir, ext);
				if (hits.Length > 0) {
					return hits[0];
				}
			}

			return null;
		}

		private static string ResolveInFolder(string dir, string named, string fallbackExt)
		{
			if (!string.IsNullOrEmpty(named)) {
				string direct = Path.Combine(dir, named);
				if (File.Exists(direct)) {
					return direct;
				}
			}

			string[] hits = Directory.GetFiles(dir, "*" + fallbackExt);
			return hits.Length > 0 ? hits[0] : null;
		}
	}
}
