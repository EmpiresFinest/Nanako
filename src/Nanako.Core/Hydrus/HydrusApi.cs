using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Nanako.Properties;
using Newtonsoft.Json.Linq;
using Directory = System.IO.Directory;

namespace Nanako
{
	/// <summary>
	/// Client for the Hydrus network client API.
	///
	/// Ported from the WPF app's HttpWebRequest-based implementation to HttpClient
	/// with genuine async I/O. The desktop version surfaced connection errors with a
	/// WPF MessageBox; here we store the message in <see cref="LastErrorMessage"/> and
	/// raise <see cref="Unreachable"/> so the web layer can present it instead.
	/// </summary>
	public class HydrusApi
	{
		const int METADATA_BATCH_SIZE = 1000;

		// Will turn true if the API is unreachable
		private bool unreachable = false;
		private string lastErrorMessage = null;

		private ushort clientVersion = 0;
		private ushort apiVersion = 0;

		// One shared HttpClient with transparent decompression. Absolute URIs are passed
		// per-request so a changed host in settings is picked up immediately.
		private static readonly HttpClient httpClient = new HttpClient(new HttpClientHandler {
			AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
		});

		/*
		============================================
		Public
		============================================
		*/

		#region Public

		/// <summary>
		/// Get all the available services.
		/// </summary>
		public async Task<JObject> GetServices()
		{
			string json = await this.GetRequestAsync("/get_services");

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			return JObject.Parse(json);
		}

		/// <summary>
		/// Query Hydrus and obtain file IDs from a list of tags.
		/// </summary>
		public async Task<JArray> SearchFiles(string[] tags, bool inbox=false, bool archive=false, string tagServiceKey = null, string fileServiceKey=null)
		{
			string route = "/get_files/search_files?";
			bool doesSearchFilesSupportsServiceArguments = await this.DoesSearchFilesSupportsServiceArguments();

			route += "system_inbox=" + this.BoolToString(inbox);
			route += "&system_archive=" + this.BoolToString(archive);

			if (doesSearchFilesSupportsServiceArguments) {
				if (tagServiceKey != null) {
					route += "&tag_service_key=" + tagServiceKey;
				}

				if (fileServiceKey != null) {
					route += "&file_service_key=" + fileServiceKey;
				}
			}

			route += "&tags=" + System.Uri.EscapeDataString(
				Newtonsoft.Json.JsonConvert.SerializeObject(tags)
			);

			string json = await this.GetRequestAsync(route);

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			dynamic parsed = JObject.Parse(json);

			return parsed.file_ids;
		}

		/// <summary>
		/// Full-control file search for the Browse tab: raw tag list (strings, or
		/// nested JArrays for OR groups; system predicates pass through as text),
		/// explicit file/tag domains and the Hydrus sort enum. Returns the matching
		/// file ids in sorted order, or null on failure.
		/// </summary>
		public async Task<JArray> SearchFilesSorted(JArray tags, string fileServiceKey, string tagServiceKey, int fileSortType, bool fileSortAsc)
		{
			string route = "/get_files/search_files?file_sort_type=" + fileSortType
				+ "&file_sort_asc=" + this.BoolToString(fileSortAsc);

			if (!string.IsNullOrEmpty(fileServiceKey)) {
				route += "&file_service_key=" + fileServiceKey;
			}

			if (!string.IsNullOrEmpty(tagServiceKey)) {
				route += "&tag_service_key=" + tagServiceKey;
			}

			route += "&tags=" + System.Uri.EscapeDataString(
				Newtonsoft.Json.JsonConvert.SerializeObject(tags ?? new JArray())
			);

			string json = await this.GetRequestAsync(route);

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			dynamic parsed = JObject.Parse(json);

			return parsed.file_ids;
		}

		/// <summary>
		/// Get a file's metadata from its ID.
		/// </summary>
		public async Task<JArray> GetFilesMetadata(JArray fileIds)
		{
			// We're limited by how long the URL can be as EscapeDataString() won't accept to work with strings longer than 32766 chars
			// So we'll query the metadata by batches of 1000

			if (fileIds.Count <= METADATA_BATCH_SIZE) {
				return await this.GetBatchMetadata(fileIds);
			}

			JArray metadata = new JArray();
			JArray batch = new JArray();

			while (fileIds.Count > 0) {
				// End now
				if (fileIds.Count <= METADATA_BATCH_SIZE) {
					metadata.Merge(await this.GetBatchMetadata(fileIds));

					return metadata;
				}

				// Fill the batch while emptying fileIds
				batch.Add(fileIds[0]);
				fileIds.Remove(fileIds[0]);

				// Batch is ready to be used
				if (batch.Count >= METADATA_BATCH_SIZE) {
					metadata.Merge(await this.GetBatchMetadata(batch));
					batch.Clear();
				}
			}

			return metadata;
		}

		/// <summary>
		/// Send tags to Hydrus for a file (on the configured destination tag service).
		/// Pass an explicit <paramref name="tags"/> list to send a subset (e.g. content
		/// tags only, with workflow status tags routed elsewhere); when null, all of the
		/// result's non-hidden tags are sent.
		/// </summary>
		public async Task<bool> SendTagsForFile(Result result, IEnumerable<Tag> tags = null)
		{
			string tagServiceNameOrKey = await this.GetTagServiceNameOrKey();

			// Missing tag service
			if (string.IsNullOrEmpty(tagServiceNameOrKey)) {
				result.AddWarning("Hydrus: tags not sent - please go to Settings > Hydrus API and select a tag service");

				return false;
			}

			bool shouldUseTagServiceKeyInsteadOfName = await this.ShouldUseTagServiceKeyInsteadOfName();
			List<Tag> toSend = (tags ?? result.NonHiddenTags).ToList();

			string postData = (@"{
				""hash"": """ + result.Local.Hash + @""",
				""" + (shouldUseTagServiceKeyInsteadOfName ? "service_keys_to_tags" : "service_names_to_tags") + @""": {
					""" + tagServiceNameOrKey + @""": [" + this.TagsListToString(toSend) + @"]
				}
			}");

			return await this.PostRequestAsync("/add_tags/add_tags", postData) != null;
		}

