using Hatate;

namespace Hatate.Web.Services;

/// <summary>
/// In-memory, process-wide ring buffer of per-image search results (what IQDB / SauceNAO
/// returned for each search), shown on the Logs page. Fed by both the manual dashboard
/// (<see cref="SearchSession"/>) and the inbox monitor. Newest first, capped so it can't
/// grow without bound; cleared on restart (not persisted).
/// </summary>
public sealed class SearchLog
{
    private const int MaxEntries = 500;

    private readonly object gate = new();
    private readonly LinkedList<SearchLogEntry> entries = new();

    /// <summary>Raised whenever an entry is added or the log is cleared.</summary>
    public event Action? Changed;

    public IReadOnlyList<SearchLogEntry> Entries
    {
        get { lock (this.gate) { return this.entries.ToArray(); } }
    }

    public int Count
    {
        get { lock (this.gate) { return this.entries.Count; } }
    }

    /// <summary>Add one entry (newest first), trimming the oldest past the cap.</summary>
    public void Add(SearchLogEntry entry)
    {
        if (entry is null)
        {
            return;
        }

        lock (this.gate)
        {
            this.entries.AddFirst(entry);

            while (this.entries.Count > MaxEntries)
            {
                this.entries.RemoveLast();
            }
        }

        this.Changed?.Invoke();
    }

    public void Clear()
    {
        lock (this.gate)
        {
            this.entries.Clear();
        }

        this.Changed?.Invoke();
    }
}
