using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Nanako;
using Nanako.Tagging;
using Newtonsoft.Json.Linq;
using Options = Nanako.Properties.Settings;

namespace Nanako.Web.Services
{
	/// <summary>
	/// The archive/delete filter: Hydrus's inbox-triage filter rebuilt for the browser (and
	/// phones). Files are shown one at a time — a whole title: stack as one card when grouping
	/// is on — and marked archive / delete / skip. Like Hydrus, decisions are only QUEUED:
	/// nothing touches Hydrus until Commit, which archives and trashes the marked files in
	/// batches. Undo steps back through decisions, and the most recent commit can be reverted
	/// (unarchive + undelete from the trash).
	///
	/// Tags typed (or suggested by the local AI tagger) while filtering queue the same way and
	/// are written by the same Commit, so triaging and tagging are one pass over the inbox.
	///
	/// Singleton so a session survives page reloads — on a phone the Blazor connection drops
	/// every time the screen locks. Deliberately separate from the tagging workflow.
	/// </summary>
	public sealed class FilterService
	{
		public enum Decision { None, Archive, Delete, Skip }

		/// <summary>Where a queued tag came from — it decides which service Commit writes it to.</summary>
		public enum TagSource { Manual, LocalAi, Llm }

		/// <summary>A tag queued for the files of one card, written on Commit.</summary>
		public sealed class PendingTag
		{
			public string Tag { get; set; }

			public TagSource Source { get; set; }

			/// <summary>Suggested by a model rather than typed.</summary>
			public bool FromAi => this.Source != TagSource.Manual;

			public double? Confidence { get; set; }
		}

		/// <summary>One card: a single file, or a stack of files sharing a group value.</summary>
		public sealed class FilterUnit
		{
			public FilterUnit(BrowseService.BrowseGroup group)
			{
				this.Group = group;
			}

			public BrowseService.BrowseGroup Group { get; }
			public Decision Decision { get; set; }

			/// <summary>Which file of a stack is on screen.</summary>
			public int PageIndex { get; set; }

			/// <summary>Tags queued for every file of this card.</summary>
			public List<PendingTag> PendingTags { get; } = new List<PendingTag>();

			/// <summary>Existing tags queued for removal from every file of this card that has them.</summary>
			public List<string> RemovedTags { get; } = new List<string>();

			/// <summary>Queued: make this card a favorite (true) or stop it being one (false).</summary>
			public bool? FavoriteChange { get; set; }

			public bool HasTagChanges => this.PendingTags.Count > 0 || this.RemovedTags.Count > 0;

			public bool IsRemoved(string tag) => this.RemovedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);

			public IReadOnlyList<BrowseService.BrowseItem> Files => this.Group.Files;
			public bool IsStack => this.Group.IsStack;
			public BrowseService.BrowseItem Current => this.Group.Files[Math.Clamp(this.PageIndex, 0, this.Group.Files.Count - 1)];
		}

		/// <summary>What a commit changed, so it can be reverted.</summary>
		public sealed class CommitRecord
		{
			/// <summary>Archived files that were in the inbox beforehand (reverting unarchives only these).</summary>
			public List<string> ArchivedHashes { get; } = new List<string>();
			public List<string> DeletedHashes { get; } = new List<string>();
		}

		// Letterbox colour of the filter stage; transparent previews are flattened onto it.
		public static readonly SixLabors.ImageSharp.Color PreviewBackground = SixLabors.ImageSharp.Color.ParseHex("0b0d10");

