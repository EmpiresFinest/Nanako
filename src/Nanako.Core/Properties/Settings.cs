using System;
using System.IO;
using Newtonsoft.Json;

namespace Nanako.Properties
{
	/// <summary>
	/// Hand-written replacement for the original WPF app's generated
	/// <c>Settings.Designer.cs</c> (an <c>ApplicationSettingsBase</c> using
	/// user-scoped app.config). Preserves the exact property names, types and
	/// defaults so the ported domain code can keep using
	/// <c>Settings.Default.X</c> / <c>Settings.Default.Save()</c> unchanged, but
	/// persists to a single JSON file under the config directory instead.
	///
	/// The config directory defaults to the <c>NANAKO_CONFIG_DIR</c> environment
	/// variable (e.g. <c>/config</c> in the container) or a "config" folder next
	/// to the app. The host should set <see cref="ConfigDirectory"/> at startup
	/// before anything first touches <see cref="Default"/>.
	/// </summary>
	public sealed class Settings
	{
		private static Settings defaultInstance;
		private static readonly object loadLock = new object();

		[JsonIgnore]
		public static string ConfigDirectory { get; set; } =
			Environment.GetEnvironmentVariable("NANAKO_CONFIG_DIR")
			?? Path.Combine(AppContext.BaseDirectory, "config");

		[JsonIgnore]
		public static string FilePath
		{
			get { return Path.Combine(ConfigDirectory, "settings.json"); }
		}

		public static Settings Default
		{
			get
			{
				if (defaultInstance == null) {
					lock (loadLock) {
						if (defaultInstance == null) {
							defaultInstance = Load();
						}
					}
				}

				return defaultInstance;
			}
		}

		/// <summary>
		/// Persist the current settings to <see cref="FilePath"/> as JSON.
		/// </summary>
		public void Save()
		{
			Directory.CreateDirectory(ConfigDirectory);
			string json = JsonConvert.SerializeObject(this, Formatting.Indented);
			File.WriteAllText(FilePath, json);
		}

		private static Settings Load()
		{
			try {
				if (File.Exists(FilePath)) {
					string json = File.ReadAllText(FilePath);
					Settings loaded = JsonConvert.DeserializeObject<Settings>(json);

					if (loaded != null) {
						return loaded;
					}
				}
			} catch {
				// Corrupt or unreadable settings file: fall back to defaults.
			}

			return new Settings();
		}

		/*
		============================================
		Settings (names/types/defaults mirror the original Settings.Designer.cs)
		============================================
		*/

		#region Search / matching

		public byte Similarity { get; set; } = 80;
		public int TagsCount { get; set; } = 0;
		public IqdbApi.Enums.MatchType MatchType { get; set; } = IqdbApi.Enums.MatchType.Additional;
		public bool CheckMatchType { get; set; } = true;
		public int Delay { get; set; } = 60;
		public bool Randomize { get; set; } = false;
		public byte SearchEngine { get; set; } = 0;
		public byte SimilarityThreshold { get; set; } = 15;
		public byte RetryMethod { get; set; } = 0;
		public bool ParseTags { get; set; } = true;
		public bool ResizeImage { get; set; } = true;
		public int ThumbWidth { get; set; } = 300;
		public string SauceNaoApiKey { get; set; } = "";

		#endregion

		#region Source orderings (sign encodes enabled/disabled, magnitude the ordering)

		public sbyte Source_Danbooru { get; set; } = 1;
		public sbyte Source_Konachan { get; set; } = 3;
		public sbyte Source_Yandere { get; set; } = 4;
		public sbyte Source_Gelbooru { get; set; } = 2;
		public sbyte Source_SankakuChannel { get; set; } = 10;
		public sbyte Source_Eshuushuu { get; set; } = 6;
		public sbyte Source_TheAnimeGallery { get; set; } = 9;
		public sbyte Source_Zerochan { get; set; } = 5;
		public sbyte Source_AnimePictures { get; set; } = 8;
		public sbyte Source_Pixiv { get; set; } = 7;
		public sbyte Source_Twitter { get; set; } = -14;
		public sbyte Source_Other { get; set; } = -17;
		public sbyte Source_Seiga { get; set; } = 11;
		public sbyte Source_DeviantArt { get; set; } = 12;
		public sbyte Source_ArtStation { get; set; } = -15;
		public sbyte Source_Pawoo { get; set; } = -13;
		public sbyte Source_MangaDex { get; set; } = -16;
		public string Sources { get; set; } = "";

