using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Nanako;
using Newtonsoft.Json.Linq;
using Options = Nanako.Properties.Settings;

namespace Nanako.Web.Services
{
	/// <summary>
	/// The standalone "Browse" tab: a Hydrus image browser in the spirit of
	/// hydrus-web — full tag/system-predicate search with explicit file/tag domains
	/// and the Hydrus sort enum, a paged thumbnail grid, namespace grouping (e.g.
	/// stack a comic's files by their "pages:" tag), a lightbox viewer, and hyshare
	/// share links. Deliberately DECOUPLED from the search/monitor workflow; the
	/// only Hydrus writes are explicit user actions (archive/unarchive, share tag).
	///
	/// Singleton so results survive navigating between tabs (same pattern as
	/// SearchSession / MonitorService / VisionService).
	/// </summary>
	public sealed class BrowseService
	{
		private const int METADATA_CHUNK = 256;

		/// <summary>One Hydrus file loaded into the browser.</summary>
		public sealed class BrowseItem
		{
			public string FileId { get; set; }
			public string Hash { get; set; }
			public string Mime { get; set; } = "";
			public int Width { get; set; }
			public int Height { get; set; }
			public long SizeBytes { get; set; }
			public double? DurationMs { get; set; }
			public bool HasAudio { get; set; }
			public bool IsInbox { get; set; }
			public bool IsTrashed { get; set; }
			public long? TimeModified { get; set; }
			public long? TimeImported { get; set; }
			public List<string> KnownUrls { get; } = new List<string>();

			/// <summary>Current display tags per real service, in service order.</summary>
			public List<KeyValuePair<string, List<string>>> TagsByService { get; } = new List<KeyValuePair<string, List<string>>>();

			/// <summary>Union of current display tags across services, for grouping lookups.</summary>
			public List<string> AllTags { get; } = new List<string>();

			public bool IsVideo => HydrusMetadata.IsVideoMime(this.Mime);

			/// <summary>Value of the first tag in the given namespace ("pages:3" → "3"), or null.</summary>
			public string GetNamespaceValue(string ns)
			{
				string prefix = ns + ":";

				foreach (string tag in this.AllTags) {
					if (tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && tag.Length > prefix.Length) {
						return tag.Substring(prefix.Length);
					}
				}

				return null;
			}

			/// <summary>Numeric "page:" (or "pages:") tag value for in-group ordering.</summary>
			public double? PageNumber
			{
				get
				{
					string value = this.GetNamespaceValue("page") ?? this.GetNamespaceValue("pages");

					return double.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double n)
						? n : (double?)null;
				}
			}

			/// <summary>Overwrite this item's data with freshly fetched metadata, keeping the object identity.</summary>
			public void ReplaceFrom(BrowseItem fresh)
			{
				this.Hash = fresh.Hash;
				this.Mime = fresh.Mime;
				this.Width = fresh.Width;
				this.Height = fresh.Height;
				this.SizeBytes = fresh.SizeBytes;
				this.DurationMs = fresh.DurationMs;
				this.HasAudio = fresh.HasAudio;
				this.IsInbox = fresh.IsInbox;
				this.IsTrashed = fresh.IsTrashed;
				this.TimeModified = fresh.TimeModified;
				this.TimeImported = fresh.TimeImported;

				this.KnownUrls.Clear();
				this.KnownUrls.AddRange(fresh.KnownUrls);
				this.TagsByService.Clear();
				this.TagsByService.AddRange(fresh.TagsByService);
				this.AllTags.Clear();
				this.AllTags.AddRange(fresh.AllTags);
			}

			public string PrettySize
			{
				get
				{
					double s = this.SizeBytes;

					if (s >= 1024 * 1024 * 1024) return (s / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
					if (s >= 1024 * 1024) return (s / (1024.0 * 1024)).ToString("0.#") + " MB";
					if (s >= 1024) return (s / 1024.0).ToString("0.#") + " KB";
					return s + " B";
				}
			}

			public string PrettyDuration
			{
				get
				{
					if (this.DurationMs is not double ms || ms <= 0) {
						return null;
					}

					TimeSpan t = TimeSpan.FromMilliseconds(ms);

					return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
				}
			}
		}