		// Still formats safe to re-encode as a JPEG preview (GIFs and anything with a
		// duration keep their animation by streaming the original).
		private static readonly HashSet<string> PREVIEWABLE_MIMES = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
			"image/jpeg", "image/jpg", "image/png", "image/webp", "image/bmp", "image/tiff",
		};

		private readonly BrowseService browse;
		private readonly AiTaggingService aiTagging;
		private readonly VisionService vision;
		private readonly List<FilterUnit> units = new List<FilterUnit>();

		// Read by the /img/filter endpoint on request threads, hence concurrent.
		private readonly ConcurrentDictionary<string, BrowseService.BrowseItem> itemsById = new ConcurrentDictionary<string, BrowseService.BrowseItem>();

		public FilterService(BrowseService browse, AiTaggingService aiTagging, VisionService vision)
		{
			this.browse = browse;
			this.aiTagging = aiTagging;
			this.vision = vision;
		}

		public IReadOnlyList<FilterUnit> Units => this.units;

		/// <summary>Queue position: every card before it is decided, every card from it on is not.</summary>
		public int Index { get; private set; }

		public FilterUnit Current => this.Index < this.units.Count ? this.units[this.Index] : null;
		public FilterUnit Next => this.Index + 1 < this.units.Count ? this.units[this.Index + 1] : null;

		public bool IsActive => this.units.Count > 0;
		public bool IsLoading { get; private set; }
		public bool IsCommitting { get; private set; }
		public bool IsScanning { get; private set; }
		public string ScanMessage { get; private set; }
		public string SourceLabel { get; private set; }
		public string LastError { get; private set; }
		public string LastCommitSummary { get; private set; }
		public CommitRecord LastCommit { get; private set; }

		public int DecidedCount => this.Index;
		public int RemainingCount => this.units.Count - this.Index;
		public int ArchiveFileCount => this.CountFiles(Decision.Archive);
		public int DeleteFileCount => this.CountFiles(Decision.Delete);
		public int SkipCount => this.units.Count(u => u.Decision == Decision.Skip);

		/// <summary>Cards carrying queued tags that a Commit would write (deleted ones are skipped).</summary>
		public int TaggedCardCount => this.units.Count(u => u.Decision != Decision.Delete && u.PendingTags.Count > 0);

		/// <summary>Files that would be tagged on Commit.</summary>
		public int TaggedFileCount =>
			this.units.Where(u => u.Decision != Decision.Delete && u.PendingTags.Count > 0).Sum(u => u.Files.Count);

		/// <summary>Files that would lose an existing tag on Commit.</summary>
		public int UntaggedFileCount =>
			this.units.Where(u => u.Decision != Decision.Delete && u.RemovedTags.Count > 0)
				.Sum(u => u.Files.Count(f => f.AllTags.Any(u.IsRemoved)));

		/// <summary>True when a Commit would write something (a decision or a queued tag change).</summary>
		public bool HasPendingWrites =>
			this.units.Any(u => u.Decision == Decision.Archive || u.Decision == Decision.Delete || u.HasTagChanges || u.FavoriteChange != null);

		/// <summary>Files that would become, or stop being, a favorite on Commit.</summary>
		public int FavoriteFileCount => this.CountFavorites(true);
		public int UnfavoriteFileCount => this.CountFavorites(false);

		private int CountFavorites(bool favorite) =>
			this.units.Where(u => u.Decision != Decision.Delete && u.FavoriteChange == favorite).Sum(u => u.Files.Count);

		/// <summary>Raised whenever state changes so the page can re-render.</summary>
		public event Action Changed;

		private void Notify() => this.Changed?.Invoke();

		/*
		============================================
		Starting a session
		============================================
		*/

		/// <summary>Start a session from the saved Filter* query, replacing any current one.</summary>
		public async Task StartFromQueryAsync()
		{
			if (this.IsLoading || this.IsCommitting) {
				return;
			}

			this.IsLoading = true;
			this.LastError = null;
			this.Notify();

			try {
				JArray tags = BrowseService.ParseQuery(Options.Default.FilterQuery);
				JArray ids = await App.hydrusApi.SearchFilesSorted(
					tags,
					Options.Default.FilterFileServiceKey,
					null,
					Options.Default.FilterSortType,
					Options.Default.FilterSortAsc
				);

				if (ids == null) {
					this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus search failed. Check the query — an unparseable system predicate returns HTTP 400.";
					return;
				}

				int max = Math.Max(1, Options.Default.FilterMaxFiles);

				if (ids.Count > max) {
					ids = new JArray(ids.Take(max));
				}

				List<BrowseService.BrowseItem> items = await this.browse.FetchItemsAsync(ids);

				if (items == null) {
					this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus metadata lookup failed.";
					return;
				}

				string query = (Options.Default.FilterQuery ?? "").Replace('\n', ',').Trim();
				this.Load(items, query.Length == 0 ? "all files" : (query.Length > 60 ? query.Substring(0, 60) + "…" : query));

				if (!this.IsActive) {
					this.LastError = "No files matched (files already in the trash are never included).";
				}
			} catch (Exception ex) {
				this.LastError = ex.Message;
			} finally {
				this.IsLoading = false;
				this.Notify();
			}
		}

		/// <summary>Start a session over files already loaded elsewhere (e.g. Browse results).</summary>
		public void StartFromItems(IEnumerable<BrowseService.BrowseItem> items, string label)
		{
			if (this.IsLoading || this.IsCommitting) {
				return;
			}

			this.LastError = null;
			this.Load(items, label);

			if (!this.IsActive) {
				this.LastError = "Nothing to filter (files already in the trash are never included).";
			}

			this.Notify();
		}

		private void Load(IEnumerable<BrowseService.BrowseItem> items, string label)
		{
			// Never offer trashed files: "deleting" one again could remove it for good.
			var usable = items.Where(i => !i.IsTrashed && !string.IsNullOrEmpty(i.Hash)).ToList();
			string groupNamespace = Options.Default.FilterGroupStacks ? Options.Default.BrowseGroupNamespace : "";

			this.units.Clear();
			this.itemsById.Clear();
			this.Index = 0;
			this.LastCommitSummary = null;
			this.ScanMessage = null;
			this.SourceLabel = label;

			foreach (BrowseService.BrowseGroup group in BrowseService.BuildGroups(usable, groupNamespace)) {
				this.units.Add(new FilterUnit(group));
			}

			foreach (BrowseService.BrowseItem item in usable) {
				this.itemsById[item.FileId] = item;
			}
		}

		/// <summary>Discard the session and its uncommitted decisions.</summary>
		public void End()
		{
			if (this.IsCommitting) {
				return;
			}

			this.units.Clear();
			this.itemsById.Clear();
			this.Index = 0;
			this.SourceLabel = null;
			this.LastError = null;
			this.ScanMessage = null;
			this.Notify();
		}

		/*
		============================================
		Deciding
		============================================
		*/

		/// <summary>Mark the current card and advance. False when nothing could be decided.</summary>
		public bool Decide(Decision decision)
		{
			if (decision == Decision.None || this.IsCommitting || this.Current == null) {
				return false;
			}

			this.Current.Decision = decision;
			this.Index++;
			this.ScanMessage = null;
			this.Notify();
			return true;
		}

		/// <summary>Step back to the previous card and clear its decision.</summary>
		public void Undo()
		{
			if (this.IsCommitting || this.Index == 0) {
				return;
			}

			this.Index--;
			this.units[this.Index].Decision = Decision.None;
			this.ScanMessage = null;
			this.Notify();
		}

		/// <summary>Change a decision already made (the commit review's "keep this one").</summary>
		public void ChangeDecision(FilterUnit unit, Decision decision)
		{
			if (this.IsCommitting || unit == null || decision == Decision.None || unit.Decision == Decision.None) {
				return;
			}

			unit.Decision = decision;
			this.Notify();
		}

		/// <summary>Page through the current card when it's a stack.</summary>
		public void MovePage(int delta)
		{
			FilterUnit unit = this.Current;

			if (unit == null || !unit.IsStack) {
				return;
			}

			unit.PageIndex = Math.Clamp(unit.PageIndex + delta, 0, unit.Files.Count - 1);
			this.Notify();
		}

		/*
		============================================
		Tagging while filtering
		============================================
		*/

		/// <summary>Queue a tag for every file of a card. False when it's blank or already queued.</summary>
		public bool AddTag(FilterUnit unit, string tag, TagSource source = TagSource.Manual, double? confidence = null)
		{
			string value = (tag ?? "").Trim();

			if (this.IsCommitting || unit == null || value.Length == 0) {
				return false;
			}

			if (unit.PendingTags.Any(t => string.Equals(t.Tag, value, StringComparison.OrdinalIgnoreCase))) {
				return false;
			}

			// Re-adding a tag queued for removal just cancels the removal.
			if (unit.IsRemoved(value)) {
				unit.RemovedTags.RemoveAll(t => string.Equals(t, value, StringComparison.OrdinalIgnoreCase));
				this.Notify();
				return true;
			}

			unit.PendingTags.Add(new PendingTag { Tag = value, Source = source, Confidence = confidence });
			this.Notify();
			return true;
		}

		/// <summary>Queue an existing tag for removal from every file of the card, or cancel that.</summary>
		public void ToggleRemoveExisting(FilterUnit unit, string tag)
		{
			if (this.IsCommitting || unit == null || string.IsNullOrWhiteSpace(tag)) {
				return;
			}

			if (unit.IsRemoved(tag)) {
				unit.RemovedTags.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
			} else {
				unit.RemovedTags.Add(tag);
			}

			this.Notify();
		}

		public void RemoveTag(FilterUnit unit, string tag)
		{
			if (this.IsCommitting || unit == null) {
				return;
			}

			unit.PendingTags.RemoveAll(t => string.Equals(t.Tag, tag, StringComparison.OrdinalIgnoreCase));
			this.Notify();
		}

		public void ClearTags(FilterUnit unit)
		{
			if (this.IsCommitting || unit == null || !unit.HasTagChanges) {
				return;
			}

			unit.PendingTags.Clear();
			unit.RemovedTags.Clear();
			this.Notify();
		}

		/// <summary>
		/// Run the selected local AI model over the card on screen and queue what it predicts
		/// (marked as AI, so Commit writes it to the AI tag service). Honors the AI whitelist
		/// unless FilterAiApplyWhitelist is off. Tags already queued are left alone.
		/// </summary>
		public async Task ScanCurrentAsync()
		{
			FilterUnit unit = this.Current;

			if (this.IsScanning || this.IsCommitting || unit == null) {
				return;
			}

			if (this.aiTagging.ResolveModel() == null) {
				this.ScanMessage = "No AI model installed — add one under Settings → AI tagging.";
				this.Notify();
				return;
			}

			this.IsScanning = true;
			this.ScanMessage = null;
			this.Notify();

			BrowseService.BrowseItem file = unit.Current;

			try {
				IReadOnlyList<PredictedTag> predicted = await this.aiTagging.PredictForFileAsync(
					file.FileId, file.IsVideo, Options.Default.FilterAiApplyWhitelist);

				int added = 0;

				foreach (PredictedTag tag in predicted) {
					if (this.AddTag(unit, tag.Namespaced, TagSource.LocalAi, tag.Confidence)) {
						added++;
					}
				}

				this.ScanMessage = added > 0
					? added + " tag(s) suggested."
					: (predicted.Count > 0
						? "Everything it found is already queued."
						: (Options.Default.FilterAiApplyWhitelist
							? "Nothing passed the AI whitelist (Settings → AI tagging)."
							: "The model found nothing above its confidence threshold."));
			} catch (Exception ex) {
				this.ScanMessage = "AI scan failed: " + ex.Message;
			} finally {
				this.IsScanning = false;
				this.Notify();
			}
		}

		/// <summary>
		/// Ask the LLM configured on the AI Vision tab to tag the card on screen and queue
		/// what its TAGS: line names. Same endpoint, model and logging as that tab; the
		/// prompt is the Vision prompt, or the template named by FilterLlmTemplate.
		/// </summary>
		public async Task ScanCurrentWithLlmAsync()
		{
			FilterUnit unit = this.Current;

			if (this.IsScanning || this.IsCommitting || unit == null) {
				return;
			}

			this.IsScanning = true;
			this.ScanMessage = null;
			this.Notify();

			BrowseService.BrowseItem file = unit.Current;

			try {
				(List<string> tags, string body, string problem) = await this.vision.TagFileAsync(
					file.FileId, file.IsVideo, ResolveLlmPrompt());

				if (problem != null) {
					this.ScanMessage = problem;
					return;
				}

				int added = 0;

				foreach (string tag in tags) {
					if (this.AddTag(unit, tag, TagSource.Llm)) {
						added++;
					}
				}

				this.ScanMessage = added > 0
					? added + " tag(s) suggested."
					: (tags.Count > 0
						? "Everything it suggested is already queued."
						: Summarize(body) ?? "The model answered without a TAGS: line - check the prompt on the AI Vision tab.");
			} catch (Exception ex) {
				this.ScanMessage = "LLM scan failed: " + ex.Message;
			} finally {
				this.IsScanning = false;
				this.Notify();
			}
		}

		/// <summary>The prompt the LLM scan sends: a saved Vision template, else the Vision prompt.</summary>
		public static string ResolveLlmPrompt()
		{
			string name = (Options.Default.FilterLlmTemplate ?? "").Trim();

			if (name.Length == 0) {
				return null;
			}

			var template = Options.Default.VisionPromptTemplates
				.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

			return template?.Prompt;
		}

		/// <summary>Show what a model said when it produced no tags, trimmed to a line.</summary>
		private static string Summarize(string body)
		{
			string text = (body ?? "").Replace((char)10, (char)32).Replace((char)13, (char)32).Trim();

			if (text.Length == 0) {
				return null;
			}

			return text.Length <= 160 ? text : text.Substring(0, 160) + "…";
		}

		/*
		============================================
		Favorites (a like/dislike rating in Hydrus)
		============================================
		*/

		/// <summary>The like/dislike rating services a favorite can go to.</summary>
		public IReadOnlyList<HydrusRatingService> FavoriteServices { get; private set; } = Array.Empty<HydrusRatingService>();

		/// <summary>False when the API key isn't allowed to edit ratings.</summary>
		public bool CanFavorite { get; private set; } = true;

		public HydrusRatingService FavoriteService =>
			this.FavoriteServices.FirstOrDefault(s => s.Key == Options.Default.FilterFavoriteServiceKey)
			?? this.FavoriteServices.FirstOrDefault(s => s.Name.Contains("fav", StringComparison.OrdinalIgnoreCase))
			?? this.FavoriteServices.FirstOrDefault();

		public async Task LoadFavoriteServicesAsync()
		{
			this.FavoriteServices = (await App.hydrusApi.GetRatingServicesAsync())
				.Where(s => s.Kind == HydrusRatingKind.Like)
				.ToList();
			this.CanFavorite = await App.hydrusApi.CanEditRatingsAsync() ?? true;
			this.Notify();
		}

		/// <summary>Whether a card is a favorite, counting what's queued. A stack is one when all its files are.</summary>
		public bool IsFavorite(FilterUnit unit) => unit != null && (unit.FavoriteChange ?? this.IsFavoriteInHydrus(unit));

		private bool IsFavoriteInHydrus(FilterUnit unit)
		{
			string key = this.FavoriteService?.Key;

			return key != null && unit.Files.All(f => f.Ratings.TryGetValue(key, out object value) && value is true);
		}

		/// <summary>Queue a card as a favorite, or the reverse. Applies to every file of a stack.</summary>
		public void ToggleFavorite(FilterUnit unit)
		{
			if (this.IsCommitting || unit == null || this.FavoriteService == null) {
				return;
			}

			bool wanted = !this.IsFavorite(unit);
			unit.FavoriteChange = wanted == this.IsFavoriteInHydrus(unit) ? null : wanted;
			this.Notify();
		}

		/// <summary>Write the queued favorites of decided cards that aren't being deleted. Null when fine.</summary>
		private async Task<string> WriteFavoritesAsync()
		{
			string key = this.FavoriteService?.Key;
			bool ok = true;

			foreach (bool favorite in new[] { true, false }) {
				var files = this.units
					.Take(this.Index)
					.Where(u => u.Decision != Decision.Delete && u.FavoriteChange == favorite)
					.SelectMany(u => u.Files)
					.ToList();

				if (files.Count == 0) {
					continue;
				}

				// Not a favorite is no rating at all; "dislike" would say something else.
				bool? rating = favorite ? true : null;

				if (key != null && await App.hydrusApi.SetRatingAsync(files.Select(f => f.Hash), key, rating)) {
					files.ForEach(f => f.Ratings[key] = rating);
				} else {
					ok = false;
				}
			}

			return ok ? null : "Some favorites could not be saved — the API key may lack the \"edit file ratings\" permission.";
		}

		/*
		============================================
		Committing
		============================================
		*/

		/// <summary>
		/// Write every queued decision to Hydrus: archive the archive-marked files, send the
		/// delete-marked ones to the trash (with FilterDeleteReason), write queued tags, and —
		/// when FilterRemoveStatusTagsOnArchive is on — clear the processing / not-found tags
		/// from what was archived. Decided cards then leave the queue; undecided ones stay. If
		/// archiving or deleting fails nothing is dropped, so Commit can simply be retried.
		/// </summary>
		public async Task<bool> CommitAsync()
		{
			if (this.IsCommitting || this.IsLoading) {
				return false;
			}

			List<BrowseService.BrowseItem> archive = this.FilesWith(Decision.Archive);
			List<BrowseService.BrowseItem> delete = this.FilesWith(Decision.Delete);
			int skipped = this.SkipCount;
			int taggedFiles = this.TaggedFileCount;
			int untaggedFiles = this.UntaggedFileCount;
			int favorites = this.units.Take(this.Index).Where(u => u.Decision != Decision.Delete && u.FavoriteChange == true).Sum(u => u.Files.Count);

			this.IsCommitting = true;
			this.LastError = null;
			this.Notify();

			try {
				if (archive.Count > 0 && !await App.hydrusApi.ArchiveFilesAsync(archive.Select(f => f.Hash))) {
					this.LastError = PermissionHint("Archiving failed");
					return false;
				}

				if (delete.Count > 0 && !await App.hydrusApi.DeleteFilesAsync(delete.Select(f => f.Hash), Options.Default.FilterDeleteReason)) {
					this.LastError = PermissionHint("Deleting failed") + (archive.Count > 0 ? " (The archiving already went through.)" : "");
					return false;
				}

				// Tags and status tags are secondary: the decisions are already applied, so a
				// failure here is reported but doesn't roll anything back.
				var problems = new List<string>();
				string tagProblem = await this.WritePendingTagsAsync();

				if (tagProblem != null) {
					problems.Add(tagProblem);
				}

				string removeProblem = await this.RemoveQueuedTagsAsync();

				if (removeProblem != null) {
					problems.Add(removeProblem);
				}

				string favoriteProblem = await this.WriteFavoritesAsync();

				if (favoriteProblem != null) {
					problems.Add(favoriteProblem);
				}

				string statusProblem = await this.RemoveStatusTagsAsync(archive);

				if (statusProblem != null) {
					problems.Add(statusProblem);
				}

				if (archive.Count > 0 || delete.Count > 0) {
					var record = new CommitRecord();
					record.ArchivedHashes.AddRange(archive.Where(f => f.IsInbox).Select(f => f.Hash));
					record.DeletedHashes.AddRange(delete.Select(f => f.Hash));
					this.LastCommit = record;
				}

				foreach (BrowseService.BrowseItem file in archive) {
					file.IsInbox = false;
				}

				foreach (BrowseService.BrowseItem file in delete) {
					file.IsTrashed = true;
				}

				// Decided cards are exactly the ones before Index; the rest stay queued.
				foreach (FilterUnit unit in this.units.Take(this.Index)) {
					foreach (BrowseService.BrowseItem file in unit.Files) {
						this.itemsById.TryRemove(file.FileId, out _);
					}
				}

				this.units.RemoveRange(0, this.Index);
				this.Index = 0;
				this.ScanMessage = null;
				this.LastCommitSummary = $"Committed: {archive.Count} file(s) archived · {delete.Count} moved to the Hydrus trash · {skipped} skipped"
					+ (taggedFiles > 0 ? $" · tags written to {taggedFiles} file(s)" : "")
					+ (untaggedFiles > 0 ? $" · tags removed from {untaggedFiles} file(s)" : "")
					+ (favorites > 0 && favoriteProblem == null ? $" · {favorites} added to favorites" : "")
					+ ".";

				if (problems.Count > 0) {
					this.LastError = string.Join(" ", problems);
				}

				return true;
			} finally {
				this.IsCommitting = false;
				this.Notify();
			}
		}

		/// <summary>Undo the most recent commit: unarchive what it archived, undelete what it trashed.</summary>
		public async Task<bool> RevertLastCommitAsync()
		{
			CommitRecord record = this.LastCommit;

			if (record == null || this.IsCommitting) {
				return false;
			}

			this.IsCommitting = true;
			this.LastError = null;
			this.Notify();

			try {
				bool ok = (record.ArchivedHashes.Count == 0 || await App.hydrusApi.UnarchiveFilesAsync(record.ArchivedHashes))
					&& (record.DeletedHashes.Count == 0 || await App.hydrusApi.UndeleteFilesAsync(record.DeletedHashes));

				if (!ok) {
					this.LastError = PermissionHint("Reverting failed") + " Files already emptied from the Hydrus trash can't be restored.";
					return false;
				}

				this.LastCommit = null;
				this.LastCommitSummary = $"Reverted the last commit: {record.ArchivedHashes.Count} file(s) back in the inbox, {record.DeletedHashes.Count} restored from the trash."
					+ " Tags and favorites from that commit were left in place.";

				return true;
			} finally {
				this.IsCommitting = false;
				this.Notify();
			}
		}

		/// <summary>
		/// Write the queued tags of every decided card that isn't being deleted. Typed tags go
		/// to the filter's tag service, AI suggestions to the AI tag service, so the existing
		/// separation between curated and predicted tags holds. Null when all went well.
		/// </summary>
		private async Task<string> WritePendingTagsAsync()
		{
			var taggable = this.units
				.Take(this.Index)
				.Where(u => u.Decision != Decision.Delete && u.PendingTags.Count > 0)
				.ToList();

			if (taggable.Count == 0) {
				return null;
			}

			string manualKey = ResolveTagServiceKey();
			string localAiKey = taggable.Any(u => u.PendingTags.Any(t => t.Source == TagSource.LocalAi))
				? await this.aiTagging.ResolveServiceKeyAsync()
				: null;
			string llmKey = taggable.Any(u => u.PendingTags.Any(t => t.Source == TagSource.Llm))
				? await this.vision.ResolveTagServiceKeyAsync(this.aiTagging)
				: null;

			var problems = new List<string>();

			foreach (FilterUnit unit in taggable) {
				List<string> hashes = unit.Files.Select(f => f.Hash).ToList();

				foreach (var group in unit.PendingTags.GroupBy(t => t.Source)) {
					string serviceKey = group.Key switch {
						TagSource.LocalAi => localAiKey,
						TagSource.Llm => llmKey,
						_ => manualKey,
					};

					if (string.IsNullOrEmpty(serviceKey)) {
						problems.Add(group.Key == TagSource.Manual
							? "Tags were not written: pick a tag service for the filter."
							: "Model-suggested tags were not written: no AI tag service is configured (Settings → AI tagging).");
						continue;
					}

					if (!await App.hydrusApi.AddTagsForFilesToService(hashes, group.Select(t => t.Tag), serviceKey)) {
						problems.Add("Some tags could not be written — the API key may lack the \"edit file tags\" permission.");
					}
				}
			}

			return problems.Count == 0 ? null : string.Join(" ", problems.Distinct());
		}

		/// <summary>
		/// Remove the existing tags queued for removal on decided cards that aren't being
		/// deleted, from the files that carry them. Hydrus can only delete from LOCAL tag
		/// services, so a tag that exists only on a remote service (or only through a
		/// sibling/parent) is reported rather than silently kept. Null when all went well.
		/// </summary>
		private async Task<string> RemoveQueuedTagsAsync()
		{
			var byTag = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

			foreach (FilterUnit unit in this.units.Take(this.Index).Where(u => u.Decision != Decision.Delete)) {
				foreach (string tag in unit.RemovedTags) {
					var carrying = unit.Files
						.Where(f => f.AllTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
						.Select(f => f.FileId);

					if (!byTag.TryGetValue(tag, out HashSet<string> ids)) {
						ids = new HashSet<string>();
						byTag[tag] = ids;
					}

					ids.UnionWith(carrying);
				}
			}

			var problems = new List<string>();
			var stuck = new List<string>();

			foreach (var entry in byTag.Where(e => e.Value.Count > 0)) {
				var found = new List<string>();

				if (!await App.hydrusApi.RemoveTagsFromFilesAsync(entry.Value, new[] { entry.Key }, found)) {
					problems.Add("Some tags could not be removed — the API key may lack the \"edit file tags\" permission.");
				} else if (found.Count == 0) {
					stuck.Add(entry.Key);
				}
			}

			if (stuck.Count > 0) {
				problems.Add("Not removed, because they aren't stored on a local tag service (they come from a remote service or a sibling/parent): " + string.Join(", ", stuck) + ".");
			}

			return problems.Count == 0 ? null : string.Join(" ", problems.Distinct());
		}

		/// <summary>
		/// Clear the workflow status tags from files this commit archived, when the option is
		/// on. Only files whose cached tags actually carry one are touched. Null when fine.
		/// </summary>
		private async Task<string> RemoveStatusTagsAsync(List<BrowseService.BrowseItem> archived)
		{
			if (!Options.Default.FilterRemoveStatusTagsOnArchive || archived.Count == 0) {
				return null;
			}

			List<string> tags = StatusTags();

			if (tags.Count == 0) {
				return null;
			}

			List<string> ids = archived
				.Where(f => f.AllTags.Any(t => tags.Contains(t, StringComparer.OrdinalIgnoreCase)))
				.Select(f => f.FileId)
				.ToList();

			if (ids.Count == 0) {
				return null;
			}

			return await App.hydrusApi.RemoveTagsFromFilesAsync(ids, tags)
				? null
				: "Some status tags could not be removed — the API key may lack the \"edit file tags\" permission.";
		}

		/// <summary>The status tags the archive option clears (processing + not found).</summary>
		public static List<string> StatusTags()
		{
			return new[] { Options.Default.ProcessingTag, Options.Default.NotfoundTag }
				.Where(t => !string.IsNullOrWhiteSpace(t))
				.Select(t => t.Trim())
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/// <summary>Files queued for archiving that carry a status tag (shown before committing).</summary>
		public int StatusTagFileCount()
		{
			if (!Options.Default.FilterRemoveStatusTagsOnArchive) {
				return 0;
			}

			List<string> tags = StatusTags();

			return tags.Count == 0
				? 0
				: this.FilesWith(Decision.Archive).Count(f => f.AllTags.Any(t => tags.Contains(t, StringComparer.OrdinalIgnoreCase)));
		}

		/// <summary>
		/// Where typed tags go: the filter's own setting, else the Browse tag editor's
		/// service, else the main destination tag service. Null when none is set.
		/// </summary>
		public static string ResolveTagServiceKey()
		{
			foreach (string key in new[] { Options.Default.FilterTagServiceKey, Options.Default.BrowseTagEditServiceKey, Options.Default.HydrusTagServiceKey }) {
				if (!string.IsNullOrWhiteSpace(key)) {
					return key.Trim();
				}
			}

			return null;
		}

		/*
		============================================
		Media
		============================================
		*/

		/// <summary>A file of the current session by id (for the preview endpoint), or null.</summary>
		public BrowseService.BrowseItem FindItem(string fileId)
		{
			return fileId != null && this.itemsById.TryGetValue(fileId, out BrowseService.BrowseItem item) ? item : null;
		}

		/// <summary>True for still images that can safely be re-encoded as a downscaled JPEG preview.</summary>
		public static bool CanPreview(BrowseService.BrowseItem item)
		{
			return item != null
				&& !item.IsVideo
				&& !(item.DurationMs > 0)
				&& PREVIEWABLE_MIMES.Contains(item.Mime ?? "");
		}

		/*
		============================================
		Private
		============================================
		*/

		private List<BrowseService.BrowseItem> FilesWith(Decision decision)
		{
			return this.units.Where(u => u.Decision == decision).SelectMany(u => u.Files).ToList();
		}

		private int CountFiles(Decision decision)
		{
			return this.units.Where(u => u.Decision == decision).Sum(u => u.Files.Count);
		}

		private static string PermissionHint(string what)
		{
			return what + ": " + (App.hydrusApi.LastErrorMessage ?? "Hydrus rejected the request.")
				+ " The API key needs the \"import and delete files\" permission.";
		}
	}
}
