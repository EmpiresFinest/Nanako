using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hatate;
using Newtonsoft.Json.Linq;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services
{
	/// <summary>
	/// The archive/delete filter: Hydrus's inbox-triage filter rebuilt for the browser (and
	/// phones). Files are shown one at a time — a whole title: stack as one card when grouping
	/// is on — and marked archive / delete / skip. Like Hydrus, decisions are only QUEUED:
	/// nothing touches Hydrus until Commit, which archives and trashes the marked files in
	/// batches. Undo steps back through decisions, and the most recent commit can be reverted
	/// (unarchive + undelete from the trash).
	///
	/// Singleton so a session survives page reloads — on a phone the Blazor connection drops
	/// every time the screen locks. Deliberately separate from the tagging workflow.
	/// </summary>
	public sealed class FilterService
	{
		public enum Decision { None, Archive, Delete, Skip }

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
		private readonly List<FilterUnit> units = new List<FilterUnit>();

		// Read by the /img/filter endpoint on request threads, hence concurrent.
		private readonly ConcurrentDictionary<string, BrowseService.BrowseItem> itemsById = new ConcurrentDictionary<string, BrowseService.BrowseItem>();

		public FilterService(BrowseService browse)
		{
			this.browse = browse;
		}

		public IReadOnlyList<FilterUnit> Units => this.units;

		/// <summary>Queue position: every card before it is decided, every card from it on is not.</summary>
		public int Index { get; private set; }

		public FilterUnit Current => this.Index < this.units.Count ? this.units[this.Index] : null;
		public FilterUnit Next => this.Index + 1 < this.units.Count ? this.units[this.Index + 1] : null;

		public bool IsActive => this.units.Count > 0;
		public bool IsLoading { get; private set; }
		public bool IsCommitting { get; private set; }
		public string SourceLabel { get; private set; }
		public string LastError { get; private set; }
		public string LastCommitSummary { get; private set; }
		public CommitRecord LastCommit { get; private set; }

		public int DecidedCount => this.Index;
		public int RemainingCount => this.units.Count - this.Index;
		public int ArchiveFileCount => this.CountFiles(Decision.Archive);
		public int DeleteFileCount => this.CountFiles(Decision.Delete);
		public int SkipCount => this.units.Count(u => u.Decision == Decision.Skip);

		/// <summary>True when a Commit would write something (archive or delete decisions queued).</summary>
		public bool HasPendingWrites => this.units.Any(u => u.Decision == Decision.Archive || u.Decision == Decision.Delete);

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
		Committing
		============================================
		*/

		/// <summary>
		/// Write every queued decision to Hydrus: archive the archive-marked files and send
		/// the delete-marked ones to the trash (with FilterDeleteReason). Decided cards then
		/// leave the queue; undecided ones stay. On failure nothing is dropped, so Commit can
		/// simply be retried (archiving or deleting twice is harmless).
		/// </summary>
		public async Task<bool> CommitAsync()
		{
			if (this.IsCommitting || this.IsLoading) {
				return false;
			}

			List<BrowseService.BrowseItem> archive = this.FilesWith(Decision.Archive);
			List<BrowseService.BrowseItem> delete = this.FilesWith(Decision.Delete);
			int skipped = this.SkipCount;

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
				this.LastCommitSummary = $"Committed: {archive.Count} file(s) archived · {delete.Count} moved to the Hydrus trash · {skipped} skipped.";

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
				this.LastCommitSummary = $"Reverted the last commit: {record.ArchivedHashes.Count} file(s) back in the inbox, {record.DeletedHashes.Count} restored from the trash.";

				return true;
			} finally {
				this.IsCommitting = false;
				this.Notify();
			}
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
