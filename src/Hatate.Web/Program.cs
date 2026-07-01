using Hatate.Web.Services;
using HApp = Hatate.App;
using Options = Hatate.Properties.Settings;

// --- Hatate runtime bootstrap -------------------------------------------------
// Resolve the config/data locations (env-overridable for the container) before
// anything touches Settings.Default or the Hydrus client.
Options.ConfigDirectory = Environment.GetEnvironmentVariable("HATATE_CONFIG_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "config");
HApp.DataDirectory = Environment.GetEnvironmentVariable("HATATE_DATA_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "data");

Directory.CreateDirectory(Options.ConfigDirectory);
Directory.CreateDirectory(HApp.DataDirectory);

// First-run migration: if there's no settings.json yet but a WPF user.config is
// pointed at via HATATE_IMPORT_USERCONFIG, import the user's existing settings.
if (!File.Exists(Options.FilePath))
{
    string? userConfig = Environment.GetEnvironmentVariable("HATATE_IMPORT_USERCONFIG");
    if (!string.IsNullOrEmpty(userConfig))
    {
        int migrated = Hatate.Properties.SettingsMigration.ImportFromUserConfig(userConfig, Options.Default);
        if (migrated > 0)
        {
            Options.Default.Save();
            Console.WriteLine($"[Hatate] Migrated {migrated} settings from {userConfig}");
        }
    }
}

HApp.Init();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// One shared session for this single-user tool.
builder.Services.AddSingleton<CaseTwoReconciler>();
builder.Services.AddSingleton<SearchSession>();
builder.Services.AddSingleton<SettingsService>();

// Background inbox monitor (singleton + hosted service so the UI can read/drive it).
builder.Services.AddSingleton<MonitorService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MonitorService>());

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStaticFiles();
app.UseAntiforgery();

// Serve the local Hydrus thumbnail for a result (by its index in the session) so
// the review UI can show it alongside the remote match image.
app.MapGet("/img/local/{index:int}", (int index, SearchSession session) =>
{
    var results = session.Results;

    if (index < 0 || index >= results.Count)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    string path = results[index].LocalImageFilePath;

    if (string.IsNullOrEmpty(path) || !File.Exists(path))
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    return Microsoft.AspNetCore.Http.Results.File(path, ContentTypeFor(path));
});

app.MapRazorComponents<Hatate.Web.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();

static string ContentTypeFor(string path)
{
    string ext = Path.GetExtension(path).ToLowerInvariant();
    return ext switch
    {
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".tiff" or ".tif" => "image/tiff",
        _ => "image/jpeg",
    };
}
