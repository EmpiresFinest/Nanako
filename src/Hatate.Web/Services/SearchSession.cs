using Hatate;
using Hatate.Enum;
using Hatate.Tagging;
using Newtonsoft.Json.Linq;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services;

/// <summary>
/// Single shared session that the Blazor UI observes. Wraps the UI-free
/// <see cref="SearchService"/> and owns the working set of <see cref="Result"/>
/// objects (queried from Hydrus). Components subscribe to <see cref="Changed"/>
/// and re-render via <c>InvokeAsync(StateHasChanged)</c>.
///
/// For this single-user homelab tool a process-wide singleton is the right model
/// (mirrors how the desktop app had one window of state). Write-back to Hydrus is
/// deliberately disabled here until the review UI + send actions are built.
/// </summary>
public sealed class SearchSession
{
    private readonly SearchService search = new();
    private readonly CaseTwoReconciler reconciler;
    private readonly AiTaggingService ai;
    private readonly SearchLog searchLog;
    private CancellationTokenSource? cts;

    public SearchSession(CaseTwoReconciler reconciler, AiTaggingService ai, SearchLog searchLog)
    {
        this.reconciler = reconciler;
        this.ai = ai;
        this.searchLog = searchLog;

        // Record every image search (engine + outcome) for the Logs page.
        this.search.Logged += entry => this.searchLog.Add(entry);
        // The reconciler is shared with the background monitor, so its state can change
        // from outside this session; re-render the dashboard when it does.
        this.reconciler.Changed += this.RaiseChanged;

        this.search.StatusChanged += message =>
        {
            this.Status = message;
            this.RaiseChanged();
        };
        this.search.ResultUpdated += _ => this.RaiseChanged();
        this.search.ProgressChanged += p =>
        {
            this.Found = p.Found;
            this.NotFound = p.NotFound;
            this.RaiseChanged();
        };
        this.search.SearchStopped += reason =>
        {
            this.Status = reason;
            this.IsSearching = false;
            this.RaiseChanged();
        };
    }

    /// <summary>Raised whenever observable state changes; UI re-renders on this.</summary>
    public event Action? Changed;

    public IReadOnlyList<Result> Results => this.results;
    private readonly List<Result> results = new();

    // Checked/highlighted images for bulk actions (distinct from Selected, the one
    // open in the detail pane). Bulk actions apply to these, or to all when empty.
    private readonly HashSet<Result> checkedResults = new();
    public bool IsChecked(Result r) => this.checkedResults.Contains(r);
    public int CheckedCount => this.checkedResults.Count;

    /// <summary>Results a bulk action applies to: the checked ones, or all when none are checked.</summary>
    private IEnumerable<Result> Scope() =>
        this.checkedResults.Count > 0 ? this.results.Where(this.checkedResults.Contains) : this.results;

    public string Status { get; private set; } = "Idle.";
    public bool IsSearching { get; private set; }
    public bool IsQuerying { get; private set; }
    public int Found { get; private set; }
    public int NotFound { get; private set; }

    /// <summary>Images the search engine rate-limited (searched inconclusively; retryable).</summary>
    public int RateLimitedCount => this.results.Count(r => r.RateLimited);

    // Progress of the current/last search run (the set of images being processed).
    private List<Result>? activeScope;

    /// <summary>Total images in the current search run.</summary>
    public int SearchTotal => this.activeScope?.Count ?? 0;

    /// <summary>How many images in the current run have finished (searched or rate-limited).</summary>
    public int SearchDone => this.activeScope?.Count(r => r.Searched || r.RateLimited) ?? 0;

    /// <summary>Percent complete for the current run (0-100).</summary>
    public int SearchPercent => this.SearchTotal == 0 ? 0 : (int)(100.0 * this.SearchDone / this.SearchTotal);

    /// <summary>The result currently open in the review detail pane.</summary>
    public Result? Selected { get; private set; }
    public int SelectedIndex => this.Selected is null ? -1 : this.results.IndexOf(this.Selected);

