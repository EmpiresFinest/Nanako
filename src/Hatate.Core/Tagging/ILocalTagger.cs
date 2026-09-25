using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Hatate.Tagging
{
	/// <summary>
	/// Runs a local AI tagging model over an image and returns predicted tags. The
	/// implementation is abstracted so a native in-process engine (ONNX Runtime) is
	/// the default, but an out-of-process/HTTP provider could be dropped in later
	/// without touching the search/monitor orchestration.
	/// </summary>
	public interface ILocalTagger
	{
		/// <summary>Models currently installed in the models directory.</summary>
		IReadOnlyList<TagModel> AvailableModels { get; }

		/// <summary>Re-scan the models directory (call after a model is added/removed).</summary>
		void RefreshModels();

		/// <summary>The model currently held in memory, or null when none is loaded.</summary>
		string LoadedModelName { get; }

		/// <summary>Release the loaded model's memory; it reloads on the next prediction.</summary>
		void Unload();

		/// <summary>
		/// Predict tags for an image. Returns every tag above <paramref name="threshold"/>,
		/// sorted by confidence descending. Does NOT apply the whitelist/ignoreds — callers
		/// filter afterwards so the raw prediction can be shown for review.
		/// </summary>
		Task<IReadOnlyList<PredictedTag>> TagAsync(Stream image, string modelFolderName, double threshold, CancellationToken ct = default);
	}
}