		/// <summary>
		/// A grid cell: either a single file or a stack of files sharing the same
		/// group-namespace value.
		/// </summary>
		public sealed class BrowseGroup
		{
			public string Key { get; set; }
			public List<BrowseItem> Files { get; } = new List<BrowseItem>();

			public BrowseItem Cover => this.Files[0];
			public bool IsStack => this.Files.Count > 1;
		}

		private readonly List<BrowseItem> items = new List<BrowseItem>();
		private List<BrowseGroup> groups = new List<BrowseGroup>();
		private Dictionary<string, string> serviceNames = new Dictionary<string, string>();
		private CancellationTokenSource searchCts;

		public IReadOnlyList<BrowseItem> Items => this.items;
		public IReadOnlyList<BrowseGroup> Groups => this.groups;

		public bool IsSearching { get; private set; }
		public int TotalMatches { get; private set; }
		public bool Truncated { get; private set; }
		public int LoadedCount { get; private set; }
		public string LastError { get; private set; }

		// Selection is by file id, so it survives regrouping.
		public HashSet<string> Selected { get; } = new HashSet<string>();

		// Grid paging over GROUPS (a stack takes one cell).
		public int CurrentPage { get; private set; } = 1;

		// Lightbox state: the sequence being viewed and the position within it.
		public List<BrowseItem> ViewerList { get; private set; }
		public int ViewerIndex { get; private set; }
		public BrowseItem ViewerItem =>
			this.ViewerList != null && this.ViewerIndex >= 0 && this.ViewerIndex < this.ViewerList.Count
				? this.ViewerList[this.ViewerIndex] : null;

		/// <summary>Raised whenever state changes so the page can re-render.</summary>
		public event Action Changed;

		private void Notify()
		{
			this.lastActivityUtc = DateTime.UtcNow;
			this.Changed?.Invoke();
		}

		// The page state is shared by every tab and device, and outlives them. Results used
		// this recently are left alone when Browse is opened, so a phone reloading the page or
		// a trip to another tab doesn't lose them.
		private static readonly TimeSpan KeepResultsFor = TimeSpan.FromMinutes(30);
		private DateTime lastActivityUtc = DateTime.MinValue;

		/// <summary>Called when the page opens: run the default query unless recent results are up.</summary>
		public async Task OpenAsync()
		{
			string query = Options.Default.BrowseDefaultQuery;
			bool isRecent = this.items.Count > 0 && DateTime.UtcNow - this.lastActivityUtc < KeepResultsFor;

			if (query == null || this.IsSearching || isRecent) {
				return;
			}

			Options.Default.BrowseQuery = query;
			await this.SearchAsync();
		}

		/*
		============================================
		Searching
		============================================
		*/

		/// <summary>
		/// Run the search currently configured in the Browse* settings: get sorted
		/// file ids, then load metadata progressively in chunks so the grid fills in
		/// as it arrives. A search already running is stopped and replaced.
		/// </summary>
		public async Task SearchAsync()
		{
			if (this.IsSearching) {
				this.searchAgain = true;
				this.StopLoading();
				return;
			}

			do {
				this.searchAgain = false;
				await this.RunSearchAsync();
			} while (this.searchAgain);
		}

		private bool searchAgain;

