using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hatate;
using Hatate.Tagging;
using Newtonsoft.Json.Linq;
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
		public Task<IReadOnlyList<PredictedTag>> PredictAsync(Result result, CancellationToken ct = default)
		{
			if (result == null) {
				return Task.FromResult<IReadOnlyList<PredictedTag>>(Array.Empty<PredictedTag>());
			}

			return this.PredictForFileAsync(result.HydrusFileId, result.IsVideo, true, ct);
		}

		/// <summary>
		/// Predict AI tags for a Hydrus file id directly - the archive/delete filter's "AI
		/// scan" has a BrowseItem rather than a Result. With applyWhitelist false the AI
		/// whitelist is bypassed so the model's full output above the threshold shows
		/// (the ignored list still applies).
		/// </summary>
		public async Task<IReadOnlyList<PredictedTag>> PredictForFileAsync(string hydrusFileId, bool isVideo, bool applyWhitelist = true, CancellationToken ct = default)
		{
			string model = this.ResolveModel();

			if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(hydrusFileId)) {
				return Array.Empty<PredictedTag>();
			}

			// Reference frame: videos can't be decoded from the full file, so use the
			// Hydrus thumbnail (a still PNG/JPEG frame it extracted). Still images use the
			// full file for maximum resolution, falling back to the thumbnail if the bytes
			// turn out to be undecodable (an unexpected/animated format).
			IReadOnlyList<PredictedTag> predicted = null;

			if (!isVideo) {
				byte[] full = await App.hydrusApi.GetFileBytesAsync(hydrusFileId);

				if (full != null && full.Length > 0) {
					try {
						using (var ms = new MemoryStream(full)) {
							predicted = await this.tagger.TagAsync(ms, model, Options.Default.AiTaggerThreshold, ct);
						}
					} catch {
						predicted = null; // fall through to the thumbnail
					}
				}
			}

			if (predicted == null) {
				byte[] thumb = await App.hydrusApi.GetThumbnailBytesAsync(hydrusFileId);

				if (thumb == null || thumb.Length == 0) {
					return Array.Empty<PredictedTag>();
				}

				using (var ms = new MemoryStream(thumb)) {
					predicted = await this.tagger.TagAsync(ms, model, Options.Default.AiTaggerThreshold, ct);
				}
			}

			// Post-filter through the AI-specific whitelist/ignoreds (loaded fresh so edits
			// apply immediately).
			TagFilter filter = TagFilter.LoadFromConfig("ai_alloweds.txt", "ai_ignoreds.txt");
			bool useWhitelist = applyWhitelist && Options.Default.AiTaggerUseWhitelist;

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
		/// or there is nothing to write. On success the now-stale "not found" tag is
		/// cleared when <c>AiRemoveNotfoundTag</c> is on.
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

			// Count BEFORE the marker is appended: a marker-only write means the model
			// yielded nothing, so the file is still unidentified and keeps its not-found tag.
			int predictedCount = tagStrings.Count;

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

			if (!await App.hydrusApi.AddTagsForFileToService(result.Local.Hash, tagStrings, serviceKey)) {
				return false;
			}

			if (predictedCount > 0) {
				await this.RemoveNotfoundTagAsync(result.Local.Hash);
			}

			return true;
		}

		/// <summary>
		/// Drop the "not found" tag from a file the AI tagger has just identified —
		/// opt-in via <c>AiRemoveNotfoundTag</c>, mirroring <c>RemoveProcessingTag</c>
		/// for the queue marker. Only touches LOCAL tag services (repository tags
		/// would need a petition). Returns true when the tag was actually removed.
		/// </summary>
		public async Task<bool> RemoveNotfoundTagAsync(string fileHash)
		{
			if (!Options.Default.AiRemoveNotfoundTag || string.IsNullOrEmpty(fileHash)) {
				return false;
			}

			string tag = (Options.Default.NotfoundTag ?? string.Empty).Trim();

			if (tag.Length == 0) {
				return false;
			}

			return await App.hydrusApi.RemoveTagFromLocalServices(fileHash, tag);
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

		/// <summary>Outcome of one not-found AI sweep pass.</summary>
		public sealed class NotFoundSweepResult
		{
			/// <summary>Not-found files still lacking the AI marker (the current backlog size).</summary>
			public int Backlog { get; set; }

			/// <summary>Files this pass actually handled (batch-limited).</summary>
			public int Processed { get; set; }

			/// <summary>Total AI tags written across the handled files.</summary>
			public int TagsWritten { get; set; }
		}

		/// <summary>
		/// AI-tag files that carry the "not found" tag but have not been AI-processed yet, and
		/// write the survivors to the ai_tags service. Keys on the <c>NotfoundTag</c>, so it
		/// covers a pre-existing backlog AND any file the user tags "hatate:not found" by hand
		/// in Hydrus — not just files that became not-found in this pass. The AI marker tag is
		/// the durable "already processed" sentinel: it is stamped on every swept file (even
		/// when the model yields zero surviving tags), so nothing is ever reprocessed — which
		/// is also why clearing the not-found tag on success (<c>AiRemoveNotfoundTag</c>) is
		/// safe: the marker, not the not-found tag, is what prevents a second pass. Not
		/// restricted to the inbox. Honors <paramref name="dry"/> (reports, writes nothing).
		/// </summary>
		public async Task<NotFoundSweepResult> SweepNotFoundAsync(int batch, bool dry, Action<string> log = null, CancellationToken ct = default)
		{
			var outcome = new NotFoundSweepResult();

			string model = this.ResolveModel();
			string serviceKey = await this.ResolveServiceKeyAsync();

			if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(serviceKey)) {
				return outcome;
			}

			string marker = (Options.Default.AiMarkerTag ?? string.Empty).Trim();
			if (marker.Length == 0) {
				marker = "ai_tagged";
			}

			string notFound = (Options.Default.NotfoundTag ?? string.Empty).Trim();
			if (notFound.Length == 0) {
				notFound = "hatate:not found";
			}

			// Candidates: files tagged not-found that do NOT yet carry the AI marker. The marker
			// is our processed-sentinel, so this naturally covers the backlog and hand-tagged
			// files and never reprocesses. Searched across all files (not just the inbox).
			JArray ids = await App.hydrusApi.SearchFiles(new[] { notFound, "-" + marker }, inbox: false, archive: false);

			if (ids == null || App.hydrusApi.Unreachable || ids.Count == 0) {
				return outcome;
			}

			outcome.Backlog = ids.Count;

			if (batch < 1) {
				batch = 1;
			}

			JArray take = ids.Count > batch ? new JArray(ids.Take(batch)) : ids;

			// Dry-run: report the backlog + how many we'd handle, write nothing.
			if (dry) {
				outcome.Processed = take.Count;
				return outcome;
			}

			JArray metas = await App.hydrusApi.GetFilesMetadata(take);

			if (metas == null || App.hydrusApi.Unreachable) {
				return outcome;
			}

			foreach (JToken token in metas) {
				if (ct.IsCancellationRequested || App.hydrusApi.Unreachable) {
					break;
				}

				var meta = new HydrusMetadata(token);

				if (!meta.IsTaggable) {
					continue;
				}

				var result = new Result("ai-sweep:" + meta.Hash);
				result.SetHydrusMetadata(meta);

				try {
					IReadOnlyList<PredictedTag> predicted = await this.PredictAsync(result, ct);
					bool ok = predicted.Count > 0 && await this.SendAsync(result, predicted, ct);

					// Stamp the marker regardless of yield so this file is not reconsidered on
					// a later pass (a zero-tag result still counts as "processed").
					await App.hydrusApi.AddTagsForFileToService(meta.Hash, new[] { marker }, serviceKey);

					outcome.Processed++;

					if (ok) {
						outcome.TagsWritten += predicted.Count;

						// SendAsync already cleared the now-stale not-found tag when the
						// option is on; say so, since the file leaves the sweep's query.
						string cleared = Options.Default.AiRemoveNotfoundTag ? $" (cleared \"{notFound}\")" : string.Empty;

						log?.Invoke($"AI-tagged {predicted.Count} tag(s) → ai_tags (not-found file {meta.FileId}){cleared}.");
					}
				} catch (Exception ex) {
					log?.Invoke("AI sweep error on file " + meta.FileId + ": " + ex.Message);
				}
			}

			return outcome;
		}
	}
}
