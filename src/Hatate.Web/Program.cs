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
builder.Services.AddSingleton<SearchSession>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<Hatate.Web.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();
