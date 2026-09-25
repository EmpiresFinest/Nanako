using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Options = Hatate.Properties.Settings;

namespace Hatate
{
	/// <summary>
	/// UI-free port of the search-loop orchestration that used to live in the WPF
	/// <c>MainWindow</c>. Operates on a list of <see cref="Result"/> objects rather
	/// than a ListBox, and replaces every UI touch-point (status label, item
	/// refresh, timer, message boxes) with events so the web layer can drive and
	/// observe it.
	///
	/// Original methods folded in here: NextSearch / SearchFile / SearchWithIqdb /
	/// SearchWithSauceNao / GetMatchWithBestSourceOrdering / CheckMatches /
	/// PortTagsOfMatchToResult / AddSearchEngineTags / AddHatateTags /
	/// ParseBooruPage / HandleAutoSendToHydrus, plus the ignoreds/whitelist
	/// loading and IsTagInIgnoreds / IsTagAllowed helpers.
	///
	/// Two deliberate behavioural changes from the desktop app, both demanded by
	/// the new deployment model:
	///   1. Input is Hydrus-only. There is no local-PC image loading, so the
	///      System.Drawing thumbnail generation is gone; the "thumbnail" is simply
	///      the file Hydrus handed us (already downloaded by the query step).
	///   2. Write-back NEVER imports a file. Case 1 (our copy is as-good-or-better)
	///      adds tags + associates the source URL to the EXISTING Hydrus hash;
	///      case 2 (remote is better) sends the URL only so Hydrus re-downloads.
	///      The old "import the local file" branch is removed and guarded against.
	///
	/// All Hydrus write-back is additionally gated behind
	/// <see cref="EnableHydrusWriteback"/> (default <c>false</c>) so the first
	/// integration runs can be proven read-only before anything is sent back.
	/// </summary>
	public class SearchService
	{
		// Shared: a new client per search created (and never released) its own HTTP
		// connection pool every time.
		private static readonly IqdbApi.IqdbClient iqdbClient = new IqdbApi.IqdbClient();

		private const string TXT_IGNOREDS     = "ignoreds.txt";
		private const string TXT_ALLOWEDS     = "alloweds.txt";
		private const string TXT_MATCHED_URLS = "matched_urls.txt";

		private List<string> ignoreds = new List<string>();
		private List<string> alloweds = new List<string>();

		private int found = 0;
		private int notFound = 0;
		private int lastSearchedInSeconds = 0;
		private bool stopped = false;

		// Set by the engine methods when a search call throws or returns an error, so the
		// per-image log can distinguish a genuine "no match" from a failed request. Reset
		// at the start of every attempt.
		private string lastEngineError = null;

		public SearchService()
		{
			this.LoadIgnoredTags();
			this.LoadAllowedTags();
		}

		/*
		============================================
		Events
		============================================
		*/

		/// <summary>Human-readable status messages (replaces SetStatus).</summary>
		public event Action<string> StatusChanged;

		/// <summary>Raised after a single result finished searching (replaces the
		/// ListBox refresh + UpdateRightView).</summary>
		public event Action<Result> ResultUpdated;

		/// <summary>Raised whenever the running counters change (replaces UpdateLabels).</summary>
		public event Action<SearchProgress> ProgressChanged;

		/// <summary>Raised when searching is force-stopped (e.g. SauceNAO daily
		/// limit reached). Carries the reason.</summary>
		public event Action<string> SearchStopped;

		/// <summary>Raised once per image search attempt with the engine and what it
		/// returned (found / not found / rate limited / error), for the Logs page.</summary>
		public event Action<SearchLogEntry> Logged;

		/*
		============================================
		Configuration
		============================================
		*/

		/// <summary>
		/// Master safety switch for sending anything back to Hydrus. While false
		/// (the default) the loop searches and fills in every result but performs
		/// no tag/URL write-back, so a run can be inspected read-only first.
		/// </summary>
		public bool EnableHydrusWriteback { get; set; } = false;

		/// <summary>Search engine selected in settings.</summary>
		public Enum.SearchEngine SearchEngine
		{
			get { return (Enum.SearchEngine)Options.Default.SearchEngine; }
		}

		/*
		============================================
		Public API
		============================================
		*/

		/// <summary>
		/// Run searches for every not-yet-searched result in the queue, pacing
		/// between requests like the desktop timer did. Stops early on cancellation
		/// or when <see cref="SearchStopped"/> fires.
		/// </summary>
		public async Task RunAsync(IList<Result> queue, CancellationToken cancellationToken = default)
		{
			if (queue == null) {
				return;
			}

			this.found = 0;
			this.notFound = 0;
			this.stopped = false;

			for (int i = 0; i < queue.Count; i++) {
				if (this.stopped || cancellationToken.IsCancellationRequested) {
					break;
				}

				Result result = queue[i];

				if (result == null || result.Searched) {
					continue;
				}

				await this.SearchAsync(result, this.SearchEngine);

				// Pace the next request unless this was the last one
				if (i < queue.Count - 1 && !this.stopped && !cancellationToken.IsCancellationRequested) {
					await this.DelayBeforeNextSearch(cancellationToken);
				}
			}

			this.SetStatus("Finished.");
		}

