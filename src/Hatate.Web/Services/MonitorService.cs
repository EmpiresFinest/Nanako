using Hatate;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.Hosting;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services;

/// <summary>
/// Background inbox monitor (the "master switch" automation). Each pass runs two decoupled
/// stages that share the processing tag as their queue marker:
///
///   Stage A (intake): find inbox files with NO tags (URLs are fine) and stamp them with
///   the processing tag (e.g. hatate:processing). Videos are diverted straight to
///   "not found" so the AI sweep handles them.
///
///   Stage B (worker): find inbox files CARRYING the processing tag, search each, send the
///   result to Hydrus (found/not-found + Case 1/2), stamp the terminal tag, clear the
///   processing tag, then reconcile Case-2 duplicates.
///
/// Because the worker keys on the tag rather than this pass's intake list, files left in
/// "processing" by a crash, restart, or rate-limited pass are picked up automatically on a
/// later pass — nothing is ever stranded. Files hand-tagged "processing" in Hydrus also
/// enter the queue. Tag-only mode runs intake only. If no processing tag is configured the
/// monitor falls back to the old single-stage behaviour (search the 0-tag files directly).
///
/// It runs headlessly and independently of the interactive dashboard — and the manual
/// dashboard flow works whether or not this is enabled. Two safety gates, both persisted:
/// <c>MonitorEnabled</c> (off by default) and <c>MonitorDryRun</c> (on by default — detect
/// + search but write nothing, so the first runs can be observed).
///
/// When local AI tagging is enabled with auto-on-not-found, each pass also runs an AI sweep
/// that keys on the "not found" TAG (see <see cref="AiTaggingService.SweepNotFoundAsync"/>):
/// it AI-tags any not-found file lacking the AI marker — covering the backlog and files the
/// user tags "hatate:not found" by hand in Hydrus, not just files that go not-found this pass.
/// </summary>
public sealed class MonitorService : BackgroundService
{
    private readonly CaseTwoReconciler reconciler;
    private readonly AiTaggingService aiTagging;
    private readonly SearchLog searchLog;

    private readonly object logGate = new();
    private readonly LinkedList<string> log = new();

    private volatile bool runNowRequested;
    private DateTime nextRunUtc;

    public MonitorService(CaseTwoReconciler reconciler, AiTaggingService aiTagging, SearchLog searchLog)
    {
        this.reconciler = reconciler;
        this.aiTagging = aiTagging;
        this.searchLog = searchLog;
    }

    public event Action? Changed;

    public bool IsRunning { get; private set; }
    public DateTime? LastRunUtc { get; private set; }
    public string LastRunSummary { get; private set; } = "Has not run yet.";

    public bool Enabled => Options.Default.MonitorEnabled;
    public bool DryRun => Options.Default.MonitorDryRun;
    public bool TagOnly => Options.Default.MonitorTagOnly;
    public int IntervalMinutes => Math.Max(1, Options.Default.MonitorIntervalMinutes);
    public DateTime? NextRunUtc => this.Enabled ? this.nextRunUtc : null;

    public IReadOnlyCollection<string> Log
    {
        get { lock (this.logGate) { return this.log.ToArray(); } }
    }