		#endregion

		#region Tagging behaviour

		public bool AddRating { get; set; } = true;
		public bool AutoSend { get; set; } = false;
		public bool AskTags { get; set; } = false;
		public bool AddTaggedTag { get; set; } = false;
		public bool AddNotfoundTag { get; set; } = false;
		public string TaggedTag { get; set; } = "nanako:tagged";
		public string NotfoundTag { get; set; } = "nanako:not found";
		public bool AddFoundTag { get; set; } = false;
		public string FoundTag { get; set; } = "nanako:found";
		// Stamped on the ORIGINAL file when a better remote version is sent to Hydrus for
		// re-download (Case 2). Distinct from FoundTag so replaced originals can be reviewed
		// separately. Written to the status tag service on a successful Case 2 send.
		public bool AddReplacedTag { get; set; } = true;
		public string ReplacedTag { get; set; } = "nanako:replaced";
		public bool RemoveProcessingTag { get; set; } = true;
		public string ProcessingTag { get; set; } = "nanako:processing";
		public bool UseWhitelist { get; set; } = false;
		public bool LogMatchedUrls { get; set; } = false;
		public byte SearchedParenthesisValue { get; set; } = 1;
		public string TagNamespaces { get; set; } = "";
		public string ZerochanTagNamespaces { get; set; } = "";

		public bool TagSource_User { get; set; } = true;
		public bool TagSource_Booru { get; set; } = true;
		public bool TagSource_SearchEngine { get; set; } = false;
		public bool TagSource_Nanako { get; set; } = true;

		#endregion

		#region Hydrus

		public string HydrusApiPort { get; set; } = "";
		public string HydrusApiAccessKey { get; set; } = "";
		public string HydrusApiHost { get; set; } = "http://127.0.0.1:45869";
		public string HydrusTagService { get; set; } = "";
		public string HydrusTagServiceKey { get; set; } = "";

		// Where the inbox monitor writes its status/marker tags (nanako:found /
		// nanako:not found / nanako:processing) — e.g. a "downloaded" tag service kept
		// apart from your curated destination tags. Empty = fall back to the main
		// destination service (HydrusTagServiceKey).
		public string HydrusStatusTagServiceKey { get; set; } = "";
		public bool DeleteImported { get; set; } = false;
		public bool AssociateUrl { get; set; } = false;
		public bool RemoveResultAfter { get; set; } = true;
		public bool AddImagesToHydrusPage { get; set; } = false;
		public string HydrusPageName { get; set; } = "files";
		public bool FocusHydrusPage { get; set; } = true;
		public byte Hydrus_AutoSendBehaviour { get; set; } = 0;

		// Case 2: after Hydrus re-imports the better remote version, flag the original
		// and the new copy as a POTENTIAL duplicate pair so they show up in Hydrus's
		// duplicate filter for the user to resolve. Never deletes anything itself.
		public bool SetOriginalAsDuplicate { get; set; } = true;

		public bool HydrusQuery_InboxOnly { get; set; } = false;
		public bool HydrusQuery_ArchiveOnly { get; set; } = false;
		public bool HydrusQuery_WarnBeforeImport { get; set; } = true;
		public uint HydrusQuery_Limit { get; set; } = 0;
		public string HydrusQuery_Tags { get; set; } = "";
		public string HydrusQuery_TagServiceKey { get; set; } = "";
		public string HydrusQuery_FileServiceKey { get; set; } = "";

		#endregion

		#region Inbox monitor

		// Master switch for the background inbox monitor. When enabled it periodically
		// picks up inbox files with no tags and no URLs, tags them "processing", searches
		// them, and sends results (found/not-found + Case 1/2) to Hydrus automatically.
		public bool MonitorEnabled { get; set; } = false;

		// When true the monitor detects + searches candidates but writes NOTHING to Hydrus
		// (logs what it would do). A safety default so the first enable can be observed.
		public bool MonitorDryRun { get; set; } = true;

		// How often (minutes) the monitor runs a pass.
		public int MonitorIntervalMinutes { get; set; } = 15;

		// Maximum candidate files processed per pass (paces load / API usage).
		public int MonitorBatchSize { get; set; } = 25;

		// When true the monitor ONLY stamps candidate files with the processing tag —
		// it does not search SauceNAO/IQDB or send any results. Useful to queue up the
		// inbox for a later (manual or full) pass without touching the search engines.
		public bool MonitorTagOnly { get; set; } = false;

