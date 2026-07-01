using Hatate;
using Hatate.Enum;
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
    private CancellationTokenSource? cts;

    public SearchSession()
    {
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

                if (!meta.IsImage)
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
    Case 2 duplicate reconciliation (Tier B)
    ============================================
    When the remote copy is better we send its URL and Hydrus re-downloads it as a NEW
    file — leaving the original behind. Rather than delete anything ourselves, we record
    the (original hash + URL) pair, and later ask Hydrus which file that exact URL
    imported. Once it's a different file, we flag the two as a POTENTIAL duplicate so
    they surface in Hydrus's built-in duplicate filter for the user to resolve.
    */

    private readonly List<CaseTwoJob> caseTwoJobs = new();
    public IReadOnlyList<CaseTwoJob> CaseTwoJobs => this.caseTwoJobs;
    public int CaseTwoPendingCount => this.caseTwoJobs.Count(j => j.State is CaseTwoState.Pending or CaseTwoState.DryRun);
    public bool IsReconciling { get; private set; }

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

        // Don't double-record the same original + URL.
        if (this.caseTwoJobs.Any(j => j.OriginalHash == r.Local.Hash && j.Url == r.Url))
        {
            return;
        }

        this.caseTwoJobs.Add(new CaseTwoJob
        {
            OriginalHash = r.Local.Hash,
            Url = r.Url!,
            Label = $"{r.Local.Width}x{r.Local.Height} {r.Local.Format}",
        });
    }

    /// <summary>
    /// For each recorded Case-2 send, ask Hydrus what its URL imported. When it's a
    /// different, imported file, flag the pair as a potential duplicate (LIVE only;
    /// dry-run just reports). Safe to run repeatedly — imports that haven't finished
    /// stay pending.
    /// </summary>
    public async Task ReconcileCaseTwoAsync()
    {
        if (this.IsReconciling)
        {
            return;
        }

        var pending = this.caseTwoJobs.Where(j => j.State is CaseTwoState.Pending or CaseTwoState.DryRun).ToList();

        if (pending.Count == 0)
        {
            this.Status = "No Case-2 duplicates to reconcile.";
            this.RaiseChanged();
            return;
        }

        this.IsReconciling = true;
        this.RaiseChanged();

        int flagged = 0, waiting = 0, failed = 0, same = 0;

        try
        {
            App.hydrusApi.ResetUnreachableFlag();

            foreach (CaseTwoJob job in pending)
            {
                if (App.hydrusApi.Unreachable)
                {
                    break;
                }

                List<HydrusUrlFile>? files = await App.hydrusApi.GetUrlFiles(job.Url);

                if (files is null)
                {
                    job.Note = "couldn't ask Hydrus about this URL.";
                    job.State = CaseTwoState.Failed;
                    failed++;
                    continue;
                }

                HydrusUrlFile? imported = files.FirstOrDefault(f => f.IsImported);

                if (imported is null)
                {
                    HydrusUrlFile? bad = files.FirstOrDefault(f => f.Status is 3 or 4 or 7);

                    if (bad is not null)
                    {
                        job.Note = $"Hydrus didn't import the re-download (status {bad.Status}); original left as-is.";
                        job.State = CaseTwoState.Failed;
                        failed++;
                    }
                    else
                    {
                        job.Note = "still waiting for Hydrus to finish importing…";
                        waiting++;
                    }
                    continue;
                }

                job.NewHash = imported.Hash;

                if (imported.Hash == job.OriginalHash)
                {
                    job.Note = "the URL resolved to the same file — nothing to duplicate.";
                    job.State = CaseTwoState.SameFile;
                    same++;
                    continue;
                }

                if (!this.LiveMode)
                {
                    job.Note = "DRY-RUN: would flag the original + new copy as a potential duplicate.";
                    job.State = CaseTwoState.DryRun;
                    continue;
                }

                bool ok = await App.hydrusApi.SetPotentialDuplicate(job.OriginalHash, imported.Hash);

                if (ok)
                {
                    job.Note = "flagged as a potential duplicate — resolve it in Hydrus's duplicate filter.";
                    job.State = CaseTwoState.Duplicated;
                    flagged++;
                }
                else
                {
                    job.Note = "failed to set the duplicate relationship in Hydrus.";
                    job.State = CaseTwoState.Failed;
                    failed++;
                }
            }

            this.Status = this.LiveMode
                ? $"Reconcile: {flagged} flagged as duplicates, {waiting} still importing, {same} unchanged, {failed} failed."
                : $"DRY-RUN reconcile: {this.caseTwoJobs.Count(j => j.State == CaseTwoState.DryRun)} ready to flag, {waiting} still importing — enable LIVE to apply.";
        }
        finally
        {
            this.IsReconciling = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Drop reconcile jobs that are done (kept: still-pending ones).</summary>
    public void ClearResolvedCaseTwo()
    {
        this.caseTwoJobs.RemoveAll(j => j.State is not (CaseTwoState.Pending or CaseTwoState.DryRun));
        this.RaiseChanged();
    }

    private void RaiseChanged() => this.Changed?.Invoke();
}

/// <summary>A Hydrus file or tag service (display name + service key).</summary>
public sealed record HydrusService(string Name, string Key);

/// <summary>State of a Case-2 duplicate-reconciliation job.</summary>
public enum CaseTwoState
{
    Pending,     // waiting for Hydrus to import the re-download
    DryRun,      // import confirmed; would flag as duplicate once LIVE
    Duplicated,  // flagged as a potential duplicate in Hydrus
    SameFile,    // the URL resolved to the original file; nothing to do
    Failed,      // the re-download didn't import, or the API call failed
}

/// <summary>A pending/So-far-resolved Case-2 duplicate reconciliation.</summary>
public sealed class CaseTwoJob
{
    public required string OriginalHash { get; init; }
    public required string Url { get; init; }
    public required string Label { get; init; }
    public CaseTwoState State { get; set; } = CaseTwoState.Pending;
    public string Note { get; set; } = "waiting for Hydrus to import the better version…";
    public string? NewHash { get; set; }
}
