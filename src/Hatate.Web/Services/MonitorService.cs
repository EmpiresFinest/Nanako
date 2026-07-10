using Hatate;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.Hosting;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services;

/// <summary>
/// Background inbox monitor (the "master switch" automation). On a schedule it finds
/// inbox files with NO tags (URLs are fine), tags each "processing", searches it, and sends
/// the result to Hydrus (found/not-found + Case 1/2), then reconciles Case-2 duplicates.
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

            // Candidates: inbox files with NO tags. We deliberately do NOT require zero
            // URLs — many downloaded files have a source URL that yields no tags (4chan,
            // etc.), and those still need tagging. A file leaves this pool once it gets a
            // terminal found/not-found tag, so it isn't reprocessed.
            JArray? ids = await App.hydrusApi.SearchFiles(
                new[] { "system:number of tags = 0" },
                inbox: true, archive: false);

            if (ids is null || App.hydrusApi.Unreachable)
            {
                this.AddLog("Could not query Hydrus for candidates.");
                this.LastRunSummary = "Query failed.";
                return;
            }

            // No 0-tag candidates does NOT mean there's nothing to do: the AI not-found
            // sweep below keys on the "not found" tag and may still have backlog/hand-tagged
            // files to process. So we skip the main loop but fall through to the sweep.
            if (ids.Count == 0)
            {
                this.AddLog("No new inbox files (0 tags).");
            }
            else
            {
            int batch = Math.Max(1, Options.Default.MonitorBatchSize);
            JArray take = ids.Count > batch ? new JArray(ids.Take(batch)) : ids;
            this.AddLog($"{ids.Count} candidate(s); processing {take.Count} this pass.");

            JArray? metas = await App.hydrusApi.GetFilesMetadata(take);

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

                // Tag-only mode: just stamp the processing tag and move on — no thumbnail
                // download, no search, no send. Queues the inbox for a later full/manual pass.
                if (tagOnly)
                {
                    if (!dry && processingTag.Length > 0)
                    {
                        await App.hydrusApi.AddStatusTagsForFile(meta.Hash, new[] { processingTag });
                    }
                    tagged++;
                    continue;
                }

                // Videos can't be reverse-searched on SauceNAO/IQDB (both take a still
                // image), so don't waste a lookup. Mark them "not found" — that removes
                // them from the 0-tag candidate pool and lets the AI sweep below tag them
                // from the Hydrus thumbnail frame.
                if (meta.IsVideo)
                {
                    notfound++;
                    if (!dry)
                    {
                        string vt = (Options.Default.NotfoundTag ?? string.Empty).Trim();
                        if (vt.Length == 0) { vt = "hatate:not found"; }
                        await App.hydrusApi.AddStatusTagsForFile(meta.Hash, new[] { vt });
                    }
                    else
                    {
                        this.AddLog($"Would mark video not-found for AI: file {meta.FileId}.");
                    }
                    continue;
                }

                string thumbPath = await App.hydrusApi.DownloadThumbnailAsync(meta, App.ThumbsDirPath);
                var result = new Result(thumbPath);
                result.SetHydrusMetadata(meta);

                // Stamp as "processing" so an interrupted pass leaves a visible marker.
                if (!dry && processingTag.Length > 0)
                {
                    await App.hydrusApi.AddStatusTagsForFile(result.Local.Hash, new[] { processingTag });
                }

                await search.SearchAsync(result, search.SearchEngine);
                searched++;

                if (result.RateLimited)
                {
                    rateLimited++;
                    // Undo the processing tag so this file returns to the 0-tag candidate
                    // pool and gets retried on a later pass. Removed from whichever local
                    // service actually holds it (status service or destination).
                    if (!dry && processingTag.Length > 0)
                    {
                        await App.hydrusApi.RemoveTagFromLocalServices(result.Local.Hash, processingTag);
                    }
                    // Respect the rate limit: stop this pass instead of hammering the search
                    // engine with the rest of the batch. The remaining candidates are picked
                    // up on the next scheduled run, by which time the limit has reset.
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

                    // Guarantee a terminal tag so the file leaves the 0-tag candidate pool and
                    // is never reprocessed. (Independent of the AddFound/AddNotfound settings,
                    // which govern the manual flow.) A successful Case 2 send already stamped
                    // the "replaced" marker via SendToHydrusAsync, so only stamp found/not-found
                    // for the other outcomes to avoid marking a replaced original as "found".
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
                }

                await this.PaceAsync(ct);
            }

            if (!dry && !tagOnly)
            {
                string rec = await this.reconciler.ReconcileAsync(true);
                this.AddLog(rec);
            }
            } // end else (had 0-tag candidates)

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

            if (ids.Count == 0 && aiTagged == 0)
            {
                this.LastRunSummary = "No candidates.";
            }
            else
            {
                this.LastRunSummary = tagOnly
                    ? $"{tagged} tagged (tag-only)"
                        + (aiTagged > 0 ? $" · {aiTagged} AI-tagged" : string.Empty)
                        + (dry ? " (dry-run — nothing written)" : string.Empty)
                    : $"{searched} searched · {found} found · {notfound} not found · {sent} sent · {rateLimited} rate-limited"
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