    /// <summary>True while a booru re-parse (match switch) is in flight.</summary>
    public bool IsReselecting { get; private set; }

    /// <summary>True while re-searching the selected image with a chosen engine.</summary>
    public bool IsSearchingSelected { get; private set; }

    /// <summary>Last known Hydrus reachability, refreshed by <see cref="CheckHydrusAsync"/>.</summary>
    public bool? HydrusReachable { get; private set; }
    public string HydrusHost => Options.Default.HydrusApiHost;

    // Hydrus file/tag services for scoping a query (e.g. search a tag only within
    // the "downloaded" tag service). Populated by LoadServicesAsync when the API
    // version supports service arguments (>= v19).
    public bool SupportsServiceArgs { get; private set; }
    public List<HydrusService> FileServices { get; } = new();
    public List<HydrusService> TagServices { get; } = new();
    public string? SelectedFileServiceKey { get; set; }
    public string? SelectedTagServiceKey { get; set; }

    /// <summary>Load the file/tag service lists so the query can be scoped to a specific service.</summary>
    public async Task LoadServicesAsync()
    {
        this.FileServices.Clear();
        this.TagServices.Clear();

        this.SupportsServiceArgs = await App.hydrusApi.DoesSearchFilesSupportsServiceArguments();

        if (!this.SupportsServiceArgs)
        {
            this.RaiseChanged();
            return;
        }

        JObject? services = await App.hydrusApi.GetServices();

        if (services == null)
        {
            this.RaiseChanged();
            return;
        }

        // Broadest domains first so the default selection is sensible.
        AddServices(services, this.FileServices, "all_local_media", "all_local_files", "local_files", "file_repositories", "all_known_files");
        AddServices(services, this.TagServices, "all_known_tags", "local_tags", "tag_repositories");

        this.SelectedFileServiceKey ??= PickDefault(this.FileServices, Options.Default.HydrusQuery_FileServiceKey);
        this.SelectedTagServiceKey ??= PickDefault(this.TagServices, Options.Default.HydrusQuery_TagServiceKey);

        this.RaiseChanged();
    }

    private static void AddServices(JObject services, List<HydrusService> into, params string[] categories)
    {
        foreach (string category in categories)
        {
            if (services[category] is not JArray arr)
            {
                continue;
            }

            foreach (JObject svc in arr.OfType<JObject>())
            {
                string? key = (string?)svc["service_key"];
                string? name = (string?)svc["name"];

                if (!string.IsNullOrEmpty(key))
                {
                    into.Add(new HydrusService(name ?? key!, key!));
                }
            }
        }
    }

    private static string? PickDefault(List<HydrusService> list, string saved)
    {
        if (list.Count == 0)
        {
            return null;
        }

        return !string.IsNullOrEmpty(saved) && list.Any(s => s.Key == saved) ? saved : list[0].Key;
    }

    /// <summary>Ping the Hydrus API (read-only) to confirm host + key are valid.</summary>
    public async Task<bool> CheckHydrusAsync()
    {
        App.hydrusApi.ResetUnreachableFlag();
        var services = await App.hydrusApi.GetServices();
        this.HydrusReachable = !App.hydrusApi.Unreachable && services != null;

        this.Status = this.HydrusReachable == true
            ? "Connected to Hydrus."
            : "Cannot reach Hydrus: " + App.hydrusApi.LastErrorMessage;

        this.RaiseChanged();
        return this.HydrusReachable == true;
    }