		/// <summary>
		/// Delete one or more tags from an existing file (by hash) in the configured
		/// tag service. Uses the action-based form of /add_tags/add_tags with action
		/// "1" (delete). Local tag services accept 0=add / 1=delete.
		/// </summary>
		public async Task<bool> RemoveTagsForFile(string fileHash, System.Collections.Generic.IEnumerable<string> tags)
		{
			if (string.IsNullOrEmpty(fileHash) || tags == null) {
				return false;
			}

			System.Collections.Generic.List<Tag> tagObjects = new System.Collections.Generic.List<Tag>();

			foreach (string tag in tags) {
				if (!string.IsNullOrWhiteSpace(tag)) {
					tagObjects.Add(new Tag(tag.Trim(), true));
				}
			}

			if (tagObjects.Count < 1) {
				return false;
			}

			string tagServiceNameOrKey = await this.GetTagServiceNameOrKey();

			if (string.IsNullOrEmpty(tagServiceNameOrKey)) {
				return false;
			}

			bool shouldUseTagServiceKeyInsteadOfName = await this.ShouldUseTagServiceKeyInsteadOfName();

			string postData = (@"{
				""hash"": """ + fileHash + @""",
				""" + (shouldUseTagServiceKeyInsteadOfName ? "service_keys_to_actions_to_tags" : "service_names_to_actions_to_tags") + @""": {
					""" + tagServiceNameOrKey + @""": {
						""1"": [" + this.TagsListToString(tagObjects) + @"]
					}
				}
			}");

			return await this.PostRequestAsync("/add_tags/add_tags", postData) != null;
		}

		/// <summary>
		/// Remove a tag from EVERY local tag service on the file that actually carries it.
		///
		/// The processing marker can live in a different local tag service than the one
		/// configured as the write-back destination (it may have been added by hand in
		/// Hydrus, or the destination was changed after tagging). A single-service delete
		/// against the destination then silently no-ops — Hydrus still answers 200 — so the
		/// tag lingers. This reads the file's current tags and issues an action-1 delete
		/// only against the local services that genuinely hold the tag.
		///
		/// Returns true when the tag is gone from every local service (deleted where
		/// present, or not present anywhere). Returns false if a delete call failed.
		/// </summary>
		public async Task<bool> RemoveTagFromLocalServices(string fileHash, string tag)
		{
			if (string.IsNullOrEmpty(fileHash) || string.IsNullOrWhiteSpace(tag)) {
				return false;
			}

			string wanted = tag.Trim();
			List<string> serviceKeys = await this.GetLocalTagServiceKeysHavingTag(fileHash, wanted);

			// Not present in any local service: nothing to remove, treat as success.
			if (serviceKeys.Count == 0) {
				return true;
			}

			// Reuse the tag-escaping the add path uses.
			string tagJson = "[" + this.TagsListToString(new List<Tag> { new Tag(wanted, true) }) + "]";
			bool allOk = true;

			foreach (string serviceKey in serviceKeys) {
				string postData = @"{
					""hash"": """ + fileHash + @""",
					""service_keys_to_actions_to_tags"": {
						""" + serviceKey + @""": {
							""1"": " + tagJson + @"
						}
					}
				}";

				if (await this.PostRequestAsync("/add_tags/add_tags", postData) == null) {
					allOk = false;
				}
			}

			return allOk;
		}

		/// <summary>
		/// Return the keys of the LOCAL tag services whose CURRENT tags on the given file
		/// include <paramref name="tag"/>. Only local tag services are considered, as they
		/// are the only ones an action-1 delete can act on. Empty on any lookup failure.
		/// </summary>
		private async Task<List<string>> GetLocalTagServiceKeysHavingTag(string fileHash, string tag)
		{
			var found = new List<string>();

			// The set of local tag service keys (repositories can't take an action-1 delete).
			var localKeys = new HashSet<string>();
			JObject services = await this.GetServices();

			if (services != null && services["local_tags"] is JArray localArr) {
				foreach (JObject svc in localArr.OfType<JObject>()) {
					string key = (string)svc["service_key"];

					if (!string.IsNullOrEmpty(key)) {
						localKeys.Add(key);
					}
				}
			}

			if (localKeys.Count == 0) {
				return found;
			}

			string json = await this.GetRequestAsync(
				"/get_files/file_metadata?hashes=" + System.Uri.EscapeDataString("[\"" + fileHash + "\"]"));

			if (string.IsNullOrEmpty(json)) {
				return found;
			}

			JObject file;

			try {
				dynamic parsed = JObject.Parse(json);
				JArray metadata = parsed.metadata;

				if (metadata == null || metadata.Count == 0) {
					return found;
				}

				file = metadata[0] as JObject;
			} catch {
				return found;
			}

			JObject tags = file?["tags"] as JObject;

			if (tags == null) {
				return found;
			}

			foreach (JProperty prop in tags.Properties()) {
				if (!localKeys.Contains(prop.Name)) {
					continue;
				}

				JObject svc = prop.Value as JObject;
				JObject storage = svc?["storage_tags"] as JObject;
				JArray current = storage?["0"] as JArray; // status "0" = current mappings

				if (current == null) {
					continue;
				}

				foreach (JToken t in current) {
					if (string.Equals((string)t, tag, System.StringComparison.Ordinal)) {
						found.Add(prop.Name);
						break;
					}
				}
			}

			return found;
		}

		/// <summary>
		/// Add one or more tags to an existing file (by hash) in the configured tag
		/// service. Uses the action-based form of /add_tags/add_tags with action "0"
		/// (add). Used by the inbox monitor to stamp a file as "processing".
		/// </summary>
		public async Task<bool> AddTagsForFile(string fileHash, System.Collections.Generic.IEnumerable<string> tags)
		{
			if (string.IsNullOrEmpty(fileHash) || tags == null) {
				return false;
			}

			System.Collections.Generic.List<Tag> tagObjects = new System.Collections.Generic.List<Tag>();

			foreach (string tag in tags) {
				if (!string.IsNullOrWhiteSpace(tag)) {
					tagObjects.Add(new Tag(tag.Trim(), true));
				}
			}

			if (tagObjects.Count < 1) {
				return false;
			}

			string tagServiceNameOrKey = await this.GetTagServiceNameOrKey();

			if (string.IsNullOrEmpty(tagServiceNameOrKey)) {
				return false;
			}

			bool shouldUseTagServiceKeyInsteadOfName = await this.ShouldUseTagServiceKeyInsteadOfName();

			string postData = (@"{
				""hash"": """ + fileHash + @""",
				""" + (shouldUseTagServiceKeyInsteadOfName ? "service_keys_to_actions_to_tags" : "service_names_to_actions_to_tags") + @""": {
					""" + tagServiceNameOrKey + @""": {
						""0"": [" + this.TagsListToString(tagObjects) + @"]
					}
				}
			}");

			return await this.PostRequestAsync("/add_tags/add_tags", postData) != null;
		}