		private async Task RunSearchAsync()
		{
			this.IsSearching = true;
			this.LastError = null;
			this.TotalMatches = 0;
			this.Truncated = false;
			this.LoadedCount = 0;
			this.items.Clear();
			this.groups.Clear();
			this.Selected.Clear();
			this.CurrentPage = 1;
			this.CloseViewer();
			this.searchCts = new CancellationTokenSource();
			CancellationToken ct = this.searchCts.Token;
			this.Notify();

			try {
				JArray tags = ParseQuery(Options.Default.BrowseQuery);

				JArray ids = await App.hydrusApi.SearchFilesSorted(
					tags,
					Options.Default.BrowseFileServiceKey,
					Options.Default.BrowseTagServiceKey,
					Options.Default.BrowseSortType,
					Options.Default.BrowseSortAsc
				);

				if (ids == null) {
					this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus search failed. Check the query — an unparseable system predicate returns HTTP 400.";
					return;
				}

				this.TotalMatches = ids.Count;

				int max = Math.Max(1, Options.Default.BrowseMaxResults);

				if (ids.Count > max) {
					ids = new JArray(ids.Take(max));
					this.Truncated = true;
				}

				if (ids.Count == 0) {
					return;
				}

				await this.LoadServiceNamesAsync();

				// Load metadata in visible-progress chunks, preserving id (= sort) order.
				for (int offset = 0; offset < ids.Count; offset += METADATA_CHUNK) {
					if (ct.IsCancellationRequested) {
						this.Truncated = true;
						break;
					}

					JArray chunk = new JArray(ids.Skip(offset).Take(METADATA_CHUNK));
					JArray metas = await App.hydrusApi.GetFilesMetadata(chunk);

					if (metas == null) {
						this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus metadata lookup failed.";
						break;
					}

					foreach (JToken token in metas) {
						if (token is JObject o) {
							this.items.Add(this.ParseItem(o));
						}
					}

					this.LoadedCount = this.items.Count;
					this.RebuildGroups();
					this.Notify();
				}
			} finally {
				this.IsSearching = false;
				this.searchCts.Dispose();
				this.searchCts = null;
				this.RebuildGroups();
				this.Notify();
			}
		}

		public void CancelSearch()
		{
			this.searchAgain = false;
			this.StopLoading();
		}

		private void StopLoading()
		{
			try {
				this.searchCts?.Cancel();
			} catch (ObjectDisposedException) {
				// Search finished between the check and the cancel — nothing to stop.
			}
		}

		/// <summary>
		/// Turn the query text into the API's tag list. Tokens split on commas and
		/// newlines; a token containing " OR " becomes a nested OR group. System
		/// predicates, wildcards and -negations pass through as plain text.
		/// </summary>
		public static JArray ParseQuery(string text)
		{
			var tags = new JArray();

			foreach (string raw in (text ?? "").Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
				string token = raw.Trim();

				if (token.Length == 0) {
					continue;
				}

				string[] orParts = token.Split(new[] { " OR " }, StringSplitOptions.RemoveEmptyEntries)
					.Select(p => p.Trim())
					.Where(p => p.Length > 0)
					.ToArray();

				if (orParts.Length > 1) {
					tags.Add(new JArray(orParts));
				} else {
					tags.Add(token);
				}
			}

			return tags;
		}

		/*
		============================================
		Grouping and paging
		============================================
		*/

		/// <summary>
		/// Rebuild the grid cells: with a group namespace configured, files sharing a
		/// value in it stack together (ordered inside by their numeric page: tag);
		/// everything else is a single-file cell. Group order follows the sort order
		/// of each group's first file.
		/// </summary>
		public void RebuildGroups()
		{
			this.groups = BuildGroups(this.items, Options.Default.BrowseGroupNamespace);

			int pageCount = this.PageCount;

			if (this.CurrentPage > pageCount) {
				this.CurrentPage = Math.Max(1, pageCount);
			}
		}