    /// <summary>
    /// Query Hydrus for files matching the given tags and load them (with
    /// thumbnails) into the session, ready to be searched. Read-only.
    /// </summary>
    public async Task QueryAsync(IEnumerable<string> tags, bool inboxOnly, bool archiveOnly, uint limit)
    {
        if (this.IsQuerying || this.IsSearching)
        {
            return;
        }

        this.IsQuerying = true;
        this.results.Clear();
        this.checkedResults.Clear();
        this.sent.Clear();
        this.aiPredictions.Clear();
        this.aiSent.Clear();
        this.Selected = null;
        this.Found = 0;
        this.NotFound = 0;
        this.Status = "Querying Hydrus...";
        this.RaiseChanged();

        try
        {
            App.hydrusApi.ResetUnreachableFlag();

            string[] tagArray = tags
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .ToArray();

            if (tagArray.Length == 0)
            {
                this.Status = "Enter at least one tag to query.";
                return;
            }

            JArray? fileIds = await App.hydrusApi.SearchFiles(
                tagArray, inboxOnly, archiveOnly, this.SelectedTagServiceKey, this.SelectedFileServiceKey);

            if (App.hydrusApi.Unreachable)
            {
                this.Status = "Query failed: " + App.hydrusApi.LastErrorMessage;
                return;
            }

            if (fileIds == null || fileIds.Count < 1)
            {
                this.Status = "No files matched the query.";
                return;
            }

            JArray ids = limit > 0 && limit < fileIds.Count
                ? new JArray(fileIds.Take((int)limit))
                : fileIds;

            this.Status = $"Loading metadata for {ids.Count} file(s)...";
            this.RaiseChanged();

            JArray? metas = await App.hydrusApi.GetFilesMetadata(ids);

            if (metas == null || App.hydrusApi.Unreachable)
            {
                this.Status = "Failed to load file metadata: " + App.hydrusApi.LastErrorMessage;
                return;
            }

            int loaded = 0;
            foreach (JToken token in metas)
            {
                var meta = new HydrusMetadata(token);

                // Load images, animated images (GIF/WebP) and videos. Videos can't be
                // reverse-searched or decoded, but Hydrus gives us a still thumbnail frame
                // that the local AI tagger can use.
                if (!meta.IsTaggable)
                {
                    continue;
                }

                string thumbPath = await App.hydrusApi.DownloadThumbnailAsync(meta, App.ThumbsDirPath);
                var result = new Result(thumbPath);
                result.SetHydrusMetadata(meta);
                this.results.Add(result);

                loaded++;
                this.Status = $"Loaded {loaded} image(s) from Hydrus...";
                this.RaiseChanged();
            }

            this.Status = $"Loaded {this.results.Count} image(s). Ready to search.";
        }
        finally
        {
            this.IsQuerying = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Run the search pipeline over the loaded results. Read-only (no write-back).</summary>
    public async Task StartSearchAsync()
    {
        if (this.IsSearching || this.results.Count == 0)
        {
            return;
        }

        this.IsSearching = true;
        this.search.EnableHydrusWriteback = false; // review UI + send actions come later
        this.activeScope = this.results.ToList();
        this.cts = new CancellationTokenSource();
        this.RaiseChanged();

        try
        {
            await this.search.RunAsync(this.results, this.cts.Token);
        }
        finally
        {
            this.IsSearching = false;
            this.RaiseChanged();
        }

        await this.MaybeAutoSendAfterSearchAsync(this.results);
    }

    public void StopSearch()
    {
        this.cts?.Cancel();
        this.Status = "Stopping...";
        this.RaiseChanged();
    }

    /// <summary>
    /// Empty the queue and all derived state (selection, checks, sent/progress
    /// tracking). Ignored while a search or send is in flight.
    /// </summary>
    public void ClearResults()
    {
        if (this.IsSearching || this.IsQuerying || this.IsSending)
        {
            return;
        }

        this.results.Clear();
        this.checkedResults.Clear();
        this.sent.Clear();
        this.aiPredictions.Clear();
        this.aiSent.Clear();
        this.activeScope = null;
        this.Selected = null;
        this.Found = 0;
        this.NotFound = 0;
        this.Status = "Cleared.";
        this.RaiseChanged();
    }

    /*
    ============================================
    Review (selection + tag editing)
    ============================================
    */

    /// <summary>Open a result in the review detail pane.</summary>
    public void Select(Result? result)
    {
        this.Selected = result;
        this.RaiseChanged();
    }

    public void SetChecked(Result result, bool isChecked)
    {
        if (isChecked)
        {
            this.checkedResults.Add(result);
        }
        else
        {
            this.checkedResults.Remove(result);
        }
        this.RaiseChanged();
    }

    public void CheckAll()
    {
        foreach (Result r in this.results)
        {
            this.checkedResults.Add(r);
        }
        this.RaiseChanged();
    }

    public void ClearChecked()
    {
        this.checkedResults.Clear();
        this.RaiseChanged();
    }

    /// <summary>Search only the checked images (or all if none checked) that haven't been searched.</summary>
    public async Task SearchScopeAsync()
    {
        if (this.IsSearching)
        {
            return;
        }

        var scope = this.Scope().ToList();
        if (scope.Count == 0)
        {
            return;
        }

        this.IsSearching = true;
        this.search.EnableHydrusWriteback = false;
        this.activeScope = scope;
        this.cts = new CancellationTokenSource();
        this.RaiseChanged();

        try
        {
            await this.search.RunAsync(scope, this.cts.Token);
        }
        finally
        {
            this.IsSearching = false;
            this.RaiseChanged();
        }

        await this.MaybeAutoSendAfterSearchAsync(scope);
    }

    /// <summary>
    /// Re-run only the images the engine rate-limited last time (they were left
    /// un-searched). Use after waiting out the limit.
    /// </summary>
    public async Task RetryRateLimitedAsync()
    {
        if (this.IsSearching)
        {
            return;
        }

        var scope = this.results.Where(r => r.RateLimited).ToList();

        if (scope.Count == 0)
        {
            this.Status = "No rate-limited images to retry.";
            this.RaiseChanged();
            return;
        }

        this.IsSearching = true;
        this.search.EnableHydrusWriteback = false;
        this.activeScope = scope;
        this.cts = new CancellationTokenSource();
        this.RaiseChanged();

        try
        {
            await this.search.RunAsync(scope, this.cts.Token);
        }
        finally
        {
            this.IsSearching = false;
            this.RaiseChanged();
        }

        await this.MaybeAutoSendAfterSearchAsync(scope);
    }

    /// <summary>Reload the whitelist + ignored-tags lists after they've been edited in Settings.</summary>
    public void ReloadFilterLists()
    {
        this.search.LoadAllowedTags();
        this.search.LoadIgnoredTags();
    }

    /// <summary>
    /// After a search finishes, if the user turned on "auto-send" AND we're in LIVE
    /// mode, send every sendable result that hasn't been sent yet. Uses the same safe
    /// send path as the manual buttons (Case 1 = tags + associate URL to the existing
    /// file; Case 2 = URL only), so it never imports a file locally.
    /// </summary>
    private async Task MaybeAutoSendAfterSearchAsync(IEnumerable<Result> scope)
    {
        if (!Options.Default.AutoSend || !this.LiveMode || this.IsSending)
        {
            return;
        }

        var targets = scope.Where(this.IsSendable).Where(r => !this.sent.Contains(r)).ToList();

        if (targets.Count == 0)
        {
            return;
        }

        this.IsSending = true;
        this.RaiseChanged();

        int ok = 0, fail = 0;

        try
        {
            App.hydrusApi.ResetUnreachableFlag();

            foreach (Result r in targets)
            {
                if (App.hydrusApi.Unreachable)
                {
                    break;
                }

                bool success = await this.search.SendToHydrusAsync(r);

                if (success)
                {
                    this.sent.Add(r);
                    this.RecordCaseTwoIfNeeded(r);
                    ok++;
                }
                else
                {
                    fail++;
                }

                this.Status = $"Auto-sending to Hydrus... {ok} sent, {fail} failed";
                this.RaiseChanged();
            }

            this.Status = $"Auto-send done. {ok} sent, {fail} failed" + (App.hydrusApi.Unreachable ? " (stopped — Hydrus unreachable)" : "") + ".";
        }
        finally
        {
            this.IsSending = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Re-search the selected image with one engine only (no retry fallback).</summary>
    public async Task SearchSelectedAsync(SearchEngine engine)
    {
        if (this.Selected is null || this.IsSearchingSelected || this.IsSearching)
        {
            return;
        }

        this.IsSearchingSelected = true;
        this.Status = $"Searching selected image with {engine}...";
        this.RaiseChanged();

        try
        {
            await this.search.SearchOnceAsync(this.Selected, engine);
            this.Status = this.Selected.Found ? "Match found." : "No match found.";
        }
        finally
        {
            this.IsSearchingSelected = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Switch the selected result to a different candidate match (re-parses the booru).</summary>
    public async Task SelectMatchAsync(Match match)
    {
        if (this.Selected is null || this.IsReselecting)
        {
            return;
        }

        this.IsReselecting = true;
        this.Status = "Fetching tags for the selected match...";
        this.RaiseChanged();

        try
        {
            await this.search.SelectMatchAsync(this.Selected, match);
            this.Status = "Match updated.";
        }
        finally
        {
            this.IsReselecting = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Remove a tag from the selected result (won't be sent to Hydrus).</summary>
    public void RemoveTag(Tag tag)
    {
        this.Selected?.Tags.Remove(tag);
        this.RaiseChanged();
    }

    /// <summary>Move a tag from the active list into the result's ignored list.</summary>
    public void IgnoreTag(Tag tag)
    {
        if (this.Selected is null)
        {
            return;
        }

        this.Selected.Tags.Remove(tag);
        if (!this.Selected.Ignoreds.Contains(tag))
        {
            this.Selected.Ignoreds.Add(tag);
        }
        this.RaiseChanged();
    }

    /// <summary>Add a user tag (e.g. "character:foo" or a bare tag) to the selected result.</summary>
    public void AddUserTag(string value)
    {
        if (this.Selected is null || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        this.Selected.AddTag(new Tag(value.Trim(), true) { Source = TagSource.User });
        this.RaiseChanged();
    }

    /// <summary>Add a user tag to the checked images (or all when none are checked).</summary>
    public void AddTagToScope(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string v = value.Trim();
        foreach (Result r in this.Scope())
        {
            r.AddTag(new Tag(v, true) { Source = TagSource.User });
        }
        this.RaiseChanged();
    }

    /// <summary>Remove a tag (matched by its namespaced form) from the checked images (or all).</summary>
    public void RemoveTagFromScope(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string v = value.Trim();
        foreach (Result r in this.Scope())
        {
            r.Tags.RemoveAll(t => t.Namespaced == v);
        }
        this.RaiseChanged();
    }

    /*
    ============================================
    Write-back to Hydrus (Phase 4)
    ============================================
    */

    /// <summary>
    /// Master safety switch. While false (the default) "send" actions only report
    /// what they WOULD do (dry-run); when true they actually write to Hydrus.
    /// </summary>
    public bool LiveMode { get; set; }

    /// <summary>True while a send is in flight.</summary>
    public bool IsSending { get; private set; }

    private readonly HashSet<Result> sent = new();
    public bool IsSent(Result r) => this.sent.Contains(r);

    /// <summary>True when removing the processing tag on send is enabled and configured.</summary>
    private static bool ProcessingTagRemovalActive =>
        Options.Default.RemoveProcessingTag && !string.IsNullOrWhiteSpace(Options.Default.ProcessingTag);

    /// <summary>Whether a result has anything worth sending to Hydrus.</summary>
    public bool IsSendable(Result r) =>
        r.Searched && !r.RateLimited && (r.HasMatch || r.HasTags || ProcessingTagRemovalActive);

    /// <summary>Human-readable description of what a send would do for a result.</summary>
    public string PlanFor(Result r)
    {
        if (!r.Searched)
        {
            return r.RateLimited ? "rate limited — retry later" : "not searched";
        }

        string suffix = ProcessingTagRemovalActive ? $" + remove {Options.Default.ProcessingTag}" : "";

        if (r.HasMatch && r.IsRemoteBetterThanLocal)
        {
            return r.Unavailable ? "skip — remote better but source unavailable" : "send URL only (Case 2)" + suffix;
        }
        if (r.HasMatch)
        {
            return "add tags + associate URL (Case 1)" + suffix;
        }
        if (r.HasTags)
        {
            return "add tags only (e.g. hatate:not found)" + suffix;
        }
        return ProcessingTagRemovalActive ? $"remove {Options.Default.ProcessingTag} only" : "nothing to send";
    }

    /// <summary>Send the currently-selected result (or dry-run report it).</summary>
    public async Task SendSelectedAsync()
    {
        if (this.Selected is not null)
        {
            await this.SendOneAsync(this.Selected);
        }
    }

    private async Task SendOneAsync(Result r)
    {
        if (r is null || this.IsSending)
        {
            return;
        }

        if (!this.IsSendable(r))
        {
            this.Status = "Nothing to send for this image.";
            this.RaiseChanged();
            return;
        }

        if (!this.LiveMode)
        {
            this.Status = $"DRY-RUN: would {this.PlanFor(r)} — enable LIVE to actually send.";
            this.RaiseChanged();
            return;
        }

        this.IsSending = true;
        this.Status = "Sending to Hydrus...";
        this.RaiseChanged();

        try
        {
            App.hydrusApi.ResetUnreachableFlag();
            bool ok = await this.search.SendToHydrusAsync(r);

            if (ok)
            {
                this.sent.Add(r);
                this.RecordCaseTwoIfNeeded(r);
                this.Status = "Sent to Hydrus.";
            }
            else
            {
                this.Status = App.hydrusApi.Unreachable
                    ? "Send failed: " + App.hydrusApi.LastErrorMessage
                    : "Send failed (see the image's warnings).";
            }
        }
        finally
        {
            this.IsSending = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Send every sendable result in scope (checked, or all when none checked).</summary>
    public async Task SendScopeAsync()
    {
        if (this.IsSending)
        {
            return;
        }

        var targets = this.Scope().Where(this.IsSendable).ToList();

        if (targets.Count == 0)
        {
            this.Status = "No searched images to send in the current scope.";
            this.RaiseChanged();
            return;
        }

        if (!this.LiveMode)
        {
            this.Status = $"DRY-RUN: would send {targets.Count} image(s) — enable LIVE to actually send.";
            this.RaiseChanged();
            return;
        }

        this.IsSending = true;
        this.RaiseChanged();

        int ok = 0, fail = 0;

        try
        {
            App.hydrusApi.ResetUnreachableFlag();

            foreach (Result r in targets)
            {
                if (App.hydrusApi.Unreachable)
                {
                    break;
                }

                bool success = await this.search.SendToHydrusAsync(r);

                if (success)
                {
                    this.sent.Add(r);
                    this.RecordCaseTwoIfNeeded(r);
                    ok++;
                }
                else
                {
                    fail++;
                }

                this.Status = $"Sending to Hydrus... {ok} sent, {fail} failed";
                this.RaiseChanged();
            }

            this.Status = $"Done. {ok} sent, {fail} failed" + (App.hydrusApi.Unreachable ? " (stopped — Hydrus unreachable)" : "") + ".";
        }
        finally
        {
            this.IsSending = false;
            this.RaiseChanged();
        }
    }

    /*
    ============================================
    Case 2 duplicate reconciliation (Tier B) — delegated to the shared CaseTwoReconciler
    so the manual dashboard flow and the background monitor share one job store.
    ============================================
    */

    public IReadOnlyList<CaseTwoJob> CaseTwoJobs => this.reconciler.Jobs;
    public int CaseTwoPendingCount => this.reconciler.PendingCount;
    public bool IsReconciling => this.reconciler.IsReconciling;

    /// <summary>Record a Case-2 send so it can be reconciled into Hydrus's dup filter later.</summary>
    private void RecordCaseTwoIfNeeded(Result r)
    {
        if (!Options.Default.SetOriginalAsDuplicate)
        {
            return;
        }

        // Only Case 2 (remote better -> URL sent -> new file imported) creates a duplicate.
        if (!(r.HasMatch && r.IsRemoteBetterThanLocal) || r.Unavailable)
        {
            return;
        }

        if (r.Local is null || string.IsNullOrEmpty(r.Local.Hash) || string.IsNullOrEmpty(r.Url))
        {
            return;
        }

        this.reconciler.Record(r.Local.Hash, r.Url!, $"{r.Local.Width}x{r.Local.Height} {r.Local.Format}");
    }

    /// <summary>Reconcile pending Case-2 jobs (writes on LIVE, reports on dry-run).</summary>
    public async Task ReconcileCaseTwoAsync()
    {
        this.Status = await this.reconciler.ReconcileAsync(this.LiveMode);
        this.RaiseChanged();
    }

    /// <summary>Drop reconcile jobs that are done (kept: still-pending ones).</summary>
    public void ClearResolvedCaseTwo() => this.reconciler.ClearResolved();

    /*
    ============================================
    Local AI tagging (Phase C) — predict from the image, review, send to ai_tags.
    Predictions are held session-side (per result); sending respects LiveMode.
    ============================================
    */

    private readonly Dictionary<Result, List<PredictedTag>> aiPredictions = new();
    private readonly HashSet<Result> aiSent = new();

    /// <summary>True while an AI prediction pass is running.</summary>
    public bool IsAiTagging { get; private set; }

    /// <summary>Installed AI models available to pick from.</summary>
    public IReadOnlyList<TagModel> AiModels => this.ai.Tagger.AvailableModels;

    /// <summary>Whether at least one AI model is installed.</summary>
    public bool AiAvailable => this.ai.Tagger.AvailableModels.Count > 0;

    /// <summary>The selected AI model folder (persisted). Setter re-renders the UI.</summary>
    public string? SelectedAiModel
    {
        get => this.ai.ResolveModel();
        set
        {
            Options.Default.AiTaggerModel = value ?? string.Empty;
            Options.Default.Save();
            this.RaiseChanged();
        }
    }

    /// <summary>Re-scan the models folder (after a model is added/removed on disk).</summary>
    public void RefreshAiModels()
    {
        this.ai.Tagger.RefreshModels();
        this.RaiseChanged();
    }

    /// <summary>The predicted (whitelist-filtered) AI tags for a result, or null if not predicted yet.</summary>
    public IReadOnlyList<PredictedTag>? AiTagsFor(Result r) =>
        this.aiPredictions.TryGetValue(r, out List<PredictedTag>? list) ? list : null;

    public bool HasAiTags(Result r) => this.aiPredictions.TryGetValue(r, out List<PredictedTag>? l) && l.Count > 0;
    public bool IsAiSent(Result r) => this.aiSent.Contains(r);

    /// <summary>Drop a predicted tag before it's sent.</summary>
    public void RemoveAiTag(Result r, PredictedTag tag)
    {
        if (this.aiPredictions.TryGetValue(r, out List<PredictedTag>? list))
        {
            list.Remove(tag);
            this.RaiseChanged();
        }
    }

    /// <summary>Predict AI tags for the selected image (read-only; fetches the full image).</summary>
    public async Task AiPredictSelectedAsync()
    {
        if (this.Selected is null || this.IsAiTagging)
        {
            return;
        }

        Result r = this.Selected;

        this.IsAiTagging = true;
        this.Status = "Predicting AI tags...";
        this.RaiseChanged();

        try
        {
            IReadOnlyList<PredictedTag> tags = await this.ai.PredictAsync(r);
            this.aiPredictions[r] = tags.ToList();
            this.aiSent.Remove(r);
            this.Status = tags.Count > 0
                ? $"AI predicted {tags.Count} tag(s)."
                : "AI predicted nothing (nothing passed the AI whitelist).";
        }
        finally
        {
            this.IsAiTagging = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Predict AI tags for every image in scope (checked, or all when none checked).</summary>
    public async Task AiPredictScopeAsync()
    {
        if (this.IsAiTagging)
        {
            return;
        }

        var scope = this.Scope().ToList();
        if (scope.Count == 0)
        {
            return;
        }

        this.IsAiTagging = true;
        this.RaiseChanged();

        int done = 0;

        try
        {
            foreach (Result r in scope)
            {
                IReadOnlyList<PredictedTag> tags = await this.ai.PredictAsync(r);
                this.aiPredictions[r] = tags.ToList();
                this.aiSent.Remove(r);
                done++;
                this.Status = $"Predicting AI tags... {done}/{scope.Count}";
                this.RaiseChanged();
            }

            this.Status = $"AI prediction done for {scope.Count} image(s).";
        }
        finally
        {
            this.IsAiTagging = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Send the selected image's predicted AI tags to the ai_tags service (dry-run reports).</summary>
    public async Task AiSendSelectedAsync()
    {
        if (this.Selected is not null)
        {
            await this.AiSendOneAsync(this.Selected);
        }
    }

    private async Task AiSendOneAsync(Result r)
    {
        if (r is null || this.IsSending || this.IsAiTagging)
        {
            return;
        }

        if (!this.HasAiTags(r))
        {
            this.Status = "No AI tags to send — predict first.";
            this.RaiseChanged();
            return;
        }

        List<PredictedTag> tags = this.aiPredictions[r];

        if (!this.LiveMode)
        {
            this.Status = $"DRY-RUN: would send {tags.Count} AI tag(s) to the ai_tags service — enable LIVE to send.";
            this.RaiseChanged();
            return;
        }

        this.IsSending = true;
        this.Status = "Sending AI tags to Hydrus...";
        this.RaiseChanged();

        try
        {
            App.hydrusApi.ResetUnreachableFlag();
            bool ok = await this.ai.SendAsync(r, tags);

            if (ok)
            {
                this.aiSent.Add(r);
                this.Status = $"Sent {tags.Count} AI tag(s) to the ai_tags service.";
            }
            else
            {
                this.Status = "AI send failed — check that an ai_tags service exists and Hydrus is reachable.";
            }
        }
        finally
        {
            this.IsSending = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Send predicted AI tags for every image in scope that has them.</summary>
    public async Task AiSendScopeAsync()
    {
        if (this.IsSending || this.IsAiTagging)
        {
            return;
        }

        var targets = this.Scope().Where(this.HasAiTags).ToList();

        if (targets.Count == 0)
        {
            this.Status = "No predicted AI tags in scope — predict first.";
            this.RaiseChanged();
            return;
        }

        if (!this.LiveMode)
        {
            this.Status = $"DRY-RUN: would send AI tags for {targets.Count} image(s) — enable LIVE to send.";
            this.RaiseChanged();
            return;
        }

        this.IsSending = true;
        this.RaiseChanged();

        int ok = 0, fail = 0;

        try
        {
            App.hydrusApi.ResetUnreachableFlag();

            foreach (Result r in targets)
            {
                if (App.hydrusApi.Unreachable)
                {
                    break;
                }

                bool success = await this.ai.SendAsync(r, this.aiPredictions[r]);

                if (success)
                {
                    this.aiSent.Add(r);
                    ok++;
                }
                else
                {
                    fail++;
                }

                this.Status = $"Sending AI tags... {ok} sent, {fail} failed";
                this.RaiseChanged();
            }

            this.Status = $"AI send done. {ok} sent, {fail} failed" + (App.hydrusApi.Unreachable ? " (stopped — Hydrus unreachable)" : "") + ".";
        }
        finally
        {
            this.IsSending = false;
            this.RaiseChanged();
        }
    }

    private void RaiseChanged() => this.Changed?.Invoke();
}

/// <summary>A Hydrus file or tag service (display name + service key).</summary>
public sealed record HydrusService(string Name, string Key);