		/// <summary>
		/// Add tags to a file targeting an EXPLICIT tag service by key (e.g. the user's
		/// "ai_tags" service), independent of the main tag service configured for the
		/// booru flow. Always uses the modern service_keys form. Used by the local AI
		/// tagger so predicted tags stay separate from curated booru tags.
		/// </summary>
		public async Task<bool> AddTagsForFileToService(string fileHash, System.Collections.Generic.IEnumerable<string> tags, string tagServiceKey)
		{
			if (string.IsNullOrEmpty(fileHash) || string.IsNullOrEmpty(tagServiceKey) || tags == null) {
				return false;
			}

			System.Collections.Generic.List<Tag> tagObjects = new System.Collections.Generic.List<Tag>();

			foreach (string tag in tags) {
				if (!string.IsNullOrWhiteSpace(tag)) {
					tagObjects.Add(new Tag(tag.Trim(), true));
				}
			}

			if (tagObjects.Count < 1) {
				return false;
			}

			string postData = (@"{
				""hash"": """ + fileHash + @""",
				""service_keys_to_actions_to_tags"": {
					""" + tagServiceKey + @""": {
						""0"": [" + this.TagsListToString(tagObjects) + @"]
					}
				}
			}");

			return await this.PostRequestAsync("/add_tags/add_tags", postData) != null;
		}

		/// <summary>
		/// Add workflow status / marker tags (nanako:found / not found / processing /
		/// replaced) to a file, targeting the dedicated status tag service when one is
		/// configured (<see cref="Settings.HydrusStatusTagServiceKey"/>), otherwise the
		/// main destination service. Shared by the inbox monitor and the manual send flow
		/// so both agree on where the bookkeeping markers land.
		/// </summary>
		public async Task<bool> AddStatusTagsForFile(string fileHash, System.Collections.Generic.IEnumerable<string> tags)
		{
			string statusKey = (Settings.Default.HydrusStatusTagServiceKey ?? "").Trim();

			if (statusKey.Length > 0) {
				return await this.AddTagsForFileToService(fileHash, tags, statusKey);
			}

			// No dedicated status service: fall back to the destination. Prefer its key
			// (modern API); a legacy name-only config still resolves via AddTagsForFile.
			string destKey = (Settings.Default.HydrusTagServiceKey ?? "").Trim();

			if (destKey.Length > 0) {
				return await this.AddTagsForFileToService(fileHash, tags, destKey);
			}

			return await this.AddTagsForFile(fileHash, tags);
		}

		/// <summary>
		/// Send a single URL to Hydrus.
		/// </summary>
		public async Task<bool> SendUrl(Result result, string url)
		{
			if (url == null) {
				result.AddWarning("Hydrus: URL not sent - no URL found for this file");

				return false;
			}

			// Case 2 sends the URL ONLY: Hydrus re-downloads the better remote version and
			// imports its tags through its own downloader. We deliberately do NOT attach our
			// tags here — tagging the existing file is Case 1's job. Any duplicate handling
			// (pairing the original with the re-download) happens afterwards via the
			// SetOriginalAsDuplicate reconciler, not here.
			string postData = @"{
				""url"" : """ + url + @"""
			}";