		/// <summary>
		/// Search a single result. Public so the web UI can re-run one image on
		/// demand (the old "search selected result with engine" action).
		/// </summary>
		public async Task SearchAsync(Result result, Enum.SearchEngine searchEngine)
		{
			await this.SearchOne(result, searchEngine, false);
		}

		/// <summary>
		/// Search a single result with exactly one engine and no fallback retry to
		/// the other engine (used by the "re-search this image with IQDB/SauceNAO"
		/// buttons). Passing isRetry:true short-circuits the retry branch.
		/// </summary>
		public async Task SearchOnceAsync(Result result, Enum.SearchEngine searchEngine)
		{
			await this.SearchOne(result, searchEngine, true);
		}

		/// <summary>
		/// Switch a result to a different candidate match (the user picking another
		/// entry from the match list). Mirrors the desktop combobox handler: set the
		/// match, clear warnings, re-parse the booru page for tags, then re-port the
		/// match/Hatate tags. Runs off the caller's thread since booru parsing does
		/// network I/O.
		/// </summary>
		public Task SelectMatchAsync(Result result, Match match)
		{
			return Task.Run(() => this.SelectMatch(result, match));
		}

		private void SelectMatch(Result result, Match match)
		{
			if (result == null || match == null || match == result.Match) {
				return;
			}

			result.Match = match;
			result.ClearWarnings();

			if (Options.Default.ParseTags) {
				this.ParseBooruPage(result);
			}

			this.PortTagsOfMatchToResult(result);
		}

		/// <summary>Reload the ignored-tags list from disk.</summary>
		public void LoadIgnoredTags()
		{
			string txtPath = this.IgnoredsTxtPath;

			this.ignoreds = File.Exists(txtPath)
				? new List<string>(File.ReadAllLines(txtPath))
				: new List<string>();
		}

		/// <summary>Reload the whitelist (allowed) tags from disk.</summary>
		public void LoadAllowedTags()
		{
			string txtPath = this.AllowedsTxtPath;

			this.alloweds = File.Exists(txtPath)
				? new List<string>(File.ReadAllLines(txtPath))
				: new List<string>();
		}

		/*
		============================================
		Search loop
		============================================
		*/

		private async Task SearchOne(Result result, Enum.SearchEngine searchEngine, bool isRetry)
		{
			if (result == null) {
				return;
			}

			// Some file formats aren't supported by some search engines
			if (!this.ImageFormatIsSupported(result.Local, searchEngine)) {
				string message = "Image of type " + result.Local.Format + " not supported by " + searchEngine.ToString() + ", skipping.";
				this.SetStatus(message);

				result.AddWarning(message);
				result.Searched = true;
				this.LogSearch(result, searchEngine, "Skipped", "format " + result.Local.Format + " not supported", false);
				this.RaiseResultUpdated(result);

				return;
			}

			// Hydrus already handed us a thumbnail; just point the upload at it.
			if (!this.PrepareThumbnail(result)) {
				result.AddWarning("Unable to read the thumbnail for this file.");
				result.Searched = true;
				this.LogSearch(result, searchEngine, "Skipped", "thumbnail could not be read", true);
				this.RaiseResultUpdated(result);

				return;
			}

			// Fresh attempt: clear any prior rate-limit notation and captured engine error.
			result.RateLimited = false;
			this.lastEngineError = null;

			// Search the image
			switch (searchEngine) {
				case Enum.SearchEngine.IQDB:
					this.SetStatus("Searching file with IQDB...");
					await this.SearchWithIqdb(result);
				break;
				case Enum.SearchEngine.SauceNAO:
					this.SetStatus("Searching file with SauceNAO...");
					await this.SearchWithSauceNao(result);
				break;
			}

			if (this.stopped) {
				// Hard stop (e.g. SauceNAO daily limit). Leave the result un-searched so
				// it's retried later; the engine already flagged it RateLimited if relevant.
				this.LogSearch(result, searchEngine, "Rate limited", this.lastEngineError ?? "search run stopped (e.g. SauceNAO daily limit)", true);
				this.RaiseResultUpdated(result);

				return;
			}

			// The engine was rate-limited (or hit a transient HTTP error) rather than
			// genuinely finding nothing. Notate it, don't count it as not-found, and
			// leave it un-searched so it can be retried later — no fallback retry either.
			if (result.RateLimited) {
				this.SetStatus("Rate limited by " + searchEngine + " - will retry later.");
				result.AddWarning(searchEngine + " rate limit reached - not searched, try again later.");
				this.LogSearch(result, searchEngine, "Rate limited", this.lastEngineError ?? "throttled (HTTP 429 / 503 / 509)", true);
				this.RaiseResultUpdated(result);
				this.RaiseProgress(0);

				return;
			}

			if (result.Found) {
				this.SetStatus("File found.");
				this.found++;
				this.LogSearch(result, searchEngine, "Found", this.FoundDetail(result), false);
			} else {
				// Distinguish a genuine "no match" from a failed request so a straight-up
				// error isn't hidden as "not found" (rate limits are handled above).
				if (this.lastEngineError != null) {
					this.LogSearch(result, searchEngine, "Error", this.lastEngineError, true);
				} else {
					int candidates = result.HasMatches ? result.Matches.Count : 0;
					this.LogSearch(result, searchEngine, "Not found",
						candidates > 0 ? candidates + " candidate(s), none met the criteria" : "no candidates returned", false);
				}

				if (!isRetry) {
					if (Options.Default.RetryMethod == (byte)RetryMethod.SameEngine) {
						// Retry once with the same search engine
						await this.SearchOne(result, searchEngine, true);

						return;
					} else if (Options.Default.RetryMethod == (byte)RetryMethod.OtherEngine) {
						// Retry once with the other search engine
						Enum.SearchEngine other = (searchEngine == Enum.SearchEngine.IQDB ? Enum.SearchEngine.SauceNAO : Enum.SearchEngine.IQDB);
						await this.SearchOne(result, other, true);

						return;
					}
				}

				this.SetStatus("File not found.");
				this.notFound++;
			}

			result.Searched = true;

			if (this.EnableHydrusWriteback) {
				await this.HandleAutoSendToHydrus(result, (Enum.HydrusAutoSendBehaviour)Options.Default.Hydrus_AutoSendBehaviour);
			}

			this.RaiseResultUpdated(result);
			this.RaiseProgress(0);
		}