    /// <summary>Ask the monitor to run a pass as soon as possible (within a tick).</summary>
    public void RequestRunNow()
    {
        this.runNowRequested = true;
        this.RaiseChanged();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        this.nextRunUtc = DateTime.UtcNow.AddMinutes(this.IntervalMinutes);

        // Let the app finish starting before the first possible run.
        try { await Task.Delay(TimeSpan.FromSeconds(8), stoppingToken); }
        catch (TaskCanceledException) { return; }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool due = this.Enabled && DateTime.UtcNow >= this.nextRunUtc;

                if (this.runNowRequested || due)
                {
                    this.runNowRequested = false;
                    await this.RunPassAsync(stoppingToken);
                    this.nextRunUtc = DateTime.UtcNow.AddMinutes(this.IntervalMinutes);
                }
            }
            catch (Exception ex)
            {
                this.AddLog("Monitor loop error: " + ex.Message);
            }

            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Run a single pass. Honors the dry-run flag (searches but writes nothing). Guarded so
    /// it never overlaps itself.
    /// </summary>
    public async Task RunPassAsync(CancellationToken ct = default)
    {
        if (this.IsRunning)
        {
            return;
        }

        this.IsRunning = true;
        this.RaiseChanged();

        bool dry = this.DryRun;
        bool tagOnly = Options.Default.MonitorTagOnly;
        string processingTag = (Options.Default.ProcessingTag ?? string.Empty).Trim();

        // Two-stage mode needs the processing tag as its queue marker; without one we
        // fall back to the old single-stage behaviour (search the 0-tag files directly).
        bool twoStage = processingTag.Length > 0;

        int searched = 0, found = 0, notfound = 0, sent = 0, rateLimited = 0, tagged = 0, aiTagged = 0;

        // Fresh search engine per pass: resets the internal stop flag (a prior SauceNAO
        // daily-limit must not poison later passes) and reloads the whitelist/ignoreds.
        var search = new SearchService();

        // Feed the shared search log so monitor searches show up alongside manual ones.
        search.Logged += this.searchLog.Add;

        try
        {
            this.AddLog(dry
                ? "Pass started (DRY-RUN — nothing will be written)."
                : tagOnly ? "Pass started (LIVE — tag-only: stamping processing tag, no search/send)."
                : "Pass started (LIVE).");
            App.hydrusApi.ResetUnreachableFlag();

            int batch = Math.Max(1, Options.Default.MonitorBatchSize);

            // ---- Stage A: intake. Inbox files with NO tags enter the work queue by being
            // stamped with the processing tag. We deliberately do NOT require zero URLs —
            // many downloaded files have a source URL that yields no tags (4chan, etc.),
            // and those still need tagging. Once stamped (or terminally tagged, for
            // videos) a file leaves this pool, so intake never re-queues it.
            JArray? ids = await App.hydrusApi.SearchFiles(
                new[] { "system:number of tags = 0" },
                inbox: true, archive: false);

            if (ids is null || App.hydrusApi.Unreachable)
            {
                this.AddLog("Could not query Hydrus for candidates.");
                this.LastRunSummary = "Query failed.";
                return;
            }

            // File ids queued this pass — used to simulate the queue in dry-run,
            // where nothing is actually stamped.
            var queuedNow = new List<string>();

            if (ids.Count == 0)
            {
                this.AddLog("No new inbox files (0 tags).");
            }
            else if (twoStage)
            {
                JArray intake = ids.Count > batch ? new JArray(ids.Take(batch)) : ids;
                this.AddLog($"{ids.Count} new inbox file(s); queueing {intake.Count} this pass.");

                JArray? intakeMetas = await App.hydrusApi.GetFilesMetadata(new JArray(intake));

                if (intakeMetas is null || App.hydrusApi.Unreachable)
                {
                    this.AddLog("Failed to load intake metadata.");
                    this.LastRunSummary = "Metadata load failed.";
                    return;
                }

                foreach (JToken token in intakeMetas)
                {
                    if (ct.IsCancellationRequested || App.hydrusApi.Unreachable)
                    {
                        break;
                    }

                    var meta = new HydrusMetadata(token);

                    if (!meta.IsTaggable)
                    {
                        continue;
                    }

                    // Videos can't be reverse-searched on SauceNAO/IQDB (both take a still
                    // image), so don't queue them: mark them "not found" directly, which
                    // lets the AI sweep below tag them from the Hydrus thumbnail frame.
                    if (meta.IsVideo)
                    {
                        notfound++;
                        await this.MarkVideoNotFoundAsync(meta, dry);
                        continue;
                    }

                    if (!dry)
                    {
                        await App.hydrusApi.AddStatusTagsForFile(meta.Hash, new[] { processingTag });
                    }

                    queuedNow.Add(meta.FileId);
                    tagged++;
                }

                if (dry && tagged > 0)
                {
                    this.AddLog($"Would stamp \"{processingTag}\" on {tagged} file(s).");
                }
            }

            // ---- Stage B: worker. The queue is "anything in the inbox carrying the
            // processing tag" — which automatically includes files left over from a crash,
            // a restart or a rate-limited pass, plus anything hand-tagged "processing" in
            // Hydrus. Skipped in tag-only mode (intake only).
            if (!tagOnly)
            {
                JArray? workIds;

                if (twoStage)
                {
                    workIds = await App.hydrusApi.SearchFiles(
                        new[] { processingTag }, inbox: true, archive: false);

                    if (workIds is null || App.hydrusApi.Unreachable)
                    {
                        this.AddLog("Could not query Hydrus for the processing queue.");
                        this.LastRunSummary = "Query failed.";
                        return;
                    }

                    // Dry-run stamps nothing, so simulate: the files intaken above WOULD
                    // be in the queue by now.
                    if (dry && queuedNow.Count > 0)
                    {
                        var seen = new HashSet<string>(workIds.Select(t => t.ToString()));

                        foreach (string id in queuedNow)
                        {
                            if (seen.Add(id))
                            {
                                workIds.Add(long.TryParse(id, out long numericId) ? numericId : id);
                            }
                        }
                    }
                }
                else
                {
                    // Legacy single-stage (no processing tag configured): work the 0-tag
                    // candidates directly, like before.
                    workIds = ids;
                }

                if (workIds.Count == 0)
                {
                    this.AddLog(twoStage ? "Processing queue is empty." : "Nothing to search.");
                }
                else
                {
                    JArray take = workIds.Count > batch ? new JArray(workIds.Take(batch)) : workIds;
                    this.AddLog($"{workIds.Count} file(s) in the queue; searching {take.Count} this pass.");

                    JArray? metas = await App.hydrusApi.GetFilesMetadata(new JArray(take));

                    if (metas is null || App.hydrusApi.Unreachable)
                    {
                        this.AddLog("Failed to load candidate metadata.");
                        this.LastRunSummary = "Metadata load failed.";
                        return;
                    }

                    foreach (JToken token in metas)
                    {
                        if (ct.IsCancellationRequested || App.hydrusApi.Unreachable)
                        {
                            break;
                        }

                        var meta = new HydrusMetadata(token);

                        if (!meta.IsTaggable)
                        {
                            continue;
                        }

                        // A video can still reach the queue by being hand-tagged
                        // "processing" in Hydrus (or via the legacy 0-tag pool): divert it
                        // to not-found for the AI sweep and clear it from the queue.
                        if (meta.IsVideo)
                        {
                            notfound++;
                            await this.MarkVideoNotFoundAsync(meta, dry);

                            if (twoStage && !dry)
                            {
                                await App.hydrusApi.RemoveTagFromLocalServices(meta.Hash, processingTag);
                            }
                            continue;
                        }

                        string thumbPath = await App.hydrusApi.DownloadThumbnailAsync(meta, App.ThumbsDirPath);
                        var result = new Result(thumbPath);
                        result.SetHydrusMetadata(meta);

                        await search.SearchAsync(result, search.SearchEngine);
                        searched++;

                        if (result.RateLimited)
                        {
                            rateLimited++;
                            // Respect the rate limit: stop this pass instead of hammering the
                            // search engine with the rest of the batch. The processing tag stays
                            // in place, so the file simply remains in the queue and is retried
                            // on the next run, by which time the limit has reset.
                            this.AddLog("Rate limited by the search engine — stopping this pass early; will resume next run.");
                            break;
                        }

                        if (result.Found) { found++; } else { notfound++; }

                        if (!dry)
                        {
                            bool ok = await search.SendToHydrusAsync(result);

                            if (ok)
                            {
                                sent++;

                                if (Options.Default.SetOriginalAsDuplicate && result.HasMatch
                                    && result.IsRemoteBetterThanLocal && !result.Unavailable
                                    && !string.IsNullOrEmpty(result.Url))
                                {
                                    this.reconciler.Record(result.Local.Hash, result.Url,
                                        $"{result.Local.Width}x{result.Local.Height} {result.Local.Format}");
                                }
                            }

                            // Guarantee a terminal tag so the file is never reprocessed.
                            // (Independent of the AddFound/AddNotfound settings, which govern
                            // the manual flow.) A successful Case 2 send already stamped the
                            // "replaced" marker via SendToHydrusAsync, so only stamp
                            // found/not-found for the other outcomes to avoid marking a
                            // replaced original as "found".
                            bool replaced = ok && Options.Default.AddReplacedTag
                                && result.HasMatch && result.IsRemoteBetterThanLocal && !result.Unavailable;

                            if (!replaced)
                            {
                                string terminal = result.Found ? Options.Default.FoundTag : Options.Default.NotfoundTag;
                                if (string.IsNullOrWhiteSpace(terminal))
                                {
                                    terminal = result.Found ? "hatate:found" : "hatate:not found";
                                }
                                await App.hydrusApi.AddStatusTagsForFile(result.Local.Hash, new[] { terminal.Trim() });
                            }

                            // Queue discipline: the processing tag is the queue marker, so the
                            // monitor ALWAYS clears it once a file reaches a terminal state —
                            // independent of the RemoveProcessingTag setting, which governs the
                            // manual flow. (SendToHydrusAsync may already have removed it; the
                            // removal is a harmless no-op then.)
                            if (twoStage)
                            {
                                await App.hydrusApi.RemoveTagFromLocalServices(result.Local.Hash, processingTag);
                            }
                        }

                        await this.PaceAsync(ct);
                    }

                    if (!dry)
                    {
                        string rec = await this.reconciler.ReconcileAsync(true);
                        this.AddLog(rec);
                    }
                }
            }

            // Local AI failover sweep: AI-tag files marked "not found" that haven't been
            // AI-processed yet. Keys on the not-found TAG (not this pass's search result), so
            // it also picks up the backlog and any file the user tags "hatate:not found" by
            // hand in Hydrus. Runs whether or not tag-only mode is on.
            if (Options.Default.AiTaggerEnabled
                && Options.Default.AiTaggerAutoOnNotFound
                && this.aiTagging.ResolveModel() != null)
            {
                try
                {
                    AiTaggingService.NotFoundSweepResult sweep = await this.aiTagging.SweepNotFoundAsync(
                        Math.Max(1, Options.Default.MonitorBatchSize), dry, this.AddLog, ct);

                    if (sweep.Backlog > 0)
                    {
                        aiTagged = sweep.Processed;
                        this.AddLog(dry
                            ? $"AI sweep (dry-run): {sweep.Backlog} not-found file(s) await AI tags; would process {sweep.Processed} this pass."
                            : $"AI sweep: {sweep.Processed}/{sweep.Backlog} not-found file(s) processed; {sweep.TagsWritten} tag(s) → ai_tags.");
                    }
                }
                catch (Exception ex)
                {
                    this.AddLog("AI sweep error: " + ex.Message);
                }
            }

            if (tagged == 0 && searched == 0 && notfound == 0 && aiTagged == 0)
            {
                this.LastRunSummary = "No candidates.";
            }
            else
            {
                this.LastRunSummary = tagOnly
                    ? $"{tagged} queued (tag-only)"
                        + (aiTagged > 0 ? $" · {aiTagged} AI-tagged" : string.Empty)
                        + (dry ? " (dry-run — nothing written)" : string.Empty)
                    : $"{tagged} queued · {searched} searched · {found} found · {notfound} not found · {sent} sent · {rateLimited} rate-limited"
                        + (aiTagged > 0 ? $" · {aiTagged} AI-tagged" : string.Empty)
                        + (dry ? " (dry-run — nothing written)" : string.Empty);
            }
            this.AddLog("Pass complete: " + this.LastRunSummary);
        }
        catch (Exception ex)
        {
            this.AddLog("Pass error: " + ex.Message);
        }
        finally
        {
            this.LastRunUtc = DateTime.UtcNow;
            this.IsRunning = false;
            this.RaiseChanged();
        }
    }

