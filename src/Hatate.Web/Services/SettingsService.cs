using Hatate;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services;

/// <summary>
/// Backs the Settings page. Reads/writes the single settings.json (via
/// <see cref="Options.Default"/>), the ordered source list (<see cref="App.sources"/>,
/// serialized into <c>Settings.Sources</c>), and the two plain-text filter files the
/// search pipeline reads: <c>alloweds.txt</c> (whitelist) and <c>ignoreds.txt</c>.
///
/// After a save it re-serializes the sources and asks the <see cref="SearchSession"/>
/// to reload its cached filter lists so changes take effect without a restart. The
/// Hydrus host/key are read per-request by the API client, so those changes apply
/// immediately too.
/// </summary>
public sealed class SettingsService
{
    private readonly SearchSession session;

    public SettingsService(SearchSession session)
    {
        this.session = session;
        this.LoadSources();
        this.LoadFilterFiles();
    }

    /// <summary>Direct handle to the persisted settings for two-way binding in the UI.</summary>
    public Options S => Options.Default;

    public string StatusMessage { get; private set; } = string.Empty;
    public bool? ConnectionOk { get; private set; }
    public bool IsTesting { get; private set; }

    /*
    ============================================
    Sources (enable / get-tags / ordering)
    ============================================
    */

    /// <summary>The live source objects (from <see cref="App.sources"/>), display-ordered.</summary>
    public List<Source> Sources { get; private set; } = new();

    private void LoadSources()
    {
        this.Sources = App.sources.SourcesList
            .OrderBy(s => s.Ordering)
            .ToList();
    }

    public static string SourceName(Source s) => s.Value.ToString();

    public void MoveSourceUp(Source s)
    {
        int i = this.Sources.IndexOf(s);
        if (i > 0)
        {
            (this.Sources[i - 1], this.Sources[i]) = (this.Sources[i], this.Sources[i - 1]);
        }
    }

    public void MoveSourceDown(Source s)
    {
        int i = this.Sources.IndexOf(s);
        if (i >= 0 && i < this.Sources.Count - 1)
        {
            (this.Sources[i + 1], this.Sources[i]) = (this.Sources[i], this.Sources[i + 1]);
        }
    }

    /*
    ============================================
    Whitelist / ignored tags (plain-text files)
    ============================================
    */

    /// <summary>Whitelist entries, one per line (namespace:*, namespace:value, or bare value).</summary>
    public string WhitelistText { get; set; } = string.Empty;

    /// <summary>Ignored tags, one per line (their exact namespaced form).</summary>
    public string IgnoredsText { get; set; } = string.Empty;

    /// <summary>AI-tag whitelist, independent of the booru flow (ai_alloweds.txt).</summary>
    public string AiWhitelistText { get; set; } = string.Empty;

    /// <summary>AI-tag ignored list, independent of the booru flow (ai_ignoreds.txt).</summary>
    public string AiIgnoredsText { get; set; } = string.Empty;

    private static string AllowedsPath => Path.Combine(Options.ConfigDirectory, "alloweds.txt");
    private static string IgnoredsPath => Path.Combine(Options.ConfigDirectory, "ignoreds.txt");
    private static string AiAllowedsPath => Path.Combine(Options.ConfigDirectory, "ai_alloweds.txt");
    private static string AiIgnoredsPath => Path.Combine(Options.ConfigDirectory, "ai_ignoreds.txt");

    private void LoadFilterFiles()
    {
        this.WhitelistText = File.Exists(AllowedsPath) ? File.ReadAllText(AllowedsPath) : string.Empty;
        this.IgnoredsText = File.Exists(IgnoredsPath) ? File.ReadAllText(IgnoredsPath) : string.Empty;
        this.AiWhitelistText = File.Exists(AiAllowedsPath) ? File.ReadAllText(AiAllowedsPath) : string.Empty;
        this.AiIgnoredsText = File.Exists(AiIgnoredsPath) ? File.ReadAllText(AiIgnoredsPath) : string.Empty;
    }

    /// <summary>Writable Hydrus tag services (for the AI-tag service picker).</summary>
    public List<HydrusService> TagServices { get; } = new();

    /// <summary>Load the writable tag services so the AI-tag destination can be picked.</summary>
    public async Task LoadTagServicesAsync()
    {
        this.TagServices.Clear();

        foreach (var kv in await App.hydrusApi.GetTagServicesAsync())
        {
            this.TagServices.Add(new HydrusService(kv.Key, kv.Value));
        }
    }

    /*
    ============================================
    Save / test
    ============================================
    */

    public void Save()
    {
        // Ordering is derived from list position (1-based); this mutates the shared
        // Source objects held by App.sources, so Serialize() picks up the new state.
        for (int i = 0; i < this.Sources.Count; i++)
        {
            this.Sources[i].Ordering = (byte)(i + 1);
        }

        Options.Default.Sources = App.sources.Serialize();
        Options.Default.Save();

        Directory.CreateDirectory(Options.ConfigDirectory);
        File.WriteAllLines(AllowedsPath, SplitLines(this.WhitelistText));
        File.WriteAllLines(IgnoredsPath, SplitLines(this.IgnoredsText));
        File.WriteAllLines(AiAllowedsPath, SplitLines(this.AiWhitelistText));
        File.WriteAllLines(AiIgnoredsPath, SplitLines(this.AiIgnoredsText));
        this.session.ReloadFilterLists();

        this.StatusMessage = "Settings saved.";
    }

    public async Task TestConnectionAsync()
    {
        this.IsTesting = true;
        this.StatusMessage = "Testing connection...";

        // Persist the host/key first so the ping uses what's on screen.
        Options.Default.Save();

        bool ok = await this.session.CheckHydrusAsync();

        this.ConnectionOk = ok;
        this.StatusMessage = ok
            ? "Connected to Hydrus."
            : "Could not reach Hydrus — check the host and access key.";
        this.IsTesting = false;
    }

    private static string[] SplitLines(string? text) =>
        (text ?? string.Empty)
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();
}
