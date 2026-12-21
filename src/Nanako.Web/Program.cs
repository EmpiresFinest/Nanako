using Nanako.Web.Services;
using HApp = Nanako.App;
using Options = Nanako.Properties.Settings;

// --- Nanako runtime bootstrap -------------------------------------------------
// Resolve the config/data locations (env-overridable for the container) before
// anything touches Settings.Default or the Hydrus client.
Options.ConfigDirectory = Environment.GetEnvironmentVariable("NANAKO_CONFIG_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "config");
HApp.DataDirectory = Environment.GetEnvironmentVariable("NANAKO_DATA_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "data");
HApp.ModelsDirectory = Environment.GetEnvironmentVariable("NANAKO_MODELS_DIR")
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
// pointed at via NANAKO_IMPORT_USERCONFIG, import the user's existing settings.
if (!File.Exists(Options.FilePath))
{
    string? userConfig = Environment.GetEnvironmentVariable("NANAKO_IMPORT_USERCONFIG");
    if (!string.IsNullOrEmpty(userConfig))
    {
        int migrated = Nanako.Properties.SettingsMigration.ImportFromUserConfig(userConfig, Options.Default);
        if (migrated > 0)
        {
            Options.Default.Save();
            Console.WriteLine($"[Nanako] Migrated {migrated} settings from {userConfig}");
        }
    }
}

HApp.Init();

// ImageSharp keeps a pool of pixel buffers for reuse; by default it can grow to a
// sizeable share of the machine's RAM and sits there. Nanako decodes one image at a
// time, so a small pool loses nothing.
SixLabors.ImageSharp.Configuration.Default.MemoryAllocator =
    SixLabors.ImageSharp.Memory.MemoryAllocator.Create(new SixLabors.ImageSharp.Memory.MemoryAllocatorOptions
    {
        MaximumPoolSizeMegabytes = 64,
    });

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(circuit =>
    {
        // Keep a dropped connection's session alive for a while: a phone doing an
        // archive/delete pass disconnects every time its screen locks, and unlocking
        // should resume the page as it was rather than reload it.
        circuit.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(30);
    });

// One shared session for this single-user tool.
builder.Services.AddSingleton<CaseTwoReconciler>();
builder.Services.AddSingleton<SearchLog>();
builder.Services.AddSingleton<SearchSession>();
builder.Services.AddSingleton<SettingsService>();

// Local AI tagger — singleton so loaded ONNX sessions are cached for the app's life.
builder.Services.AddSingleton<Nanako.Tagging.ILocalTagger, Nanako.Tagging.OnnxLocalTagger>();
builder.Services.AddSingleton<AiTaggingService>();
builder.Services.AddSingleton<ModelManagerService>();

// Standalone AI Vision tab (LLM endpoint client + page state + response log).
builder.Services.AddSingleton<VisionLog>();
builder.Services.AddSingleton<VisionService>();

// Standalone Browse tab (Hydrus image browser state).
builder.Services.AddSingleton<BrowseService>();

// Standalone archive/delete filter (triage session; reuses Browse's metadata parsing).
builder.Services.AddSingleton<FilterService>();

// In-app Help (docs/*.md embedded in the assembly).
builder.Services.AddSingleton<DocsService>();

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
app.MapGet("/file/local/{index:int}", async (int index, SearchSession session, HttpContext ctx) =>
{
    var results = session.Results;

    if (index < 0 || index >= results.Count || string.IsNullOrEmpty(results[index].HydrusFileId))
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    // Streamed, not buffered: reading the whole file first put every opened video
    // (hundreds of MB) into memory at once.
    return await ProxyHydrusFileAsync(results[index].HydrusFileId, ctx);
});

// Serve a file's Hydrus thumbnail by file id for the AI Vision tab's grid (its
// items aren't part of the SearchSession, so the /img/local route can't serve them).
app.MapGet("/img/vision/{fileId:long}", async (long fileId) =>
{
    byte[]? bytes = await HApp.hydrusApi.GetThumbnailBytesAsync(fileId.ToString());

    if (bytes is null || bytes.Length == 0)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    // Hydrus thumbnails are PNG or JPEG regardless of the source file type.
    bool isPng = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    return Microsoft.AspNetCore.Http.Results.File(bytes, isPng ? "image/png" : "image/jpeg");
});

// Serve the EXACT image the AI Vision tab sends to the model (full file downscaled
// to VisionMaxImageEdge as JPEG; thumbnail frame for videos) so clicking a file on
// the Vision tab shows what the model actually saw. Only works for loaded files.
app.MapGet("/img/vision/full/{fileId:long}", async (long fileId, VisionService vision) =>
{
    byte[]? bytes = await vision.GetRequestImageBytesAsync(fileId.ToString());

    if (bytes is null || bytes.Length == 0)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    // Usually the re-encoded JPEG, but the video/undecodable fallback is the raw
    // Hydrus thumbnail, which can be PNG.
    bool isPng = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    return Microsoft.AspNetCore.Http.Results.File(bytes, isPng ? "image/png" : "image/jpeg");
});

// Serve a file's Hydrus thumbnail by file id for the Browse tab's grid.
app.MapGet("/img/browse/{fileId:long}", async (long fileId, HttpContext ctx) =>
{
    byte[]? bytes = await HApp.hydrusApi.GetThumbnailBytesAsync(fileId.ToString());

    if (bytes is null || bytes.Length == 0)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    // Hydrus thumbnails are PNG or JPEG regardless of the source file type.
    bool isPng = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    // A file id always means the same file, so scrolling back costs nothing.
    ctx.Response.Headers.CacheControl = "private, max-age=86400";

    return Microsoft.AspNetCore.Http.Results.File(bytes, isPng ? "image/png" : "image/jpeg");
});

// Stream a file's FULL bytes for the Browse tab's viewer.
// ?download saves it instead, under a proper file name.
app.MapGet("/file/browse/{fileId:long}", (long fileId, BrowseService browse, HttpContext ctx) =>
{
    if (ctx.Request.Query.ContainsKey("download"))
    {
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileId}{browse.FindItem(fileId.ToString())?.Ext}\"";
    }

    return ProxyHydrusFileAsync(fileId.ToString(), ctx);
});

// Media for the archive/delete filter and the Browse viewer. Still images larger than
// FilterPreviewMaxEdge are served as a downscaled JPEG (a phone on Wi-Fi loads a 2048px
// JPEG far faster than a 30 MB PNG), cacheable so a preload of the next one is reused.
// Everything else — animations, small images, files that aren't loaded — streams the
// original.
app.MapGet("/img/filter/{fileId:long}", (long fileId, FilterService filter, HttpContext ctx) =>
    PreviewAsync(fileId.ToString(), filter.FindItem(fileId.ToString()), ctx));

app.MapGet("/img/view/{fileId:long}", (long fileId, BrowseService browse, HttpContext ctx) =>
    PreviewAsync(fileId.ToString(), browse.FindItem(fileId.ToString()), ctx));

app.MapRazorComponents<Nanako.Web.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();

static async Task<IResult> PreviewAsync(string id, BrowseService.BrowseItem? item, HttpContext ctx)
{
    int edge = Options.Default.FilterPreviewMaxEdge;

    if (item is not null && edge > 0 && FilterService.CanPreview(item) && (item.Width > edge || item.Height > edge))
    {
        byte[]? full = await HApp.hydrusApi.GetFileBytesAsync(id);

        if (full is { Length: > 0 })
        {
            try
            {
                byte[] preview = ImageTools.DownscaleToJpeg(full, Math.Max(edge, 256), 85, FilterService.PreviewBackground);
                ctx.Response.Headers.CacheControl = "private, max-age=3600";

                return Microsoft.AspNetCore.Http.Results.File(preview, "image/jpeg");
            }
            catch
            {
                // Undecodable after all — fall through to the original file.
            }
        }
    }

    return await ProxyHydrusFileAsync(id, ctx);
}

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

// Stream a Hydrus file straight through, passing Range requests on (no buffering)
// so large videos play and seek. Shared by the Browse viewer and the filter.
static async Task<IResult> ProxyHydrusFileAsync(string fileId, HttpContext ctx)
{
    HttpResponseMessage? upstream = await HApp.hydrusApi.GetFileResponseAsync(fileId, ctx.Request.Headers.Range.ToString());

    if (upstream is null)
    {
        return Microsoft.AspNetCore.Http.Results.NotFound();
    }

    ctx.Response.RegisterForDispose(upstream);
    ctx.Response.StatusCode = (int)upstream.StatusCode;
    ctx.Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

    if (upstream.Content.Headers.ContentLength is long len)
    {
        ctx.Response.ContentLength = len;
    }

    if (upstream.Content.Headers.ContentRange is not null)
    {
        ctx.Response.Headers.ContentRange = upstream.Content.Headers.ContentRange.ToString();
    }

    ctx.Response.Headers.AcceptRanges = "bytes";

    if (upstream.IsSuccessStatusCode)
    {
        ctx.Response.Headers.CacheControl = "private, max-age=3600";
    }

    await upstream.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);

    return Microsoft.AspNetCore.Http.Results.Empty;
}
