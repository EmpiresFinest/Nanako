namespace Hatate.Web.Services;

/// <summary>
/// In-memory, process-wide ring buffer of raw AI Vision model responses (the full
/// assistant message before the TAGS: line is parsed out), shown on the Logs page.
/// Newest first, capped so it can't grow without bound; cleared on restart.
/// Same pattern as <see cref="SearchLog"/>.
/// </summary>
public sealed class VisionLog
{
    public sealed class Entry
    {
        public DateTime TimeUtc { get; init; } = DateTime.UtcNow;
        public string FileId { get; init; } = "";
        public string Model { get; init; } = "";
        public TimeSpan? Elapsed { get; init; }

        /// <summary>Full raw model output (untrimmed of the TAGS: line). Null on error.</summary>
        public string? Response { get; init; }

        /// <summary>finish_reason from the API; "length" = truncated at max_tokens.</summary>
        public string? FinishReason { get; init; }

        public string? Error { get; init; }

        public bool IsTruncated => string.Equals(this.FinishReason, "length", StringComparison.OrdinalIgnoreCase);

        public bool IsError => this.Error != null;
    }

    private const int MaxEntries = 200;

    private readonly object gate = new();
    private readonly LinkedList<Entry> entries = new();

    /// <summary>Raised whenever an entry is added or the log is cleared.</summary>
    public event Action? Changed;

    public IReadOnlyList<Entry> Entries
    {
        get { lock (this.gate) { return this.entries.ToArray(); } }
    }

    public int Count
    {
        get { lock (this.gate) { return this.entries.Count; } }
    }

    /// <summary>Add one entry (newest first), trimming the oldest past the cap.</summary>
    public void Add(Entry entry)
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