		/// <summary>
		/// Load and parse metadata for the given file ids (kept in id order) WITHOUT
		/// touching this tab's own results — shared with the archive/delete filter.
		/// Null when Hydrus fails (the API's LastErrorMessage explains).
		/// </summary>
		public async Task<List<BrowseItem>> FetchItemsAsync(JArray ids, CancellationToken ct = default)
		{
			var result = new List<BrowseItem>();

			if (ids == null || ids.Count == 0) {
				return result;
			}

			if (this.serviceNames.Count == 0) {
				await this.LoadServiceNamesAsync();
			}

			for (int offset = 0; offset < ids.Count; offset += METADATA_CHUNK) {
				ct.ThrowIfCancellationRequested();

				JArray metas = await App.hydrusApi.GetFilesMetadata(new JArray(ids.Skip(offset).Take(METADATA_CHUNK)));

				if (metas == null) {
					return null;
				}

				foreach (JToken token in metas) {
					if (token is JObject o) {
						result.Add(this.ParseItem(o));
					}
				}
			}

			return result;
		}

		/// <summary>
		/// Group files for display: with a namespace given, files sharing a value in it
		/// stack together (ordered inside by their numeric page: tag); everything else
		/// is a single-file group. Group order follows each group's first file.
		/// </summary>
		public static List<BrowseGroup> BuildGroups(IEnumerable<BrowseItem> source, string groupNamespace)
		{
			var result = new List<BrowseGroup>();
			string ns = (groupNamespace ?? "").Trim().TrimEnd(':');

			if (ns.Length == 0) {
				foreach (BrowseItem item in source) {
					var single = new BrowseGroup();
					single.Files.Add(item);
					result.Add(single);
				}
			} else {
				var byKey = new Dictionary<string, BrowseGroup>(StringComparer.OrdinalIgnoreCase);

				foreach (BrowseItem item in source) {
					string key = item.GetNamespaceValue(ns);

					if (key == null) {
						var single = new BrowseGroup();
						single.Files.Add(item);
						result.Add(single);
						continue;
					}

					if (!byKey.TryGetValue(key, out BrowseGroup group)) {
						group = new BrowseGroup { Key = key };
						byKey.Add(key, group);
						result.Add(group);
					}

					group.Files.Add(item);
				}

				foreach (BrowseGroup group in result) {
					if (group.IsStack) {
						// Stable sort: page-numbered files in order, unnumbered ones keep
						// their server sort position at the end.
						var sorted = group.Files
							.Select((f, i) => (file: f, index: i))
							.OrderBy(x => x.file.PageNumber ?? double.MaxValue)
							.ThenBy(x => x.index)
							.Select(x => x.file)
							.ToList();

						group.Files.Clear();
						group.Files.AddRange(sorted);
					}
				}
			}

			return result;
		}

		public int PageSize => Math.Max(10, Options.Default.BrowsePageSize);

		public int PageCount => Math.Max(1, (this.groups.Count + this.PageSize - 1) / this.PageSize);

		public IEnumerable<BrowseGroup> PageGroups =>
			this.groups.Skip((this.CurrentPage - 1) * this.PageSize).Take(this.PageSize);

		public void GoToPage(int page)
		{
			this.CurrentPage = Math.Min(Math.Max(1, page), this.PageCount);
			this.Notify();
		}

		/*
		============================================
		Selection
		============================================
		*/

		public void ToggleSelected(BrowseItem item)
		{
			if (!this.Selected.Remove(item.FileId)) {
				this.Selected.Add(item.FileId);
			}

			this.Notify();
		}

		/// <summary>Select every file on the current grid page (stacks select all their files).</summary>
		public void SelectPage()
		{
			foreach (BrowseGroup group in this.PageGroups) {
				foreach (BrowseItem item in group.Files) {
					this.Selected.Add(item.FileId);
				}
			}

			this.Notify();
		}

		public void ClearSelection()
		{
			this.Selected.Clear();
			this.Notify();
		}

		public bool IsGroupSelected(BrowseGroup group) => group.Files.All(f => this.Selected.Contains(f.FileId));

		public void ToggleGroupSelected(BrowseGroup group)
		{
			if (this.IsGroupSelected(group)) {
				foreach (BrowseItem item in group.Files) {
					this.Selected.Remove(item.FileId);
				}
			} else {
				foreach (BrowseItem item in group.Files) {
					this.Selected.Add(item.FileId);
				}
			}

			this.Notify();
		}

