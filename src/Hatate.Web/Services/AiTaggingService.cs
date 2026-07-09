using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hatate;
using Hatate.Tagging;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services
{
	/// <summary>
	/// Bridges the local AI tagger (Hatate.Core) to Hydrus and the app settings: fetch
	/// the full image, predict tags, post-filter through the independent AI whitelist,
	/// and write the survivors to the user's "ai_tags" tag service. Used by the manual
	/// UI (Phase C) and the not-found automation (Phase D).
	/// </summary>
	public sealed class AiTaggingService
	{
		private readonly ILocalTagger tagger;

		public AiTaggingService(ILocalTagger tagger)
		{
			this.tagger = tagger;
		}

		public ILocalTagger Tagger => this.tagger;

		/// <summary>An AI-tag service must be configured before anything can be written.</summary>
		public bool HasServiceConfigured => !string.IsNullOrWhiteSpace(Options.Default.AiTagServiceKey);

		/// <summary>
		/// Resolve the tag service key AI tags are written to: the configured key, or —
		/// if unset — a tag service literally named "ai_tags" (persisted once found so the
		/// picker in Settings is pre-filled). Returns null if none is configured/found.
		/// </summary>
		public async Task<string> ResolveServiceKeyAsync()
		{
			string key = (Options.Default.AiTagServiceKey ?? string.Empty).Trim();

			if (!string.IsNullOrEmpty(key)) {
				return key;
			}

			// KeyValuePair is (Key = service name, Value = service key).
			foreach (var svc in await App.hydrusApi.GetTagServicesAsync()) {
				if (string.Equals(svc.Key, "ai_tags", StringComparison.OrdinalIgnoreCase)) {
					Options.Default.AiTagServiceKey = svc.Value;
					Options.Default.Save();
					return svc.Value;
				}
			}

			return null;
		}

		/// <summary>
		/// The model folder to use: the one selected in settings, else the only installed
		/// model, else null (nothing installed).
		/// </summary>
		public string ResolveModel()
		{
			string selected = Options.Default.AiTaggerModel;
			IReadOnlyList<TagModel> models = this.tagger.AvailableModels;

			if (!string.IsNullOrEmpty(selected) && models.Any(m => string.Equals(m.FolderName, selected, StringComparison.OrdinalIgnoreCase))) {
				return selected;
			}

			return models.Count > 0 ? models[0].FolderName : null;
		}

		/// <summary>
		/// Predict AI tags for a result, fetching the FULL image from Hydrus and applying
		/// the independent AI whitelist/ignoreds. Returns the tags that would be sent
		/// (sorted by confidence). Empty if no model is installed or the fetch fails.
		/// </summary>
		public async Task<IReadOnlyList<PredictedTag>> PredictAsync(Result result, CancellationToken ct = default)
		{
			string model = this.ResolveModel();

			if (result == null || string.IsNullOrEmpty(model) || string.IsNullOrEmpty(result.HydrusFileId)) {
				return Array.Empty<PredictedTag>();
			}

			byte[] bytes = await App.hydrusApi.GetFileBytesAsync(result.HydrusFileId);

			if (bytes == null || bytes.Length == 0) {
				return Array.Empty<PredictedTag>();
			}

			IReadOnlyList<PredictedTag> predicted;

			using (var ms = new MemoryStream(bytes)) {
				predicted = await this.tagger.TagAsync(ms, model, Options.Default.AiTaggerThreshold, ct);
			}

			// Post-filter through the AI-specific whitelist/ignoreds (loaded fresh so edits
			// apply immediately).
			TagFilter filter = TagFilter.LoadFromConfig("ai_alloweds.txt", "ai_ignoreds.txt");
			bool useWhitelist = Options.Default.AiTaggerUseWhitelist;

			// Predictions are sorted by confidence descending, so the first time we see a
			// given namespaced tag is its highest confidence — dedupe on that (the ips
			// feature can emit the same series: tag from several character predictions).
			var kept = new List<PredictedTag>();
			var seen = new HashSet<string>();

			foreach (PredictedTag p in predicted) {
				if (!filter.IsAllowed(p.Tag, useWhitelist) || filter.IsIgnored(p.Tag)) {
					continue;
				}

				if (seen.Add(p.Namespaced)) {
					kept.Add(p);
				}
			}

			return kept;
		}

		/// <summary>
		/// Write the given AI tags to the configured ai_tags service (plus the optional
		/// marker tag). Returns false if no service is configured, the file has no hash,
		/// or there is nothing to write.
		/// </summary>
		public async Task<bool> SendAsync(Result result, IEnumerable<PredictedTag> tags, CancellationToken ct = default)
		{
			string serviceKey = await this.ResolveServiceKeyAsync();

			if (result == null || string.IsNullOrEmpty(serviceKey) || result.Local == null || string.IsNullOrEmpty(result.Local.Hash)) {
				return false;
			}

			var tagStrings = tags.Select(t => t.Namespaced)
				.Where(s => !string.IsNullOrWhiteSpace(s))
				.Distinct()
				.ToList();

			// Marker tag goes to the same ai_tags service so all feature output is grouped.
			if (Options.Default.AiAddMarkerTag && !string.IsNullOrWhiteSpace(Options.Default.AiMarkerTag)) {
				string marker = Options.Default.AiMarkerTag.Trim();
				if (!tagStrings.Contains(marker)) {
					tagStrings.Add(marker);
				}
			}

			if (tagStrings.Count == 0) {
				return false;
			}

			return await App.hydrusApi.AddTagsForFileToService(result.Local.Hash, tagStrings, serviceKey);
		}

		/// <summary>
		/// Convenience for automation: predict + send in one call. Returns the number of
		/// tags written (0 if nothing predicted / not configured).
		/// </summary>
		public async Task<int> PredictAndSendAsync(Result result, CancellationToken ct = default)
		{
			IReadOnlyList<PredictedTag> predicted = await this.PredictAsync(result, ct);

			if (predicted.Count == 0) {
				return 0;
			}

			bool ok = await this.SendAsync(result, predicted, ct);

			return ok ? predicted.Count : 0;
		}
	}
}
