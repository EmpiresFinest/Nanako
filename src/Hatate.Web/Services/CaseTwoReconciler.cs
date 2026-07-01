using Hatate;

namespace Hatate.Web.Services;

/// <summary>
/// Shared store + resolver for Case-2 duplicate reconciliation, used by BOTH the manual
/// dashboard flow and the background inbox monitor — so a "Reconcile" works regardless of
/// which one recorded the job, and each is functional without the other.
///
/// When a Case-2 send happens (remote better → URL sent → Hydrus re-imports a NEW file),
/// we record { original hash, exact URL }. Reconciling asks Hydrus what that URL imported;
/// once a different, imported file is confirmed we flag the pair as a POTENTIAL duplicate
/// so it surfaces in Hydrus's duplicate filter. Never merges or deletes.
/// </summary>
public sealed class CaseTwoReconciler
{
    private readonly List<CaseTwoJob> jobs = new();
    private readonly object gate = new();

    public event Action? Changed;

    public IReadOnlyList<CaseTwoJob> Jobs => this.jobs;
    public int PendingCount => this.jobs.Count(j => j.State is CaseTwoState.Pending or CaseTwoState.DryRun);
    public bool IsReconciling { get; private set; }

    /// <summary>Record a Case-2 send. Caller decides it's genuinely Case 2; deduped by (hash, url).</summary>
    public void Record(string originalHash, string url, string label)
    {
        if (string.IsNullOrEmpty(originalHash) || string.IsNullOrEmpty(url))
        {
            return;
        }

        lock (this.gate)
        {
            if (this.jobs.Any(j => j.OriginalHash == originalHash && j.Url == url))
            {
                return;
            }

            this.jobs.Add(new CaseTwoJob
            {
                OriginalHash = originalHash,
                Url = url,
                Label = label ?? string.Empty,
            });
        }

        this.RaiseChanged();
    }

    /// <summary>
    /// Reconcile every pending job. When <paramref name="live"/> is false, confirmed pairs
    /// are marked DryRun (reported, not written). Returns a human-readable summary. Safe to
    /// run repeatedly — jobs whose import hasn't finished stay pending.
    /// </summary>
    public async Task<string> ReconcileAsync(bool live)
    {
        if (this.IsReconciling)
        {
            return "Reconcile already running.";
        }

        List<CaseTwoJob> pending;
        lock (this.gate)
        {
            pending = this.jobs.Where(j => j.State is CaseTwoState.Pending or CaseTwoState.DryRun).ToList();
        }

        if (pending.Count == 0)
        {
            return "No Case-2 duplicates to reconcile.";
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

                if (!live)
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

            int dryReady = this.jobs.Count(j => j.State == CaseTwoState.DryRun);

            return live
                ? $"Reconcile: {flagged} flagged as duplicates, {waiting} still importing, {same} unchanged, {failed} failed."
                : $"DRY-RUN reconcile: {dryReady} ready to flag, {waiting} still importing — enable LIVE to apply.";
        }
        finally
        {
            this.IsReconciling = false;
            this.RaiseChanged();
        }
    }

    /// <summary>Drop jobs that are done, keeping still-pending ones.</summary>
    public void ClearResolved()
    {
        lock (this.gate)
        {
            this.jobs.RemoveAll(j => j.State is not (CaseTwoState.Pending or CaseTwoState.DryRun));
        }
        this.RaiseChanged();
    }

    private void RaiseChanged() => this.Changed?.Invoke();
}

/// <summary>State of a Case-2 duplicate-reconciliation job.</summary>
public enum CaseTwoState
{
    Pending,     // waiting for Hydrus to import the re-download
    DryRun,      // import confirmed; would flag as duplicate once LIVE
    Duplicated,  // flagged as a potential duplicate in Hydrus
    SameFile,    // the URL resolved to the original file; nothing to do
    Failed,      // the re-download didn't import, or the API call failed
}

/// <summary>A pending / resolved Case-2 duplicate reconciliation.</summary>
public sealed class CaseTwoJob
{
    public required string OriginalHash { get; init; }
    public required string Url { get; init; }
    public required string Label { get; init; }
    public CaseTwoState State { get; set; } = CaseTwoState.Pending;
    public string Note { get; set; } = "waiting for Hydrus to import the better version…";
    public string? NewHash { get; set; }
}