		/*
		============================================
		Viewer
		============================================
		*/

		/// <summary>
		/// Open the lightbox. From a stack, navigation walks the stack; from a single
		/// file it walks the whole (flattened) result set.
		/// </summary>
		public void OpenViewer(BrowseGroup group, BrowseItem start = null)
		{
			if (group.IsStack) {
				this.ViewerList = group.Files.ToList();
			} else {
				this.ViewerList = this.groups.SelectMany(g => g.Files).ToList();
			}

			BrowseItem target = start ?? group.Cover;
			this.ViewerIndex = Math.Max(0, this.ViewerList.FindIndex(f => f.FileId == target.FileId));
			this.Notify();
		}

		public void CloseViewer()
		{
			this.ViewerList = null;
			this.ViewerIndex = 0;
			this.Notify();
		}

		public void ViewerMove(int delta)
		{
			if (this.ViewerList == null || this.ViewerList.Count == 0) {
				return;
			}

			this.ViewerIndex = Math.Min(Math.Max(0, this.ViewerIndex + delta), this.ViewerList.Count - 1);
			this.Notify();
		}

		/*
		============================================
		File actions
		============================================
		*/

		public async Task<bool> ArchiveAsync(BrowseItem item)
		{
			bool ok = await App.hydrusApi.ArchiveFileAsync(item.Hash);

			if (ok) {
				item.IsInbox = false;
			} else {
				this.LastError = App.hydrusApi.LastErrorMessage ?? "Archive failed — the API key may lack the 'import and edit files' permission.";
			}

			this.Notify();
			return ok;
		}

		public async Task<bool> UnarchiveAsync(BrowseItem item)
		{
			bool ok = await App.hydrusApi.UnarchiveFileAsync(item.Hash);

			if (ok) {
				item.IsInbox = true;
			} else {
				this.LastError = App.hydrusApi.LastErrorMessage ?? "Unarchive failed — the API key may lack the 'import and edit files' permission.";
			}

			this.Notify();
			return ok;
		}

		/*
		============================================
		Tag editing
		============================================
		*/

		/// <summary>
		/// Add the given comma/newline-separated tags to every target on the chosen
		/// tag service, then refresh the targets' metadata. False with LastError on
		/// any failure.
		/// </summary>
		public async Task<bool> AddTagsAsync(IReadOnlyList<BrowseItem> targets, string tagsText, string serviceKey)
		{
			var tags = SplitTags(tagsText);

			if (targets == null || targets.Count == 0 || tags.Count == 0) {
				this.LastError = "No tags to add.";
				this.Notify();
				return false;
			}

			if (string.IsNullOrEmpty(serviceKey)) {
				this.LastError = "Pick the tag service to write to.";
				this.Notify();
				return false;
			}

			int failures = 0;

			foreach (BrowseItem item in targets) {
				if (!await App.hydrusApi.AddTagsForFileToService(item.Hash, tags, serviceKey)) {
					failures++;
				}
			}

			if (failures > 0) {
				this.LastError = failures + "/" + targets.Count + " file(s) could not be tagged. The API key may lack the 'edit file tags' permission.";
			} else {
				this.LastError = null;
			}

			await this.RefreshItemsAsync(targets);

			return failures == 0;
		}

		/// <summary>
		/// Remove one tag from every target (from every LOCAL tag service holding
		/// it — repository tags need a petition and are not touched), then refresh
		/// the targets' metadata.
		/// </summary>
		public async Task<bool> RemoveTagAsync(IReadOnlyList<BrowseItem> targets, string tag)
		{
			if (targets == null || targets.Count == 0 || string.IsNullOrWhiteSpace(tag)) {
				return false;
			}

			int failures = 0;

			foreach (BrowseItem item in targets) {
				if (!await App.hydrusApi.RemoveTagFromLocalServices(item.Hash, tag)) {
					failures++;
				}
			}

			this.LastError = failures > 0
				? "\"" + tag + "\" could not be removed from " + failures + "/" + targets.Count + " file(s)."
				: null;

			await this.RefreshItemsAsync(targets);

			return failures == 0;
		}