		#endregion

		#region Local AI tagging

		// Master switch for the local AI tagger feature (manual + automation).
		public bool AiTaggerEnabled { get; set; } = false;

		// Folder name (under NANAKO_MODELS_DIR) of the currently selected model.
		public string AiTaggerModel { get; set; } = "";

		// Confidence threshold (0..1). Tags predicted above this are kept.
		public double AiTaggerThreshold { get; set; } = 0.35;

		// When true, run the AI tagger automatically on a genuine "not found" result
		// (never on rate-limited — a curated booru result may still exist). Manual
		// tagging works regardless of this flag.
		public bool AiTaggerAutoOnNotFound { get; set; } = false;

		// Hydrus tag service key that AI-predicted tags are written to (e.g. the
		// user's existing "ai_tags" service), kept separate from the main tag service.
		public string AiTagServiceKey { get; set; } = "";

		// When true, also add a marker tag (below) to any file the AI tagger tags,
		// so AI-tagged files are easy to find.
		public bool AiAddMarkerTag { get; set; } = false;
		public string AiMarkerTag { get; set; } = "ai_tagged";

		// When true, a file that the AI tagger successfully tags has the NotfoundTag
		// removed from it (from every local service holding it): the lookup failed,
		// but the file is identified now, so the not-found marker is stale. Mirrors
		// RemoveProcessingTag for the queue marker. Only applies when at least one
		// real tag was written — a marker-only write leaves the tag in place.
		public bool AiRemoveNotfoundTag { get; set; } = false;

		// Independent whitelist/ignoreds for AI tags (separate files + toggle from the
		// main lookup flow). Same entry syntax: "namespace:*", "namespace:value", or
		// bare "value". Files live in the config dir as ai_alloweds.txt / ai_ignoreds.txt.
		public bool AiTaggerUseWhitelist { get; set; } = true;

		#endregion

		#region Vision LLM (standalone AI Vision tab)

		// Base URL of an OpenAI-compatible API (LM Studio, Ollama, llama.cpp server...).
		// e.g. "http://192.168.1.50:1234/v1" for LM Studio on another LAN machine.
		// Deliberately empty by default: in the container "localhost" would be wrong.
		public string VisionEndpoint { get; set; } = "";

		// Optional bearer token. LM Studio ignores it; hosted endpoints need one.
		public string VisionApiKey { get; set; } = "";

		// Model identifier as reported by GET /v1/models (e.g. "qwen3-vl-8b").
		public string VisionModel { get; set; } = "";

		// Prompts. The user prompt asks the model to end with a "TAGS:" line, which the
		// Vision tab parses into suggested Hydrus tags. Both editable in the UI.
		public string VisionSystemPrompt { get; set; } = "You analyze images from the user's personal collection. Be concise, direct and accurate.";
		public string VisionPrompt { get; set; } = VisionDescribePromptDefault;