		private async Task SearchWithIqdb(Result result)
		{
			FileStream fs;

			try {
				fs = new FileStream(result.ThumbPath, FileMode.Open);
			} catch (IOException) {
				return; // May happen if the file is in use
			}

			IqdbApi.Models.SearchResult iqdbResult = null;

			try {
				iqdbResult = await iqdbClient.SearchFile(fs);
			} catch (System.Net.Http.HttpRequestException ex) {
				// IQDB throttling / temporary outage surfaces as a non-success HTTP code.
				this.lastEngineError = "HTTP " + (ex.StatusCode.HasValue ? ((int)ex.StatusCode).ToString() : "?") + " - " + ex.Message;

				if (this.IsRateLimitStatus(ex.StatusCode)) {
					result.RateLimited = true;
				}
			} catch (Exception ex) {
				// FormatException may happen in case of an invalid HTML response where no
				// tags can be parsed. Some throttling also bubbles up as a generic
				// exception, so sniff the message for the tell-tale codes/phrases.
				string message = ex.Message ?? "";
				this.lastEngineError = ex.GetType().Name + ": " + message;

				if (message.Contains("429") || message.Contains("503") || message.Contains("509")
					|| message.IndexOf("too many", System.StringComparison.OrdinalIgnoreCase) >= 0) {
					result.RateLimited = true;
				}
			} finally {
				fs.Dispose();
			}

			result.UsedSearchEngine = Enum.SearchEngine.IQDB;

			// Result(s) found
			if (iqdbResult != null) {
				if (iqdbResult.YourImage != null) {
					result.UploadedImageUrl = "https://iqdb.org" + iqdbResult.YourImage.PreviewUrl;
				}

				if (iqdbResult.Matches != null) {
					this.lastSearchedInSeconds = (int)iqdbResult.SearchedInSeconds;

					result.UseIqdbApiMatches(iqdbResult.Matches);

					// Check for matching results
					this.CheckMatches(result);
				}
			}

			this.PortTagsOfMatchToResult(result);

			fs.Close();
			fs.Dispose();
		}

		private async Task SearchWithSauceNao(Result result)
		{
			SauceNao sauceNao = new SauceNao();

			try {
				await sauceNao.SearchFile(result.ThumbPath);
			} catch (Exception ex) {
				// FormatException may happen in case of an invalid HTML response where no tags can be parsed
				this.lastEngineError = ex.GetType().Name + ": " + (ex.Message ?? "");
			}

			if (sauceNao.DailyLimitExceeded) {
				// Hard daily cap: notate this file and stop the whole run (no point
				// hammering a spent daily allowance).
				result.RateLimited = true;
				this.lastEngineError = "SauceNAO daily search limit exceeded";
				this.StopSearches("SauceNAO daily search limit exceeded.");

				return;
			}

			if (sauceNao.RateLimited) {
				// Short-term throttle or a transient non-JSON response: flag this file
				// for retry but keep going. Surface the engine's own detail in the log.
				result.RateLimited = true;

				if (this.lastEngineError == null && sauceNao.LastError != null) {
					this.lastEngineError = sauceNao.LastError;
				}

				return;
			}

			this.lastSearchedInSeconds = 1;

			result.Matches = sauceNao.Matches;
			result.UploadedImageUrl = sauceNao.UploadedImageUrl;
			result.UsedSearchEngine = Enum.SearchEngine.SauceNAO;

			this.CheckMatches(result);
			this.PortTagsOfMatchToResult(result);
		}