    /// <summary>
    /// Terminal-tag a video as "not found" — videos can't be reverse-searched, and the
    /// AI sweep picks them up from the Hydrus thumbnail frame. Dry-run only logs.
    /// </summary>
    private async Task MarkVideoNotFoundAsync(HydrusMetadata meta, bool dry)
    {
        if (dry)
        {
            this.AddLog($"Would mark video not-found for AI: file {meta.FileId}.");
            return;
        }

        string tag = (Options.Default.NotfoundTag ?? string.Empty).Trim();

        if (tag.Length == 0)
        {
            tag = "hatate:not found";
        }

        await App.hydrusApi.AddStatusTagsForFile(meta.Hash, new[] { tag });
    }

    /// <summary>Pace between searches, mirroring the manual loop's delay/randomize settings.</summary>
    private async Task PaceAsync(CancellationToken ct)
    {
        int delay = Options.Default.Delay;

        if (delay <= 0)
        {
            return;
        }

        if (Options.Default.Randomize)
        {
            int half = delay / 2;
            // Vary a little without Random (kept deterministic-ish): +/- up to half.
            delay += (DateTime.UtcNow.Millisecond % (half * 2 + 1)) - half;
        }

        try { await Task.Delay(Math.Max(1, delay) * 1000, ct); }
        catch (TaskCanceledException) { }
    }

    private void AddLog(string message)
    {
        string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;

        lock (this.logGate)
        {
            this.log.AddFirst(line);
            while (this.log.Count > 100)
            {
                this.log.RemoveLast();
            }
        }

        this.RaiseChanged();
    }

    private void RaiseChanged() => this.Changed?.Invoke();
}
