using Hatate;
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

    public string Status { get; private set; } = "Idle.";
    public bool IsSearching { get; private set; }
    public bool IsQuerying { get; private set; }
    public int Found { get; private set; }
    public int NotFound { get; private set; }

    /// <summary>Last known Hydrus reachability, refreshed by <see cref="CheckHydrusAsync"/>.</summary>
    public bool? HydrusReachable { get; private set; }
    public string HydrusHost => Options.Default.HydrusApiHost;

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

            JArray? fileIds = await App.hydrusApi.SearchFiles(tagArray, inboxOnly, archiveOnly);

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
    }

    public void StopSearch()
    {
        this.cts?.Cancel();
        this.Status = "Stopping...";
        this.RaiseChanged();
    }

    private void RaiseChanged() => this.Changed?.Invoke();
}