		private Match GetMatchWithBestSourceOrdering(Result result, Match currentMatch)
		{
			byte bestOrdering = 0;
			byte similarityThreshold = Options.Default.SimilarityThreshold;
			float lowestAcceptableSimilarity = currentMatch.Similarity - similarityThreshold;

			foreach (Match match in result.Matches) {
				// Similarity too low, we won't select this match even if its source is higher in the ordering
				if (match.Similarity < lowestAcceptableSimilarity) {
					continue;
				}

				Source source = App.sources.GetByEnumValue(match.Source);

				if (source == null) {
					continue;
				}

				// Source is disabled
				if (!source.Enabled) {
					continue;
				}

				if (bestOrdering == 0 || source.Ordering < bestOrdering) {
					currentMatch = match;
					bestOrdering = source.Ordering;
				}
			}

			return currentMatch;
		}

		/// <summary>
		/// Check the various matches to find the best one.
		/// </summary>
		private void CheckMatches(Result result)
		{
			foreach (Match match in result.Matches) {
				// Check minimum similarity
				if (match.Similarity < Options.Default.Similarity) {
					continue;
				}

				// Check minimum number of tags (only for IQDB)
				if (result.UsedSearchEngine == Enum.SearchEngine.IQDB && Options.Default.TagsCount > 0 && (match.Tags == null || match.Tags.Count < Options.Default.TagsCount)) {
					continue;
				}

				// Check match type if enabled (only for IQDB)
				if (result.UsedSearchEngine == Enum.SearchEngine.IQDB && Options.Default.CheckMatchType && match.MatchType > Options.Default.MatchType) {
					continue;
				}

				// Check if source is enabled
				if (!App.sources.IsEnabled(match.Source)) {
					continue;
				}

				// Match found
				result.Match = this.GetMatchWithBestSourceOrdering(result, match);

				// Log the URL
				if (Options.Default.LogMatchedUrls) {
					this.LogUrl(result.Url);
				}

				// We want to retrieve tags from a booru
				if (Options.Default.ParseTags) {
					bool success = this.ParseBooruPage(result);

					// Unable to retrieve tags for this match, we'll try another one
					if (!success) {
						continue;
					}
				}

				// We have our match, no need to check the others
				return;
			}
		}

		/// <summary>
		/// Port tags from the result's selected match to the result's tags list.
		/// </summary>
		private void PortTagsOfMatchToResult(Result result)
		{
			this.AddSearchEngineTags(result);
			this.AddHatateTags(result);
		}

		/// <summary>
		/// Add tags from the currently selected Match to the Result.
		/// </summary>
		private void AddSearchEngineTags(Result result)
		{
			// Remove the previous search engine-added tags
			result.ClearTagsOfSource(Enum.TagSource.SearchEngine);

			if (result.Match == null) {
				return;
			}

			foreach (Tag tag in result.Match.Tags) {
				// Whitelist: when enabled, drop any search engine tag (e.g. IQDB match
				// tags) that isn't allowed. Dropped entirely, like the parsed booru tags.
				if (!this.IsTagAllowed(tag)) {
					continue;
				}

				result.AddTag(tag);
			}
		}

		private void AddHatateTags(Result result)
		{
			// Remove the previous Hatate-added tags
			result.ClearTagsOfSource(Enum.TagSource.Hatate);

			// Found on IQDB
			if (result.Found) {
				if (Options.Default.AddFoundTag) {
					result.AddTag(new Tag(Options.Default.FoundTag, true) { Source = Enum.TagSource.Hatate });
				}
			} else { // Not found on IQDB
				if (Options.Default.AddNotfoundTag) {
					result.AddTag(new Tag(Options.Default.NotfoundTag, true) { Source = Enum.TagSource.Hatate });
				}
			}

			// Add tagged tag if at least one booru tag exists
			if (!Options.Default.AddTaggedTag) {
				return;
			}

			foreach (Tag tag in result.Tags) {
				// Don't add the "hatate:tagged" tag if we only have user-added or hatate-added tags
				if (tag.Source == Enum.TagSource.User || tag.Source == Enum.TagSource.Hatate) {
					continue;
				}

				result.AddTag(new Tag(Options.Default.TaggedTag, true) { Source = Enum.TagSource.Hatate });

				return;
			}
		}