		/// <summary>
		/// Re-fetch metadata for the given items and update them IN PLACE (object
		/// identity is preserved so the viewer / dialogs keep their references),
		/// then regroup — a changed title: tag moves a file between stacks.
		/// </summary>
		public async Task RefreshItemsAsync(IEnumerable<BrowseItem> targets)
		{
			var byId = new Dictionary<string, BrowseItem>();

			foreach (BrowseItem item in targets) {
				byId[item.FileId] = item;
			}

			if (byId.Count == 0) {
				return;
			}

			JArray ids = new JArray(byId.Keys.Select(id => long.Parse(id)));
			JArray metas = await App.hydrusApi.GetFilesMetadata(ids);

			if (metas != null) {
				foreach (JToken token in metas) {
					if (token is JObject o) {
						BrowseItem fresh = this.ParseItem(o);

						if (byId.TryGetValue(fresh.FileId, out BrowseItem existing)) {
							existing.ReplaceFrom(fresh);
						}
					}
				}
			}

			this.RebuildGroups();
			this.Notify();
		}

		private static List<string> SplitTags(string tagsText)
		{
			return (tagsText ?? "")
				.Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(t => t.Trim())
				.Where(t => t.Length > 0)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/*
		============================================
		hyshare
		============================================
		*/

		public static string HyshareBase()
		{
			string url = (Options.Default.BrowseHyshareBaseUrl ?? "").Trim().TrimEnd('/');

			return url.Length > 0 ? url : null;
		}

		/// <summary>hyshare single-file link for a file, or null when unconfigured.</summary>
		public static string HyshareViewUrl(BrowseItem item)
		{
			string baseUrl = HyshareBase();

			return baseUrl != null && !string.IsNullOrEmpty(item?.Hash) ? baseUrl + "/view/" + item.Hash : null;
		}

		public static string HyshareGalleryUrl(string galleryName)
		{
			string baseUrl = HyshareBase();

			return baseUrl != null ? baseUrl + "/gallery/" + Uri.EscapeDataString(galleryName) : null;
		}

		/// <summary>
		/// Share the current selection through hyshare: tag every selected file with
		/// "{prefix}{galleryName}" on the configured share tag service, making them
		/// available at {base}/gallery/{galleryName}. Returns the gallery URL, or
		/// null with LastError set.
		/// </summary>
		public async Task<string> ShareSelectionAsync(string galleryName)
		{
			galleryName = (galleryName ?? "").Trim();

			if (galleryName.Length == 0) {
				this.LastError = "Enter a gallery name to share to.";
				this.Notify();
				return null;
			}

			string serviceKey = (Options.Default.BrowseHyshareTagServiceKey ?? "").Trim();

			if (serviceKey.Length == 0) {
				this.LastError = "Pick the share tag service under Settings → hyshare (usually \"my tags\").";
				this.Notify();
				return null;
			}

			var selectedItems = this.items.Where(i => this.Selected.Contains(i.FileId)).ToList();

			if (selectedItems.Count == 0) {
				this.LastError = "Nothing selected.";
				this.Notify();
				return null;
			}

			string prefix = (Options.Default.BrowseHysharePrefix ?? "hyshare:").Trim();
			string shareTag = prefix + galleryName;
			int failures = 0;

			foreach (BrowseItem item in selectedItems) {
				if (!await App.hydrusApi.AddTagsForFileToService(item.Hash, new[] { shareTag }, serviceKey)) {
					failures++;
				}
			}

			if (failures > 0) {
				this.LastError = failures + "/" + selectedItems.Count + " file(s) could not be tagged with \"" + shareTag + "\".";
				this.Notify();
				return null;
			}

			this.LastError = null;
			this.Notify();

			return HyshareGalleryUrl(galleryName) ?? "(set the hyshare base URL to get a link)";
		}

		/*
		============================================
		Private
		============================================
		*/

		/// <summary>Cache service-key → name for labelling per-service tag lists.</summary>
		private async Task<Dictionary<string, string>> LoadServiceNamesAsync()
		{
			var names = new Dictionary<string, string>();
			JObject all = await App.hydrusApi.GetServices();

			if (all != null) {
				foreach (var category in all) {
					if (!(category.Value is JArray arr)) {
						continue;
					}

					foreach (JObject service in arr.OfType<JObject>()) {
						string key = (string)service.GetValue("service_key");
						string name = (string)service.GetValue("name");

						if (!string.IsNullOrEmpty(key) && !names.ContainsKey(key)) {
							names[key] = name ?? key;
						}
					}
				}
			}

			this.serviceNames = names;
			return names;
		}

		private BrowseItem ParseItem(JObject o)
		{
			var item = new BrowseItem {
				FileId = (o["file_id"] ?? "").ToString(),
				Hash = (string)o["hash"] ?? "",
				Mime = (string)o["mime"] ?? "",
			};

			item.Width = (int?)o["width"] ?? 0;
			item.Height = (int?)o["height"] ?? 0;
			item.SizeBytes = (long?)o["size"] ?? 0;
			item.DurationMs = o["duration"]?.Type == JTokenType.Null ? null : (double?)o["duration"];
			item.HasAudio = (bool?)o["has_audio"] ?? false;
			item.IsInbox = (bool?)o["is_inbox"] ?? false;
			item.IsTrashed = (bool?)o["is_trashed"] ?? false;

			if (o["time_modified"] != null && o["time_modified"].Type != JTokenType.Null) {
				item.TimeModified = (long)Math.Floor((double)o["time_modified"]);
			}

			// Import time: earliest "current" time across the file's file services.
			if (o.SelectToken("file_services.current") is JObject current) {
				double? earliest = null;

				foreach (JProperty svc in current.Properties()) {
					if (svc.Value is JObject sv && sv["time_imported"] != null && sv["time_imported"].Type != JTokenType.Null) {
						double t = (double)sv["time_imported"];

						if (earliest == null || t < earliest) {
							earliest = t;
						}
					}
				}

				if (earliest != null) {
					item.TimeImported = (long)Math.Floor(earliest.Value);
				}
			}

			if (o["known_urls"] is JArray urls) {
				foreach (JToken url in urls) {
					string u = (string)url;

					if (!string.IsNullOrEmpty(u)) {
						item.KnownUrls.Add(u);
					}
				}
			}

			// Current display tags per service. The virtual "all known tags" domain
			// (service key = hex of that string) is the union — use it for AllTags and
			// skip it in the per-service view.
			const string ALL_KNOWN_TAGS_KEY = "616c6c206b6e6f776e2074616773";
			var allTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			if (o["tags"] is JObject tagsObj) {
				foreach (JProperty svc in tagsObj.Properties()) {
					var currentTags = new List<string>();

					if (svc.Value is JObject svcObj && svcObj.SelectToken("display_tags.0") is JArray display) {
						foreach (JToken tag in display) {
							string t = (string)tag;

							if (!string.IsNullOrEmpty(t)) {
								currentTags.Add(t);
								allTags.Add(t);
							}
						}
					}

					if (svc.Name == ALL_KNOWN_TAGS_KEY || currentTags.Count == 0) {
						continue;
					}

					string serviceName = this.serviceNames.TryGetValue(svc.Name, out string n) ? n : svc.Name;
					currentTags.Sort(StringComparer.OrdinalIgnoreCase);
					item.TagsByService.Add(new KeyValuePair<string, List<string>>(serviceName, currentTags));
				}
			}

			item.AllTags.AddRange(allTags);

			return item;
		}
	}
}
