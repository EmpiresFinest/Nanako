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
HApp.ModelsDirectory = Environment.GetEnvironmentVariable("HATATE_MODELS_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "models");

Directory.CreateDirectory(Options.ConfigDirectory);
Directory.CreateDirectory(HApp.DataDirectory);
Directory.CreateDirectory(HApp.ModelsDirectory);

// Seed the AI tagger's whitelist on first run with the user's primary use — only
// character:* and series:* tags pass by default (independent of the booru flow's
// whitelist). They can edit ai_alloweds.txt / ai_ignoreds.txt later.
string aiAllowedsPath = Path.Combine(Options.ConfigDirectory, "ai_alloweds.txt");
if (!File.Exists(aiAllowedsPath))
{
    File.WriteAllText(aiAllowedsPath, "character:*\r\nseries:*\r\n");
}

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
builder.Services.AddSingleton<SearchLog>();
builder.Services.AddSingleton<SearchSession>();
builder.Services.AddSingleton<SettingsService>();

// Local AI tagger — singleton so loaded ONNX sessions are cached for the app's life.
builder.Services.AddSingleton<Hatate.Tagging.ILocalTagger, Hatate.Tagging.OnnxLocalTagger>();
builder.Services.AddSingleton<AiTaggingService>();
builder.Services.AddSingleton<ModelManagerService>();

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

// Serve the FULL original file for a result (by session index) straight from Hydrus,
// with its real content-type + range support — so the review UI can play a video or
// animate a GIF, and any file can be opened at full resolution in a new tab.
app.MapGet("/file/local/{index:int}", async (int index, SearchSession session) =>
{
    var results = session.Results;

    if (index < 0 || index >= results.Count)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    var r = results[index];

    if (string.IsNullOrEmpty(r.HydrusFileId))
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    byte[]? bytes = await HApp.hydrusApi.GetFileBytesAsync(r.HydrusFileId);

    if (bytes is null || bytes.Length == 0)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    string contentType = string.IsNullOrEmpty(r.Mime) ? "application/octet-stream" : r.Mime;

    return Microsoft.AspNetCore.Http.Results.File(bytes, contentType, enableRangeProcessing: true);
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