		/// <summary>
		/// Parse the matched booru page to retrieve tags and other information about the image.
		/// </summary>
		private bool ParseBooruPage(Result result)
		{
			Parser.IParser booru = null;

			switch (result.Source) {
				case Enum.Source.Danbooru: booru = new Parser.Danbooru(); break;
				case Enum.Source.Gelbooru: booru = new Parser.Gelbooru(); break;
				case Enum.Source.Konachan: booru = new Parser.Konachan(); break;
				case Enum.Source.Yandere: booru = new Parser.Yandere(); break;
				case Enum.Source.SankakuChannel: booru = new Parser.SankakuChannel(); break;
				case Enum.Source.Eshuushuu: booru = new Parser.Eshuushuu(); break;
				case Enum.Source.TheAnimeGallery: booru = new Parser.TheAnimeGallery(); break;
				case Enum.Source.Zerochan: booru = new Parser.Zerochan(); break;
				case Enum.Source.AnimePictures: booru = new Parser.AnimePictures(); break;
				case Enum.Source.Pixiv: booru = new Parser.Pixiv(); break;
				case Enum.Source.NicoNicoSeiga: booru = new Parser.NicoNicoSeiga(); break;
				case Enum.Source.DeviantArt: booru = new Parser.DeviantArt(); break;
				case Enum.Source.e621: booru = new Parser.e621(); break;
				default: return false;
			}

			// Add tags from the parsed booru page
			result.ClearTagsOfSource(Enum.TagSource.Booru);
			bool parsingSucceeded = false;

			if (result.Url != null) {
				parsingSucceeded = booru.FromUrl(result.Url);
				result.Unavailable = booru.Unavailable;
			}

			// Don't go further if we can't retrieve tags from the URL
			if (!parsingSucceeded) {
				return false;
			}

			// Add tags if enabled in the options
			if (App.sources.ShouldGetTags(result.Source)) {
				foreach (Tag tag in booru.Tags) {
					result.AddTag(tag);
				}
			}

			result.Full = booru.Full;
			result.Pages = booru.Pages;
			result.Remote = new Image();
			result.Remote.SizeInBytes = booru.Size;
			result.Remote.Width = booru.Width;
			result.Remote.Height = booru.Height;

			if (booru.Full != null) {
				result.Remote.FormatFromFileExtension = booru.Full.Substring(booru.Full.LastIndexOf('.') + 1);
			}

			switch (booru.Rating) {
				case null: break;
				case "Safe": result.Rating = IqdbApi.Enums.Rating.Safe; break;
				case "Questionable": result.Rating = IqdbApi.Enums.Rating.Questionable; break;
				case "Explicit": result.Rating = IqdbApi.Enums.Rating.Explicit; break;
			}

			// Check ignored tags and the whitelist
			for (int i = result.Tags.Count - 1; i >= 0; i--) {
				Tag tag = result.Tags[i];

				// Whitelist: when enabled, drop any tag that isn't allowed.
				// Dropped entirely (not added to Ignoreds) as boorus have millions
				// of unique tags which would flood the ignoreds list.
				if (!this.IsTagAllowed(tag)) {
					result.Tags.Remove(tag);

					continue;
				}

				bool isIgnored = this.IsTagInIgnoreds(tag);

				if (isIgnored && !result.Ignoreds.Contains(tag)) {
					result.Ignoreds.Add(tag);
					result.Tags.Remove(tag);
				}
			}

			// Add rating if not already in tags
			if (Options.Default.AddRating
			&& result.Rating != IqdbApi.Enums.Rating.Unrated
			&& !result.Tags.Exists(t => t.Namespace == "rating")
			) {
				result.AddTag(new Tag(result.Rating.ToString().ToLower(), "rating") { Source = Enum.TagSource.Booru });
			}

			return true;
		}

		/*
		============================================
		Hydrus write-back (NEVER imports a file)
		============================================
		*/

		/// <summary>
		/// Decide what (if anything) to send back to Hydrus for a finished result,
		/// following the configured auto-send behaviour. Unlike the desktop app,
		/// the "import the local file" branches are mapped to a tags+URL write-back
		/// against the existing Hydrus hash — we never import a file ourselves.
		/// Returns true if anything was sent.
		/// </summary>
		private async Task<bool> HandleAutoSendToHydrus(Result result, Enum.HydrusAutoSendBehaviour behaviour)
		{
			if (behaviour == Enum.HydrusAutoSendBehaviour.Never) {
				return false;
			}

			bool addTagsToExisting = false; // case 1: our copy is kept, tag it + associate URL
			bool sendUrlOnly = false;       // case 2: remote is better, let Hydrus re-download

			if (behaviour == Enum.HydrusAutoSendBehaviour.ImportLocal) {
				addTagsToExisting = true;
			} else if (behaviour == Enum.HydrusAutoSendBehaviour.ImportUrl) {
				sendUrlOnly = true;
			} else if (behaviour == Enum.HydrusAutoSendBehaviour.ImportUrlIfBetter) {
				sendUrlOnly = result.IsRemoteBetterThanLocal;
			} else if (behaviour == Enum.HydrusAutoSendBehaviour.ImportUrlOrLocal) {
				sendUrlOnly = result.IsRemoteBetterThanLocal;
				addTagsToExisting = !sendUrlOnly;
			}

			bool sentToHydrus = false;

			if (addTagsToExisting) {
				string hydrusPageKey = null;

				if (Options.Default.AddImagesToHydrusPage) {
					hydrusPageKey = await App.hydrusApi.GetPageNamed(Options.Default.HydrusPageName);

					if (App.hydrusApi.Unreachable) {
						hydrusPageKey = null;
					}
				}

				sentToHydrus |= await this.AddTagsAndAssociateUrl(result, hydrusPageKey);
			}

			if (sendUrlOnly) {
				sentToHydrus |= await this.SendUrlOnly(result, result.Url);
			}

			return sentToHydrus;
		}