		// User-editable named prompt templates, swappable from the Vision tab. Seeded
		// with the two built-in presets; Replace stops Newtonsoft from appending the
		// seeds onto a list loaded from settings.json (duplicating them every run).
		[JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
		public System.Collections.Generic.List<VisionPromptTemplate> VisionPromptTemplates { get; set; } =
			new System.Collections.Generic.List<VisionPromptTemplate> {
				new VisionPromptTemplate { Name = "Describe + tags", Prompt = VisionDescribePromptDefault },
				new VisionPromptTemplate { Name = "Reaction classifier", Prompt = VisionReactionPromptDefault },
			};

		public sealed class VisionPromptTemplate
		{
			public string Name { get; set; } = "";
			public string Prompt { get; set; } = "";
		}

		// Generation parameters for /chat/completions. Note max_tokens is the TOTAL
		// budget: on reasoning models (Gemini, o-series...) hidden thinking tokens
		// come out of it too, so it needs generous headroom or the visible output
		// gets truncated (finish_reason "length").
		public int VisionMaxTokens { get; set; } = 2000;
		public double VisionTemperature { get; set; } = 0.2;

		// Reasoning cap for thinking models, sent as OpenRouter's "reasoning" field.
		// "" = don't send (model default), "none" = disable thinking, or an effort
		// level: "low" / "medium" / "high". Non-OpenRouter servers ignore the field.
		public string VisionReasoningEffort { get; set; } = "";

		// Largest edge (px) images are downscaled to before being base64'd into the
		// request. VLMs resize internally anyway; this keeps payloads small.
		public int VisionMaxImageEdge { get; set; } = 1024;

		// Hydrus tag service that "Send tags" writes to. Empty = fall back to the AI
		// tag service (AiTagServiceKey / a service named "ai_tags").
		public string VisionTagServiceKey { get; set; } = "";

		// Tag(s) removed from a file (from every local service holding them) after its
		// Vision tags are sent — e.g. a "reaction:unsorted" queue-trigger tag. Empty = off.
		public string VisionRemoveTagAfterSend { get; set; } = "";

		// When true, "Send tags" also stamps the marker tag below on every file it
		// tags — same idea as the AI tagger's AiAddMarkerTag/AiMarkerTag sentinel.
		public bool VisionAddMarkerTag { get; set; } = false;
		public string VisionMarkerTag { get; set; } = "ai_tagged";

		// Last file query used on the Vision tab (restored on revisit).
		public string VisionQueryTags { get; set; } = "";
		public int VisionQueryLimit { get; set; } = 20;
		public bool VisionQueryInbox { get; set; } = false;
		public bool VisionQueryArchive { get; set; } = false;

		// Search domain for the Vision file query. Empty = Hydrus defaults
		// ("all my files" / "all known tags").
		public string VisionFileServiceKey { get; set; } = "";
		public string VisionSearchTagServiceKey { get; set; } = "";

		// Built-in prompt presets offered by the Vision tab.
		[JsonIgnore]
		public static string VisionDescribePromptDefault
		{
			get
			{
				return "Describe this image concisely (2-3 sentences)."
					+ " Then, on the very last line, output exactly:\n"
					+ "TAGS: tag1, tag2, tag3\n"
					+ "with 3 to 8 short lowercase booru-style tags describing the image.";
			}
		}

		[JsonIgnore]
		public static string VisionReactionPromptDefault
		{
			get
			{
				return "This is a reaction image. Identify the emotion or intent it conveys"
					+ " (how someone would use it in a chat). Briefly explain in one sentence."
					+ " Then, on the very last line, output exactly:\n"
					+ "TAGS: reaction:emotion\n"
					+ "using 1 or 2 reaction: tags with simple lowercase emotions, e.g."
					+ " reaction:happy, reaction:smug, reaction:angry, reaction:crying,"
					+ " reaction:laughing, reaction:shocked, reaction:confused, reaction:disgusted,"
					+ " reaction:embarrassed, reaction:thinking, reaction:bored, reaction:thumbs up.";
			}
		}

		#endregion

		#region Browse (standalone image browser tab)

		// Last search state (restored on revisit).
		public string BrowseQuery { get; set; } = "";

		// Search run when Browse is opened with nothing recent on screen. Null = off; an
		// empty string is a real choice (everything).
		public string BrowseDefaultQuery { get; set; } = null;

		// Named searches, one tap away on the Browse page. Each keeps its own sort and
		// services so "Random favourites" and "Newest inbox" can live side by side.
		public System.Collections.Generic.List<SavedSearch> BrowseSavedSearches { get; set; } =
			new System.Collections.Generic.List<SavedSearch>();

		public sealed class SavedSearch
		{
			public string Name { get; set; } = "";
			public string Query { get; set; } = "";
			public int SortType { get; set; } = 2;
			public bool SortAsc { get; set; } = false;
			public string FileServiceKey { get; set; } = "";
			public string TagServiceKey { get; set; } = "";
		}

		public string BrowseFileServiceKey { get; set; } = "";
		public string BrowseTagServiceKey { get; set; } = "";
		public int BrowseSortType { get; set; } = 2;       // Hydrus enum: 2 = import time
		public bool BrowseSortAsc { get; set; } = false;   // newest first
		public int BrowseMaxResults { get; set; } = 2000;  // files loaded at a time
		public int BrowsePageSize { get; set; } = 100;     // cells added per scroll step
		public int BrowsePhoneColumns { get; set; } = 3;   // thumbnails per row on a phone
		public int BrowseThumbSize { get; set; } = 150;    // thumbnail width in px on a wide screen

		// Group results whose tags share a value in this namespace into a single
		// stack; within a stack files order by their numeric "page:" tag. Hydrus
		// paged content convention: every file of a comic carries the same
		// "title:..." tag plus its own "page:N", so the default groups by title.
		// Empty = no grouping.
		public string BrowseGroupNamespace { get; set; } = "title";

		// Tag service the Browse tab's "manage tags" dialog writes new tags to.
		public string BrowseTagEditServiceKey { get; set; } = "";

		// hyshare integration (https://github.com/floogulinc/hyshare): base URL of the
		// user's hyshare instance (e.g. "https://share.example.com"), the share-tag
		// prefix its galleries are built from, and the tag service those share tags
		// are written to (empty = the tag service hyshare reads, usually "my tags" —
		// must be picked on the page).
		public string BrowseHyshareBaseUrl { get; set; } = "";
		public string BrowseHysharePrefix { get; set; } = "hyshare:";
		public string BrowseHyshareTagServiceKey { get; set; } = "";

		#endregion

		#region Archive/delete filter (standalone swipe-to-triage tab)

		// Last filter query (restored on revisit). Same syntax as Browse; the default
		// triages the inbox, like Hydrus's own archive/delete filter.
		public string FilterQuery { get; set; } = "system:inbox";
		public string FilterFileServiceKey { get; set; } = "";
		public int FilterSortType { get; set; } = 2;       // Hydrus enum: 2 = import time
		public bool FilterSortAsc { get; set; } = false;   // newest first
		public int FilterMaxFiles { get; set; } = 500;

		// Decide a whole group (files sharing a BrowseGroupNamespace value, e.g. one
		// title: comic) with a single swipe instead of page by page.
		public bool FilterGroupStacks { get; set; } = true;

		// Still images larger than this edge (px) are shown as a downscaled JPEG, which
		// loads far faster on a phone. 0 = always send the original file.
		public int FilterPreviewMaxEdge { get; set; } = 2048;

		// Deletion reason recorded in Hydrus for files the filter sends to the trash.
		public string FilterDeleteReason { get; set; } = "Deleted in Nanako's archive/delete filter";

		// Tag service the filter's tag box writes to. Empty = the Browse tag editor's
		// service, then the main destination tag service.
		public string FilterTagServiceKey { get; set; } = "";

		// Like/dislike rating service the filter's favorite button sets. Empty = the one
		// whose name says "fav", else the first.
		public string FilterFavoriteServiceKey { get; set; } = "";

		// Remove the workflow status tags (ProcessingTag / NotfoundTag) from files the
		// filter archives - a triaged file has left the tagging queue.
		public bool FilterRemoveStatusTagsOnArchive { get; set; } = false;

		// "AI scan" in the filter: whether the AI whitelist applies (off = every tag the
		// model predicts above its threshold), and whether each card is scanned as it
		// comes up.
		public bool FilterAiApplyWhitelist { get; set; } = true;

		// Which Vision prompt template the filter's LLM scan sends (empty = whatever the
		// AI Vision tab's prompt box currently holds).
		public string FilterLlmTemplate { get; set; } = "";

		// Scan each card as it comes up: "" = off, "local" = the ONNX tagger, "llm" = the
		// AI Vision endpoint.
		public string FilterAutoScan { get; set; } = "";

		// One-press tags for the filter: each queues (or un-queues) its tag on the card
		// on screen, from a button in the tag panel or its key. Key holds the browser's
		// KeyboardEvent.key ("PageDown", "r", "F2"...); empty = button only. Replace, as
		// with the prompt templates, so the seed isn't appended to a saved list.
		[JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
		public System.Collections.Generic.List<FilterQuickTag> FilterQuickTags { get; set; } =
			new System.Collections.Generic.List<FilterQuickTag> {
				new FilterQuickTag { Tag = "reaction:unsorted", Key = "PageDown" },
			};

		public sealed class FilterQuickTag
		{
			public string Tag { get; set; } = "";
			public string Key { get; set; } = "";
		}

		#endregion

		#region Better-image rules

		public byte BetterImageRules_PreferedFileFormat { get; set; } = 1;
		public byte BetterImageRules_WidthComparisonOperator { get; set; } = 2;
		public byte BetterImageRules_HeightComparisonOperator { get; set; } = 2;
		public byte BetterImageRules_SizeComparisonOperator { get; set; } = 2;

		// Leniency for the file-size comparison: the remote file must differ from your copy
		// by more than this percentage to count as bigger/smaller. Within the margin the two
		// sizes are treated as equal, so a re-encode that's only marginally larger doesn't
		// trip "remote is better" (Case 2). 0 = exact comparison (any difference counts).
		public byte BetterImageRules_SizeTolerancePercent { get; set; } = 10;

		#endregion

		#region Misc / app

		public bool StartupReleaseCheck { get; set; } = true;

		#endregion
	}
}