			return await this.PostRequestAsync("/add_urls/add_url", postData) != null;
		}

		/// <summary>
		/// Import a file into Hydrus.
		/// http://hydrusnetwork.github.io/hydrus/help/client_api.html#add_files_add_file
		/// </summary>
		public async Task<string> ImportFile(Result result)
		{
			string postData = @"{""path"" : """ + result.LocalImageFilePath.Replace('\\', '/') + @"""}";
			string response = await this.PostRequestAsync("/add_files/add_file", postData);

			if (string.IsNullOrEmpty(response)) {
				return null;
			}

			dynamic data = JObject.Parse(response);
			int status = (int)data.status;

			if (status == 3) {
				result.AddWarning("Hydrus: not imported - previously deleted");
			} else if (status == 4) {
				result.AddWarning("Hydrus: not imported - failed to import");
			} else if (status == 7) {
				result.AddWarning("Hydrus: not imported - vetoed");
			}

			return data.hash;
		}

		/// <summary>
		/// Retrieve a file's thumbnail and store it in the thumbs folder.
		/// </summary>
		public Task<string> DownloadThumbnailAsync(HydrusMetadata hydrusMetadata, string thumbsDir)
		{
			return this.DownloadThumbnail(hydrusMetadata, thumbsDir);
		}

		/// <summary>
		/// Retrieve a file's FULL image bytes (not the thumbnail). Used by the local AI
		/// tagger, which needs real resolution — Hydrus thumbnails are too small for
		/// accurate predictions. Returns null on failure.
		/// </summary>
		public async Task<byte[]> GetFileBytesAsync(string fileId)
		{
			if (string.IsNullOrEmpty(fileId)) {
				return null;
			}

			try {
				HttpRequestMessage request = this.CreateRequest(HttpMethod.Get, "/get_files/file?file_id=" + fileId);

				using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
					response.EnsureSuccessStatusCode();

					return await response.Content.ReadAsByteArrayAsync();
				}
			} catch {
				return null;
			}
		}

		/// <summary>
		/// Retrieve a file's Hydrus thumbnail bytes. Hydrus always renders thumbnails as
		/// a still PNG/JPEG — even for videos/animated files it extracts a representative
		/// frame — so this is the AI tagger's reference image for files whose full bytes
		/// can't be decoded directly (video). Returns null on failure.
		/// </summary>
		public async Task<byte[]> GetThumbnailBytesAsync(string fileId)
		{
			if (string.IsNullOrEmpty(fileId)) {
				return null;
			}

			try {
				HttpRequestMessage request = this.CreateRequest(HttpMethod.Get, "/get_files/thumbnail?file_id=" + fileId);

				using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
					response.EnsureSuccessStatusCode();

					return await response.Content.ReadAsByteArrayAsync();
				}
			} catch {
				return null;
			}
		}

		/// <summary>
		/// Open a streaming response for a file's full bytes, forwarding an optional
		/// Range header (Hydrus supports range requests, so video seeking works). The
		/// caller owns the returned response and must dispose it. Null on failure.
		/// </summary>
		public async Task<HttpResponseMessage> GetFileResponseAsync(string fileId, string rangeHeader = null)
		{
			if (string.IsNullOrEmpty(fileId)) {
				return null;
			}

			try {
				HttpRequestMessage request = this.CreateRequest(HttpMethod.Get, "/get_files/file?file_id=" + fileId);

				if (!string.IsNullOrEmpty(rangeHeader)) {
					request.Headers.TryAddWithoutValidation("Range", rangeHeader);
				}

				HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

				if (!response.IsSuccessStatusCode) {
					response.Dispose();
					return null;
				}

				return response;
			} catch {
				return null;
			}
		}

		/// <summary>Move a file out of the inbox (archive it).</summary>
		public async Task<bool> ArchiveFileAsync(string fileHash)
		{
			if (string.IsNullOrEmpty(fileHash)) {
				return false;
			}

			return await this.PostRequestAsync("/add_files/archive_files", @"{""hash"": """ + fileHash + @"""}") != null;
		}

		/// <summary>Move a file back into the inbox (unarchive it).</summary>
		public async Task<bool> UnarchiveFileAsync(string fileHash)
		{
			if (string.IsNullOrEmpty(fileHash)) {
				return false;
			}

			return await this.PostRequestAsync("/add_files/unarchive_files", @"{""hash"": """ + fileHash + @"""}") != null;
		}

		/// <summary>Archive many files (batched requests). False if any batch failed.</summary>
		public Task<bool> ArchiveFilesAsync(IEnumerable<string> fileHashes)
		{
			return this.PostHashBatchesAsync("/add_files/archive_files", fileHashes, null);
		}

		/// <summary>Put many files back into the inbox (batched). False if any batch failed.</summary>
		public Task<bool> UnarchiveFilesAsync(IEnumerable<string> fileHashes)
		{
			return this.PostHashBatchesAsync("/add_files/unarchive_files", fileHashes, null);
		}

		/// <summary>
		/// Delete files (batched). No file service is passed, so Hydrus moves them to the
		/// trash from every local file domain — recoverable until the trash is emptied.
		/// Needs the "import and delete files" permission. False if any batch failed.
		/// </summary>
		public Task<bool> DeleteFilesAsync(IEnumerable<string> fileHashes, string reason = null)
		{
			JObject extra = string.IsNullOrWhiteSpace(reason) ? null : new JObject { ["reason"] = reason.Trim() };

			return this.PostHashBatchesAsync("/add_files/delete_files", fileHashes, extra);
		}

		/// <summary>Restore files from the trash to the local domains they were deleted from (batched).</summary>
		public Task<bool> UndeleteFilesAsync(IEnumerable<string> fileHashes)
		{
			return this.PostHashBatchesAsync("/add_files/undelete_files", fileHashes, null);
		}

		/// <summary>POST {"hashes": [...]} (plus any extra fields) in batches of 256.</summary>
		private async Task<bool> PostHashBatchesAsync(string route, IEnumerable<string> fileHashes, JObject extra)
		{
			List<string> hashes = (fileHashes ?? Enumerable.Empty<string>())
				.Where(h => !string.IsNullOrEmpty(h))
				.Distinct()
				.ToList();

			for (int offset = 0; offset < hashes.Count; offset += 256) {
				JObject body = extra != null ? (JObject)extra.DeepClone() : new JObject();
				body["hashes"] = new JArray(hashes.Skip(offset).Take(256));

				if (await this.PostRequestAsync(route, body.ToString(Newtonsoft.Json.Formatting.None)) == null) {
					return false;
				}
			}

			return true;
		}

		/// <summary>
		/// Associate a URL with a file.
		/// </summary>
		public async Task<bool> AssociateUrl(string fileHash, string url)
		{
			string postData = @"{""url_to_add"": """ + url + @""", ""hash"": """ + fileHash + @"""}";

			return await this.PostRequestAsync("/add_urls/associate_url", postData) != null;
		}

		/// <summary>
		/// Ask Hydrus which file(s) it associates with a URL. For a URL we previously
		/// sent, this resolves — deterministically, from Hydrus's URL index — to the
		/// resulting file hash(es) and their import status once the download completes.
		/// Returns null on a request failure; an empty list means the URL is known but
		/// has no file yet (still downloading / unrecognised).
		/// </summary>
		public async Task<List<HydrusUrlFile>> GetUrlFiles(string url)
		{
			if (string.IsNullOrEmpty(url)) {
				return null;
			}

			string json = await this.GetRequestAsync("/add_urls/get_url_files?url=" + System.Uri.EscapeDataString(url));

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			List<HydrusUrlFile> files = new List<HydrusUrlFile>();

			try {
				dynamic parsed = JObject.Parse(json);
				JArray statuses = parsed.url_file_statuses;

				if (statuses != null) {
					foreach (JToken token in statuses) {
						JObject status = token as JObject;

						if (status == null) {
							continue;
						}

						files.Add(new HydrusUrlFile {
							Status = (int?)status["status"] ?? 0,
							Hash = (string)status["hash"],
							Note = (string)status["note"]
						});
					}
				}
			} catch {
				return null;
			}

			return files;
		}

		/// <summary>
		/// Mark two files as a POTENTIAL duplicate pair so they surface in Hydrus's
		/// built-in duplicate filter. This never merges or deletes anything — the user
		/// resolves the pair (comparing side-by-side, deleting the worse) in Hydrus.
		/// (relationship 0 = potential duplicates in the manage_file_relationships API.)
		/// </summary>
		public async Task<bool> SetPotentialDuplicate(string hashA, string hashB)
		{
			if (string.IsNullOrEmpty(hashA) || string.IsNullOrEmpty(hashB) || hashA == hashB) {
				return false;
			}

			string postData = @"{
				""relationships"": [
					{
						""hash_a"": """ + hashA + @""",
						""hash_b"": """ + hashB + @""",
						""relationship"": 0,
						""do_default_content_merge"": false
					}
				]
			}";

			return await this.PostRequestAsync("/manage_file_relationships/set_file_relationships", postData) != null;
		}

		/// <summary>
		/// Get client pages.
		/// </summary>
		public async Task<JArray> GetPages()
		{
			string json = await this.GetRequestAsync("/manage_pages/get_pages");

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			dynamic pages = JObject.Parse(json);

			if (pages == null || pages.pages == null) {
				return null;
			}

			// Returns pages contained in the top page
			return pages.pages.pages;
		}

		/// <summary>
		/// Focus a page by its page key.
		/// </summary>
		public async Task<bool> FocusPage(string pageKey)
		{
			string postData = @"{""page_key"": """ + pageKey + @"""}";

			return await this.PostRequestAsync("/manage_pages/focus_page", postData) != null;
		}

		/// <summary>
		/// Try to get a page with a given name, return its page key if found.
		/// </summary>
		public async Task<string> GetPageNamed(string pageName, bool focus=false)
		{
			JArray pages = await this.GetPages();

			if (pages == null || pages.Count < 1) {
				return null;
			}

			foreach (JToken jToken in pages) {
				JObject page = jToken.Value<JObject>();
				string name = page.GetValue("name").ToString();

				if (name != pageName) {
					continue;
				}

				string pageKey = page.GetValue("page_key").ToString();

				if (Settings.Default.FocusHydrusPage && focus && pageKey != null) {
					await this.FocusPage(pageKey);
				}

				return pageKey;
			}

			return null;
		}

		/// <summary>
		/// Display a single file in a page.
		/// </summary>
		public async Task<bool> AddFileToPage(string pageKey, string fileHash)
		{
			string postData = @"{""page_key"": """ + pageKey + @""", ""hashes"": [""" + fileHash + @"""]}";

			return await this.PostRequestAsync("/manage_pages/add_files", postData) != null;
		}

		/// <summary>
		/// Display multiple files in a page.
		/// </summary>
		public async Task<bool> AddFilesToPage(string pageKey, List<string> fileHashes)
		{
			string hashes = "";

			for (int i = 0; i < fileHashes.Count; i++) {
				hashes += @"""" + fileHashes[i] + @"""";

				if (i < fileHashes.Count - 1) {
					hashes += ", ";
				}
			}

			string postData = @"{""page_key"": """ + pageKey + @""", ""hashes"": [" + hashes + @"]}";

			return await this.PostRequestAsync("/manage_pages/add_files", postData) != null;
		}

		/// <summary>
		/// Record that the API is unreachable and store a human-readable message
		/// (replaces the WPF MessageBox the desktop app used to show).
		/// </summary>
		public void ShowApiUnreachableMessage(string exceptionMessage)
		{
			this.unreachable = true;

			string message = "Unable to call the Hydrus API. ";
			message += "\n- Verify Hydrus is running with a configured local files API.";
			message += "\n- Verify the URL, access key and tag service in \"Settings\" > \"Hydrus API\".";

			if (exceptionMessage != null) {
				message += "\n\n" + exceptionMessage;
			}

			this.lastErrorMessage = message;
		}

		public void ResetUnreachableFlag()
		{
			this.unreachable = false;
			this.lastErrorMessage = null;
		}

		/**
		 * Updates the format of the API host string stored in settings.
		 */
		public void UpdateApiHostString()
		{
			// Deduplicate port in host string
			if (!string.IsNullOrEmpty(Settings.Default.HydrusApiHost)) {
				string host = Settings.Default.HydrusApiHost;
				int pos = host.LastIndexOf(":");

				if (pos > 0) {
					string port = Settings.Default.HydrusApiHost.Substring(pos);

					host = host.Substring(0, pos);
					pos = host.LastIndexOf(port);

					if (pos > 0) {
						Settings.Default.HydrusApiHost = host.Trim();
						Settings.Default.HydrusApiPort = null;
						Settings.Default.Save();
					}
				}
			}

			// Ensure compatibility with previous versions
			if (!string.IsNullOrEmpty(Settings.Default.HydrusApiPort)) {
				Settings.Default.HydrusApiHost += ':' + Settings.Default.HydrusApiPort;
				Settings.Default.HydrusApiPort = null;
				Settings.Default.Save();
			}
		}

		#endregion Public

		/*
		============================================
		Private
		============================================
		*/

		#region Private

		/// <summary>
		/// Retrieves client and API versions.
		/// </summary>
		private async Task RetrieveVersions()
		{
			// Already obtained
			if (this.clientVersion > 0 && this.apiVersion > 0) {
				return;
			}

			string json = await this.GetRequestAsync("/api_version");

			if (string.IsNullOrEmpty(json)) {
				return;
			}

			dynamic versions = JObject.Parse(json);

			this.clientVersion = (ushort)versions.hydrus_version;
			this.apiVersion = (ushort)versions.version;
		}

		/// <summary>
		/// Build an absolute request URI and attach the access key header.
		/// </summary>
		private HttpRequestMessage CreateRequest(HttpMethod method, string route)
		{
			this.UpdateApiHostString();

			HttpRequestMessage request = new HttpRequestMessage(method, Settings.Default.HydrusApiHost + route);
			request.Headers.TryAddWithoutValidation("Hydrus-Client-API-Access-Key", Settings.Default.HydrusApiAccessKey);

			return request;
		}

		private async Task<string> GetRequestAsync(string route)
		{
			HttpRequestMessage request;

			try {
				request = this.CreateRequest(HttpMethod.Get, route);
			} catch (System.UriFormatException) {
				return null;
			} catch (System.InvalidOperationException) {
				return null;
			}

			try {
				using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
					if (!response.IsSuccessStatusCode) {
						this.HandleHttpError(response.StatusCode);

						return null;
					}

					return await response.Content.ReadAsStringAsync();
				}
			} catch (HttpRequestException exception) {
				this.ShowApiUnreachableMessage(exception.Message);
			} catch (TaskCanceledException exception) {
				this.ShowApiUnreachableMessage(exception.Message);
			}

			return null;
		}

		private async Task<string> PostRequestAsync(string route, string postData)
		{
			HttpRequestMessage request;

			try {
				request = this.CreateRequest(HttpMethod.Post, route);
			} catch (System.UriFormatException) {
				return null;
			} catch (System.InvalidOperationException) {
				return null;
			}

			request.Content = new StringContent(postData, Encoding.UTF8, "application/json");

			try {
				using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
					if (!response.IsSuccessStatusCode) {
						this.HandleHttpError(response.StatusCode);

						return null;
					}

					return await response.Content.ReadAsStringAsync();
				}
			} catch (HttpRequestException exception) {
				this.ShowApiUnreachableMessage(exception.Message);
			} catch (TaskCanceledException exception) {
				this.ShowApiUnreachableMessage(exception.Message);
			}

			return null;
		}

		private void HandleHttpError(HttpStatusCode statusCode)
		{
			string message = "HTTP " + (int)statusCode + " (" + statusCode + ")";

			// A 400 error code can be due to an invalid tag service
			if ((int)statusCode == 400) {
				message += "\n\nPossible cause:";
				message += "\n- The selected tag service does not exists.";

				message += "\n\nPossible fix:";
				message += "\n- Go to \"Settings\" > \"Hydrus API\" and select a tag service";
			}

			this.ShowApiUnreachableMessage(message);
		}

		/// <summary>
		/// Write a thumbnail from Hydrus into the thumbs folder.
		/// </summary>
		private async Task<string> DownloadThumbnail(HydrusMetadata hydrusMetadata, string thumbsDir)
		{
			HttpRequestMessage request = this.CreateRequest(HttpMethod.Get, "/get_files/thumbnail?file_id=" + hydrusMetadata.FileId);

			Directory.CreateDirectory(thumbsDir);

			byte[] bytes;

			using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
				response.EnsureSuccessStatusCode();
				bytes = await response.Content.ReadAsByteArrayAsync();
			}

			// Hydrus renders thumbnails as PNG or JPEG regardless of the source file type
			// (a GIF's thumb is PNG, a video's is JPEG). Name the saved file by its ACTUAL
			// bytes, not the source mime, so it serves with the right content-type in the
			// review UI and uploads as a valid image to SauceNAO/IQDB.
			string ext = SniffImageExtension(bytes) ?? hydrusMetadata.Extension;
			string filePath = thumbsDir + "hydrus-file-" + hydrusMetadata.FileId + "." + ext;

			File.WriteAllBytes(filePath, bytes);

			return filePath;
		}

		/// <summary>
		/// Detect a still-image format from its magic bytes (PNG/JPEG/GIF/WebP/BMP), or
		/// null if unrecognised. Used to name Hydrus thumbnails by their real content.
		/// </summary>
		private static string SniffImageExtension(byte[] b)
		{
			if (b == null || b.Length < 4) {
				return null;
			}

			// PNG: 89 50 4E 47
			if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) {
				return "png";
			}

			// JPEG: FF D8 FF
			if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) {
				return "jpg";
			}

			// GIF: "GIF8"
			if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) {
				return "gif";
			}

			// BMP: "BM"
			if (b[0] == 0x42 && b[1] == 0x4D) {
				return "bmp";
			}

			// WebP: "RIFF"????"WEBP"
			if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46
				&& b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) {
				return "webp";
			}

			return null;
		}

		private string TagsListToString(List<Tag> tags)
		{
			string str = "";

			for (int i = 0; i < tags.Count; i++) {
				string tag = tags[i].Namespaced;

				tag = tag.Replace(@"\", @"\\");
				tag = tag.Replace("\"", "\\\"");

				str += "\"" + tag + "\"";

				if (i < tags.Count - 1) {
					str += ", ";
				}
			}

			return str;
		}

		private string BoolToString(bool value)
		{
			return value ? "true" : "false";
		}

		private async Task<JArray> GetBatchMetadata(JArray fileIds)
		{
			string param = Newtonsoft.Json.JsonConvert.SerializeObject(fileIds.ToArray());

			// EscapeDataString() won't accept to work with a string longer than 32766 chars
			if (param.Length > 32766) {
				return null;
			}

			try {
				param = System.Uri.EscapeDataString(param);
			} catch (System.UriFormatException) {
				return null;
			}

			string json = await this.GetRequestAsync("/get_files/file_metadata?file_ids=" + param);

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			dynamic parsed = JObject.Parse(json);

			return parsed.metadata;
		}

		/// <summary>
		/// List the WRITABLE tag services (local tag services + tag repositories) as
		/// (name, key) pairs — for the AI-tag service picker and auto-resolution. Excludes
		/// the virtual "all_known_tags" (not a write target).
		/// </summary>
		public async Task<System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>> GetTagServicesAsync()
		{
			var services = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
			JObject all = await this.GetServices();

			if (all == null) {
				return services;
			}

			foreach (var category in all) {
				string cat = (string)category.Key;

				if (cat != "local_tags" && cat != "tag_repositories") {
					continue;
				}

				if (!(category.Value is JArray arr)) {
					continue;
				}

				foreach (JObject service in arr) {
					string name = (string)service.GetValue("name");
					string key = (string)service.GetValue("service_key");

					if (!string.IsNullOrEmpty(key)) {
						services.Add(new System.Collections.Generic.KeyValuePair<string, string>(name, key));
					}
				}
			}

			return services;
		}

		/// <summary>
		/// List the file domains a search can target, as (name, key) pairs: local file
		/// domains first (e.g. "my files"), then the virtual umbrellas ("combined local
		/// media" etc.), trash, and file repositories. For the Browse tab's file
		/// service picker. Empty on failure.
		/// </summary>
		public async Task<System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>> GetFileServicesAsync()
		{
			var services = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
			JObject all = await this.GetServices();

			if (all == null) {
				return services;
			}

			// Category order defines picker order.
			string[] categories = { "local_files", "all_local_media", "all_local_files", "trash", "file_repositories" };

			foreach (string cat in categories) {
				if (!(all[cat] is JArray arr)) {
					continue;
				}

				foreach (JObject service in arr.OfType<JObject>()) {
					string name = (string)service.GetValue("name");
					string key = (string)service.GetValue("service_key");

					if (!string.IsNullOrEmpty(key)) {
						services.Add(new System.Collections.Generic.KeyValuePair<string, string>(name, key));
					}
				}
			}

			return services;
		}

		/// <summary>
		/// List every tag domain a search can run on, as (name, key) pairs: "all known
		/// tags" first (the client's default search domain), then local tag services and
		/// tag repositories. Broader than <see cref="GetTagServicesAsync"/>, which only
		/// lists WRITABLE services. Empty on failure.
		/// </summary>
		public async Task<System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>> GetSearchTagServicesAsync()
		{
			var services = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
			JObject all = await this.GetServices();

			if (all == null) {
				return services;
			}

			string[] categories = { "all_known_tags", "local_tags", "tag_repositories" };

			foreach (string cat in categories) {
				if (!(all[cat] is JArray arr)) {
					continue;
				}

				foreach (JObject service in arr.OfType<JObject>()) {
					string name = (string)service.GetValue("name");
					string key = (string)service.GetValue("service_key");

					if (!string.IsNullOrEmpty(key)) {
						services.Add(new System.Collections.Generic.KeyValuePair<string, string>(name, key));
					}
				}
			}

			return services;
		}

		/// <summary>
		/// Get the tag service name of the tag service key selected in the HydrusSetting window.
		/// For API versions under 21 we'll use the service name, but for version => 21 we'll use
		/// the service tag key instead as using the name is deprecated and will eventually be removed later.
		/// </summary>
		private async Task<string> GetTagServiceNameOrKey()
		{
			bool shouldUseTagServiceKeyInsteadOfName = await this.ShouldUseTagServiceKeyInsteadOfName();

			// Use the tag service name
			if (!shouldUseTagServiceKeyInsteadOfName) {
				return Settings.Default.HydrusTagService;
			}

			// We already have the tag service key
			if (!string.IsNullOrEmpty(Settings.Default.HydrusTagServiceKey)) {
				return Settings.Default.HydrusTagServiceKey;
			}

			// We don't have a tag service name either, abort
			if (string.IsNullOrEmpty(Settings.Default.HydrusTagService)) {
				return null;
			}

			// Tag service key is missing but we'll try to find the one corresponding to the tag service name we have
			JObject services = await this.GetServices();

			foreach (var item in services) {
				string key = (string)item.Key;

				// Not a tag service
				if (key != "local_tags" && key != "tag_repositories" && key != "all_known_tags") {
					continue;
				}

				JArray jArray = (JArray)item.Value;

				foreach (JObject service in jArray) {
					string tagServiceName = (string)service.GetValue("name");
					string tagServiceKey = (string)service.GetValue("service_key");

					if (tagServiceName != Settings.Default.HydrusTagService) {
						continue;
					}

					// Corresponding tag service key found
					Settings.Default.HydrusTagService = tagServiceName;
					Settings.Default.HydrusTagServiceKey = tagServiceKey;
					Settings.Default.Save();

					return tagServiceKey;
				}
			}

			return null;
		}

		/// <summary>
		/// Returns true if the /get_files/search_files API supports the following arguments:
		/// file_service_name, file_service_key, tag_service_name and tag_service_key.
		/// </summary>
		public async Task<bool> DoesSearchFilesSupportsServiceArguments()
		{
			await this.RetrieveVersions();

			return this.apiVersion >= 19;
		}

		/// <summary>
		/// Starting with API version 21, we'll use the tag service key instead of
		/// the tag service name as it's deprecated.
		/// </summary>
		public async Task<bool> ShouldUseTagServiceKeyInsteadOfName()
		{
			await this.RetrieveVersions();

			return this.apiVersion >= 21;
		}

		#endregion Private

		/*
		============================================
		Accessor
		============================================
		*/

		public bool Unreachable
		{
			get { return this.unreachable; }
		}

		/// <summary>
		/// Human-readable description of the last connection/API error, or null.
		/// </summary>
		public string LastErrorMessage
		{
			get { return this.lastErrorMessage; }
		}

		/// <summary>
		/// Tag autocomplete through Hydrus's own tag search, for the tag boxes. Returns
		/// (tag, count) pairs, most-used first; empty on failure or a blank search.
		/// </summary>
		public async Task<List<KeyValuePair<string, int>>> SearchTagsAsync(string search, string tagServiceKey)
		{
			var results = new List<KeyValuePair<string, int>>();

			if (string.IsNullOrWhiteSpace(search)) {
				return results;
			}

			string route = "/add_tags/search_tags?search=" + System.Uri.EscapeDataString(search.Trim());

			if (!string.IsNullOrEmpty(tagServiceKey)) {
				route += "&tag_service_key=" + tagServiceKey;
			}

			string json = await this.GetRequestAsync(route);

			if (string.IsNullOrEmpty(json)) {
				return results;
			}

			try {
				JObject parsed = JObject.Parse(json);

				if (parsed["tags"] is JArray tags) {
					foreach (JObject tag in tags.OfType<JObject>()) {
						string value = (string)tag["value"];

						if (!string.IsNullOrEmpty(value)) {
							results.Add(new KeyValuePair<string, int>(value, (int?)tag["count"] ?? 0));
						}
					}
				}
			} catch {
				// Unparseable answer: no suggestions rather than an error.
			}

			return results.OrderByDescending(t => t.Value).ToList();
		}

		/// <summary>
		/// Add tags to MANY files at once on an explicit tag service (batched by 256
		/// hashes). False if any batch failed.
		/// </summary>
		public async Task<bool> AddTagsForFilesToService(IEnumerable<string> fileHashes, IEnumerable<string> tags, string tagServiceKey)
		{
			if (string.IsNullOrEmpty(tagServiceKey) || fileHashes == null || tags == null) {
				return false;
			}

			List<Tag> tagObjects = tags
				.Where(t => !string.IsNullOrWhiteSpace(t))
				.Select(t => new Tag(t.Trim(), true))
				.ToList();

			List<string> hashes = fileHashes.Where(h => !string.IsNullOrEmpty(h)).Distinct().ToList();

			if (tagObjects.Count == 0 || hashes.Count == 0) {
				return false;
			}

			string tagJson = "[" + this.TagsListToString(tagObjects) + "]";

			for (int offset = 0; offset < hashes.Count; offset += 256) {
				string hashJson = new JArray(hashes.Skip(offset).Take(256)).ToString(Newtonsoft.Json.Formatting.None);

				string postData = @"{
					""hashes"": " + hashJson + @",
					""service_keys_to_actions_to_tags"": {
						""" + tagServiceKey + @""": {
							""0"": " + tagJson + @"
						}
					}
				}";

				if (await this.PostRequestAsync("/add_tags/add_tags", postData) == null) {
					return false;
				}
			}

			return true;
		}

		/// <summary>
		/// Remove tags from many files at once, from every LOCAL tag service that actually
		/// holds them — the batch form of <see cref="RemoveTagFromLocalServices"/>. Reads the
		/// files' metadata once, then issues one delete per (service, tag) carrying just the
		/// hashes that have it, so nothing is deleted where it was never present. When given,
		/// <paramref name="found"/> collects the tags that were present in a local service
		/// (the rest live only on a remote service or come from a sibling/parent).
		/// </summary>
		public async Task<bool> RemoveTagsFromFilesAsync(IEnumerable<string> fileIds, IEnumerable<string> tags, ICollection<string> found = null)
		{
			List<string> wanted = (tags ?? Enumerable.Empty<string>())
				.Where(t => !string.IsNullOrWhiteSpace(t))
				.Select(t => t.Trim())
				.Distinct()
				.ToList();

			var ids = new JArray();

			foreach (string id in (fileIds ?? Enumerable.Empty<string>()).Distinct()) {
				if (long.TryParse(id, out long numeric)) {
					ids.Add(numeric);
				}
			}

			if (wanted.Count == 0 || ids.Count == 0) {
				return true;
			}

			HashSet<string> localKeys = await this.GetLocalTagServiceKeysAsync();

			if (localKeys.Count == 0) {
				return true;
			}

			JArray metas = await this.GetFilesMetadata(ids);

			if (metas == null) {
				return false;
			}

			// service key -> tag -> the hashes carrying it in that service.
			var toDelete = new Dictionary<string, Dictionary<string, List<string>>>();

			foreach (JObject file in metas.OfType<JObject>()) {
				string hash = (string)file["hash"];

				if (string.IsNullOrEmpty(hash) || !(file["tags"] is JObject services)) {
					continue;
				}

				foreach (JProperty service in services.Properties()) {
					if (!localKeys.Contains(service.Name)) {
						continue;
					}

					JArray current = (service.Value as JObject)?.SelectToken("storage_tags.0") as JArray;

					if (current == null) {
						continue;
					}

					foreach (JToken token in current) {
						string tag = (string)token;

						if (tag == null || !wanted.Contains(tag)) {
							continue;
						}

						if (found != null && !found.Contains(tag)) {
							found.Add(tag);
						}

						if (!toDelete.TryGetValue(service.Name, out Dictionary<string, List<string>> byTag)) {
							byTag = new Dictionary<string, List<string>>();
							toDelete[service.Name] = byTag;
						}

						if (!byTag.TryGetValue(tag, out List<string> carrying)) {
							carrying = new List<string>();
							byTag[tag] = carrying;
						}

						carrying.Add(hash);
					}
				}
			}

			bool allOk = true;

			foreach (var service in toDelete) {
				foreach (var entry in service.Value) {
					string tagJson = "[" + this.TagsListToString(new List<Tag> { new Tag(entry.Key, true) }) + "]";

					for (int offset = 0; offset < entry.Value.Count; offset += 256) {
						string hashJson = new JArray(entry.Value.Skip(offset).Take(256)).ToString(Newtonsoft.Json.Formatting.None);

						string postData = @"{
							""hashes"": " + hashJson + @",
							""service_keys_to_actions_to_tags"": {
								""" + service.Key + @""": {
									""1"": " + tagJson + @"
								}
							}
						}";

						if (await this.PostRequestAsync("/add_tags/add_tags", postData) == null) {
							allOk = false;
						}
					}
				}
			}

			return allOk;
		}

		/*
		============================================
		Ratings and notes
		============================================
		*/

		/// <summary>The rating services: like/dislike, numerical stars, and counters.</summary>
		public async Task<List<HydrusRatingService>> GetRatingServicesAsync()
		{
			var result = new List<HydrusRatingService>();
			JObject all = await this.GetServices();

			if (all == null) {
				return result;
			}

			// Newer clients list the services under services_v2; older ones key them by id.
			IEnumerable<(string Key, JObject Service)> services =
				all["services_v2"] is JArray list ? list.OfType<JObject>().Select(s => ((string)s["service_key"], s))
				: all["services"] is JArray plain ? plain.OfType<JObject>().Select(s => ((string)s["service_key"], s))
				: all["services"] is JObject keyed ? keyed.Properties().Where(p => p.Value is JObject).Select(p => (p.Name, (JObject)p.Value))
				: Enumerable.Empty<(string, JObject)>();

			foreach (var (key, service) in services) {
				int type = (int?)service["type"] ?? -1;

				if (string.IsNullOrEmpty(key) || !System.Enum.IsDefined(typeof(HydrusRatingKind), type)) {
					continue;
				}

				result.Add(new HydrusRatingService {
					Key = key,
					Name = (string)service["name"] ?? key,
					Kind = (HydrusRatingKind)type,
					MinStars = (int?)service["min_stars"] ?? 0,
					MaxStars = (int?)service["max_stars"] ?? 5,
				});
			}

			return result;
		}

		/// <summary>
		/// Rate a file: a bool for like/dislike, an int for stars or a counter, null to clear.
		/// Needs the "edit ratings" permission.
		/// </summary>
		public async Task<bool> SetRatingAsync(string fileHash, string serviceKey, object rating)
		{
			var body = new JObject {
				["hash"] = fileHash,
				["rating_service_key"] = serviceKey,
				["rating"] = rating == null ? JValue.CreateNull() : JToken.FromObject(rating),
			};

			return await this.PostRequestAsync("/edit_ratings/set_rating", body.ToString(Newtonsoft.Json.Formatting.None)) != null;
		}

		/// <summary>Give many files the same rating (batched). False if any batch failed.</summary>
		public Task<bool> SetRatingAsync(IEnumerable<string> fileHashes, string serviceKey, bool? rating)
		{
			return this.PostHashBatchesAsync("/edit_ratings/set_rating", fileHashes, new JObject {
				["rating_service_key"] = serviceKey,
				["rating"] = rating,
			});
		}

		/// <summary>Whether the API key may edit ratings. Null when Hydrus didn't say.</summary>
		public async Task<bool?> CanEditRatingsAsync()
		{
			const int EDIT_RATINGS = 9;
			string json = await this.GetRequestAsync("/verify_access_key");

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			JObject access = JObject.Parse(json);

			return (bool?)access["permits_everything"] == true
				|| (access["basic_permissions"] is JArray granted && granted.Any(p => (int)p == EDIT_RATINGS));
		}

		/// <summary>A file's notes, name to text. Null when Hydrus didn't answer.</summary>
		public async Task<Dictionary<string, string>> GetNotesAsync(string fileId)
		{
			string json = await this.GetRequestAsync("/get_files/file_metadata?include_notes=true&file_ids=" + System.Uri.EscapeDataString("[" + fileId + "]"));

			if (string.IsNullOrEmpty(json)) {
				return null;
			}

			var notes = new Dictionary<string, string>();

			if (JObject.Parse(json).SelectToken("metadata[0].notes") is JObject found) {
				foreach (JProperty note in found.Properties()) {
					notes[note.Name] = (string)note.Value ?? "";
				}
			}

			return notes;
		}

		/// <summary>Add a note, or replace the one with that name. Needs the "edit file notes" permission.</summary>
		public async Task<bool> SetNoteAsync(string fileHash, string name, string text)
		{
			var body = new JObject { ["hash"] = fileHash, ["notes"] = new JObject { [name] = text } };

			return await this.PostRequestAsync("/add_notes/set_notes", body.ToString(Newtonsoft.Json.Formatting.None)) != null;
		}

		public async Task<bool> DeleteNoteAsync(string fileHash, string name)
		{
			var body = new JObject { ["hash"] = fileHash, ["note_names"] = new JArray(name) };

			return await this.PostRequestAsync("/add_notes/delete_notes", body.ToString(Newtonsoft.Json.Formatting.None)) != null;
		}

		/// <summary>Service keys of the LOCAL tag services — the only ones a delete can act on.</summary>
		public async Task<HashSet<string>> GetLocalTagServiceKeysAsync()
		{
			var keys = new HashSet<string>();
			JObject services = await this.GetServices();

			if (services != null && services["local_tags"] is JArray local) {
				foreach (JObject service in local.OfType<JObject>()) {
					string key = (string)service["service_key"];

					if (!string.IsNullOrEmpty(key)) {
						keys.Add(key);
					}
				}
			}

			return keys;
		}
	}

	/// <summary>Hydrus's service type numbers for the three kinds of rating.</summary>
	public enum HydrusRatingKind
	{
		Stars = 6,
		Like = 7,
		Counter = 22,
	}

	public sealed class HydrusRatingService
	{
		public string Key { get; set; }
		public string Name { get; set; }
		public HydrusRatingKind Kind { get; set; }
		public int MinStars { get; set; }
		public int MaxStars { get; set; }
	}

	/// <summary>
	/// One file Hydrus associates with a URL, as returned by get_url_files.
	/// Status mirrors Hydrus's import status: 0 unknown, 1 successful/new,
	/// 2 already in db, 3 deleted, 4 failed, 7 vetoed.
	/// </summary>
	public sealed class HydrusUrlFile
	{
		public int Status { get; set; }
		public string Hash { get; set; }
		public string Note { get; set; }

		/// <summary>True when Hydrus has a concrete imported file for the URL (new or already-in-db).</summary>
		public bool IsImported
		{
			get { return (this.Status == 1 || this.Status == 2) && !string.IsNullOrEmpty(this.Hash); }
		}
	}
}