		/// <summary>
		/// Explicit per-result send used by the review UI. Applies the same policy
		/// the auto-send would: if a match exists and the remote is better, send the
		/// URL only (case 2); otherwise add tags + associate the URL to the existing
		/// file (case 1). A not-found result (no match) falls into case 1 and simply
		/// sends its tags (e.g. "hatate:not found") to the existing file. Never
		/// imports. Returns true if anything was sent.
		/// </summary>
		public async Task<bool> SendToHydrusAsync(Result result)
		{
			if (result == null) {
				return false;
			}

			bool sent;

			if (result.HasMatch && result.IsRemoteBetterThanLocal) {
				sent = await this.SendUrlOnly(result, result.Url);

				// Case 2: a better remote version is being re-downloaded, so our ORIGINAL is
				// superseded. Stamp it "replaced" (distinct from "found") in the status tag
				// service — but only when the URL actually went (SendUrlOnly returns false if
				// the source page is unavailable), so we never mark an un-replaced original.
				if (sent && Options.Default.AddReplacedTag) {
					await this.StampReplacedTag(result);
				}
			} else {
				sent = await this.SendTagsAndAssociateUrlAsync(result);
			}

			// Once an image has been processed and its results sent, it's no longer
			// "processing" — drop that tag so it's classified as found / not found.
			if (sent) {
				await this.RemoveProcessingTag(result);
			}

			return sent;
		}

		/// <summary>
		/// Stamp the configured "replaced" marker (default hatate:replaced) on the existing
		/// file, in the status tag service, marking a Case 2 original whose better version was
		/// sent to Hydrus for re-download. Non-fatal (the URL send already succeeded).
		/// </summary>
		private async Task StampReplacedTag(Result result)
		{
			if (result == null || result.Local == null || String.IsNullOrEmpty(result.Local.Hash)) {
				return;
			}

			string tag = (Options.Default.ReplacedTag ?? "").Trim();

			if (tag.Length == 0) {
				tag = "hatate:replaced";
			}

			bool ok = await App.hydrusApi.AddStatusTagsForFile(result.Local.Hash, new string[] { tag });

			if (!ok) {
				result.AddWarning("Hydrus: URL sent, but failed to stamp the \"" + tag + "\" tag.");
			}
		}

		/// <summary>
		/// Remove the configured "processing" tag (e.g. hatate:processing) from the
		/// existing Hydrus file, if enabled. Applies to both Case 1 and Case 2: either
		/// way the local file has been handled and should leave the processing queue.
		/// A failure here is non-fatal (the send itself already succeeded).
		/// </summary>
		private async Task RemoveProcessingTag(Result result)
		{
			if (!Options.Default.RemoveProcessingTag) {
				return;
			}

			string tag = Options.Default.ProcessingTag;

			if (String.IsNullOrWhiteSpace(tag)) {
				return;
			}

			// No existing hash means nothing to remove from (and we never import).
			if (result.Local == null || String.IsNullOrEmpty(result.Local.Hash)) {
				return;
			}

			// Remove the marker from whichever local tag service actually holds it, not
			// just the write-back destination — otherwise the delete silently no-ops when
			// the two differ and the tag lingers.
			bool removed = await App.hydrusApi.RemoveTagFromLocalServices(result.Local.Hash, tag.Trim());

			if (!removed) {
				result.AddWarning("Hydrus: sent, but failed to remove the \"" + tag.Trim() + "\" tag.");
			}
		}

		/// <summary>Case 1 explicitly: add tags + associate URL to the existing file.</summary>
		public async Task<bool> SendTagsAndAssociateUrlAsync(Result result)
		{
			string hydrusPageKey = null;

			if (Options.Default.AddImagesToHydrusPage) {
				hydrusPageKey = await App.hydrusApi.GetPageNamed(Options.Default.HydrusPageName);

				if (App.hydrusApi.Unreachable) {
					hydrusPageKey = null;
				}
			}

			return await this.AddTagsAndAssociateUrl(result, hydrusPageKey);
		}

		/// <summary>Case 2 explicitly: send the matched URL only.</summary>
		public async Task<bool> SendUrlOnlyAsync(Result result)
		{
			return await this.SendUrlOnly(result, result != null ? result.Url : null);
		}

		/// <summary>
		/// Case 1: our existing Hydrus copy is as good or better. Add the tags and
		/// associate the source URL to the EXISTING file hash. This never imports a
		/// file — if there is no existing hash we refuse and warn.
		/// </summary>
		private async Task<bool> AddTagsAndAssociateUrl(Result result, string hydrusPageKey = null)
		{
			if (result == null) {
				return false;
			}

			// Hard guard on the user's invariant: we never import files ourselves.
			if (result.Local == null || String.IsNullOrEmpty(result.Local.Hash)) {
				result.AddWarning("Hydrus: no existing file hash, refusing to import (write-back skipped).");

				return false;
			}

			// Send tags to Hydrus. Content tags (booru / search-engine / user / rating) go
			// to the destination service; workflow status tags (hatate:found / not found /
			// tagged) go to the separate status service when one is configured, so the
			// bookkeeping markers don't mingle with the curated content tags. With no status
			// service configured, everything goes to the destination as before.
			if (result.HasTags) {
				string statusKey = (Options.Default.HydrusStatusTagServiceKey ?? "").Trim();
				string destKey = (Options.Default.HydrusTagServiceKey ?? "").Trim();
				bool splitStatus = statusKey.Length > 0 && statusKey != destKey;

				List<Tag> contentTags = result.NonHiddenTags
					.Where(t => !splitStatus || t.Source != Enum.TagSource.Hatate)
					.ToList();

				if (contentTags.Count > 0) {
					bool success = await App.hydrusApi.SendTagsForFile(result, contentTags);

					if (!success) {
						result.AddWarning("Hydrus: failed to send tags");

						return false;
					}
				}

				if (splitStatus) {
					List<string> statusTags = result.NonHiddenTags
						.Where(t => t.Source == Enum.TagSource.Hatate)
						.Select(t => t.Namespaced)
						.ToList();

					if (statusTags.Count > 0 && !await App.hydrusApi.AddStatusTagsForFile(result.Local.Hash, statusTags)) {
						result.AddWarning("Hydrus: content tags sent, but failed to send status tags to the status service");

						return false;
					}
				}
			}

			// Link matched URL to the existing file
			if (Options.Default.AssociateUrl && result.Url != null) {
				bool success = await App.hydrusApi.AssociateUrl(result.Local.Hash, result.Url);

				if (!success) {
					result.AddWarning("Hydrus: failed to associate URL");

					return false;
				}
			}

			// Display in a Hydrus page
			if (Options.Default.AddImagesToHydrusPage && hydrusPageKey != null) {
				await App.hydrusApi.AddFileToPage(hydrusPageKey, result.Local.Hash);
			}

			// Persist the ignored tags
			if (result.Ignoreds.Count > 0) {
				this.WriteIgnoredsTags(result.Ignoreds);
			}

			return true;
		}

		/// <summary>
		/// Case 2: the remote version is better. Send the URL only so Hydrus
		/// re-downloads the file and imports tags through its own logic.
		/// </summary>
		private async Task<bool> SendUrlOnly(Result result, string url)
		{
			if (result == null || String.IsNullOrEmpty(url)) {
				return false;
			}

			// Image is deleted on the source page; Hydrus' downloader would ignore it
			if (result.Unavailable) {
				result.AddWarning("Hydrus: URL not sent - image no longer available on the source page.");

				return false;
			}

			return await App.hydrusApi.SendUrl(result, url);
		}

		/*
		============================================
		Tag filtering
		============================================
		*/

		private bool IsTagInIgnoreds(Tag tag)
		{
			if (!this.HasIgnoredTags) {
				return false;
			}

			return this.ignoreds.Contains(tag.Namespaced);
		}

		/// <summary>
		/// Check if a tag is allowed by the whitelist. When the whitelist is
		/// disabled every tag is allowed. When enabled, a tag is kept only if it
		/// matches an allowed entry: "namespace:*" (any tag in that namespace),
		/// "namespace:value" (exact), or bare "value". An enabled-but-empty
		/// whitelist allows nothing.
		/// </summary>
		private bool IsTagAllowed(Tag tag)
		{
			if (!Options.Default.UseWhitelist) {
				return true;
			}

			if (!this.HasAllowedTags) {
				return false;
			}

			foreach (string entry in this.alloweds) {
				if (String.IsNullOrWhiteSpace(entry)) {
					continue;
				}

				string trimmed = entry.Trim();

				// Namespace wildcard, e.g. "creator:*"
				if (trimmed.EndsWith(":*")) {
					string nameSpace = trimmed.Substring(0, trimmed.Length - 2);

					if (tag.Namespace == nameSpace) {
						return true;
					}

					continue;
				}

				// Exact match on "namespace:value" or bare "value"
				if (trimmed == tag.Namespaced) {
					return true;
				}
			}

			return false;
		}

		private void WriteIgnoredsTags(List<Tag> ignoredTags)
		{
			using (StreamWriter file = new StreamWriter(this.IgnoredsTxtPath, true)) {
				foreach (Tag tag in ignoredTags) {
					if (this.ignoreds.Contains(tag.Namespaced)) {
						continue;
					}

					this.ignoreds.Add(tag.Namespaced);
					file.WriteLine(tag.Namespaced);
				}
			}
		}

		private void LogUrl(string url)
		{
			if (String.IsNullOrEmpty(url)) {
				return;
			}

			string filePath = Path.Combine(App.DataDirectory, TXT_MATCHED_URLS);

			Directory.CreateDirectory(App.DataDirectory);

			using (StreamWriter file = new StreamWriter(filePath, true)) {
				file.WriteLine(url);
			}
		}

		/*
		============================================
		Helpers
		============================================
		*/

		/// <summary>
		/// The web app only ever works on files queried from Hydrus, which already
		/// arrive as downloaded thumbnails. So there is no thumbnail to generate:
		/// we just upload the file Hydrus gave us. Returns false if it's missing.
		/// </summary>
		private bool PrepareThumbnail(Result result)
		{
			if (result == null) {
				return false;
			}

			// Hydrus-sourced result: the local image path IS the downloaded thumbnail
			if (result.HydrusFileId != null) {
				result.ThumbPath = result.LocalImageFilePath;

				return File.Exists(result.ThumbPath);
			}

			// Non-Hydrus input is not supported anymore; accept an existing thumb if any
			return !String.IsNullOrEmpty(result.ThumbPath) && File.Exists(result.ThumbPath);
		}

		/// <summary>
		/// Whether an HTTP status code indicates throttling / temporary unavailability
		/// (rather than a genuine "no match"): 429 Too Many Requests, 503 Service
		/// Unavailable, 509 Bandwidth Limit Exceeded.
		/// </summary>
		private bool IsRateLimitStatus(System.Net.HttpStatusCode? status)
		{
			if (status == null) {
				return false;
			}

			int code = (int)status.Value;

			return code == 429 || code == 503 || code == 509;
		}

		private bool ImageFormatIsSupported(Image image, Enum.SearchEngine searchEngine)
		{
			// webp not supported by IQDB
			if (searchEngine == Enum.SearchEngine.IQDB && image.Format == Enum.ImageFileFormat.WEBP) {
				return false;
			}

			// tiff not supported by SauceNAO
			if (searchEngine == Enum.SearchEngine.SauceNAO && image.Format == Enum.ImageFileFormat.TIFF) {
				return false;
			}

			return true;
		}

		private async Task DelayBeforeNextSearch(CancellationToken cancellationToken)
		{
			int delay = Options.Default.Delay;

			// If the delay is 60 seconds, this randomly changes it to between 30 and 90 seconds
			if (Options.Default.Randomize && delay > 0) {
				int half = delay / 2;

				delay += new Random().Next(half * -1, half);
			}

			if (delay <= 0) {
				return;
			}

			try {
				await Task.Delay(delay * 1000, cancellationToken);
			} catch (TaskCanceledException) {
				// Cancellation requested during the pacing delay
			}
		}

		private void StopSearches(string reason)
		{
			this.stopped = true;
			this.SetStatus(reason);

			if (this.SearchStopped != null) {
				this.SearchStopped(reason);
			}
		}

		private void SetStatus(string text)
		{
			if (this.StatusChanged != null) {
				this.StatusChanged(text);
			}
		}

		private void RaiseResultUpdated(Result result)
		{
			if (this.ResultUpdated != null) {
				this.ResultUpdated(result);
			}
		}

		private void RaiseProgress(int remaining)
		{
			if (this.ProgressChanged != null) {
				this.ProgressChanged(new SearchProgress(this.found, this.notFound, remaining, this.lastSearchedInSeconds));
			}
		}

		/// <summary>Emit one search-log entry (no-op when nothing is listening).</summary>
		private void LogSearch(Result result, Enum.SearchEngine engine, string outcome, string detail, bool isError)
		{
			if (this.Logged == null) {
				return;
			}

			string image = "?";

			if (result != null) {
				if (result.Local != null && !string.IsNullOrEmpty(result.Local.Hash)) {
					image = result.Local.Hash;
				} else if (!string.IsNullOrEmpty(result.HydrusFileId)) {
					image = "file " + result.HydrusFileId;
				}
			}

			this.Logged(new SearchLogEntry(image, engine.ToString(), outcome, detail ?? "", isError));
		}

		/// <summary>Human-readable "what the engine returned" for a found result.</summary>
		private string FoundDetail(Result result)
		{
			int candidates = result.HasMatches ? result.Matches.Count : 0;
			string detail = candidates + " candidate(s)";

			if (result.HasMatch) {
				detail += ", matched " + result.Match.Source + " @ " + result.Match.Similarity.ToString("0.#") + "%";
			}

			return detail;
		}

		/*
		============================================
		Accessors
		============================================
		*/

		private bool HasIgnoredTags
		{
			get { return this.ignoreds != null && this.ignoreds.Count > 0; }
		}

		private bool HasAllowedTags
		{
			get { return this.alloweds != null && this.alloweds.Count > 0; }
		}

		private string IgnoredsTxtPath
		{
			get { return Path.Combine(Properties.Settings.ConfigDirectory, TXT_IGNOREDS); }
		}

		private string AllowedsTxtPath
		{
			get { return Path.Combine(Properties.Settings.ConfigDirectory, TXT_ALLOWEDS); }
		}
	}

	/// <summary>
	/// Snapshot of the running counters, raised through <see cref="SearchService.ProgressChanged"/>.
	/// </summary>
	public struct SearchProgress
	{
		public SearchProgress(int found, int notFound, int remaining, int lastSearchedInSeconds)
		{
			this.Found = found;
			this.NotFound = notFound;
			this.Remaining = remaining;
			this.LastSearchedInSeconds = lastSearchedInSeconds;
		}

		public int Found { get; }
		public int NotFound { get; }
		public int Remaining { get; }
		public int LastSearchedInSeconds { get; }
	}

	/// <summary>
	/// One line in the search log: which engine ran on which image and what it returned.
	/// Raised through <see cref="SearchService.Logged"/> and collected by the web layer.
	/// </summary>
	public sealed class SearchLogEntry
	{
		public SearchLogEntry(string image, string engine, string outcome, string detail, bool isError)
		{
			this.TimeUtc = DateTime.UtcNow;
			this.Image = image;
			this.Engine = engine;
			this.Outcome = outcome;
			this.Detail = detail;
			this.IsError = isError;
		}

		public DateTime TimeUtc { get; }
		public string Image { get; }
		public string Engine { get; }
		public string Outcome { get; }
		public string Detail { get; }
		public bool IsError { get; }
	}
}
