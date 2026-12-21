using Newtonsoft.Json.Linq;
using Nanako.Properties;
using Options = Nanako.Properties.Settings;

namespace Nanako.Web.Services;

/// <summary>
/// Renames the old status tags on files already in Hydrus to their nanako: names. Every
/// tag with the old prefix is swapped in place: same files, same tag service, whatever the
/// rest of the tag says. Only LOCAL tag services can be edited. Safe to run again.
/// </summary>
public sealed class TagRenameService
{
    private const int BatchSize = 256;

    public event Action? Changed;

    public string OldPrefix => LegacyNames.OldTagPrefix;
    public string NewPrefix => LegacyNames.NewTagPrefix;

    /// <summary>True until a rename has gone through on an install that predates it.</summary>
    public bool IsPending => Options.Default.TagRenamePending;

    public bool IsRunning { get; private set; }

    /// <summary>Files found by the last check; null before one.</summary>
    public int? Found { get; private set; }

    public string Message { get; private set; } = string.Empty;
    public bool Failed { get; private set; }

    /// <summary>Count the files still carrying an old tag. Writes nothing to Hydrus.</summary>
    public Task CheckAsync() => this.RunAsync(async () =>
    {
        JArray? ids = await FindAsync();

        if (ids is null)
        {
            this.Fail("Could not search Hydrus. " + App.hydrusApi.LastErrorMessage);
            return;
        }

        this.Found = ids.Count;

        if (ids.Count == 0)
        {
            this.Finish($"No files in Hydrus carry a {this.OldPrefix} tag.");
        }
    });

    /// <summary>Swap the old tags for the new ones on every file that has any.</summary>
    public Task RenameAsync() => this.RunAsync(async () =>
    {
        JArray? ids = await FindAsync();
        HashSet<string> localKeys = await App.hydrusApi.GetLocalTagServiceKeysAsync();

        if (ids is null || localKeys.Count == 0)
        {
            this.Fail("Could not read files and tag services from Hydrus. " + App.hydrusApi.LastErrorMessage);
            return;
        }

        int seen = 0, renamed = 0;

        foreach (JToken[] chunk in ids.Chunk(BatchSize))
        {
            JArray? files = await App.hydrusApi.GetFilesMetadata(new JArray(chunk));

            if (files is null)
            {
                this.Fail($"Stopped after {renamed} files: Hydrus did not return the next batch. Run it again to continue.");
                return;
            }

            var changed = new HashSet<string>();

            // Files that share a service and tag go in one request.
            foreach (var group in OldTags(files, localKeys).GroupBy(t => (t.Service, t.Tag)))
            {
                List<string> hashes = group.Select(t => t.Hash).ToList();

                if (!await App.hydrusApi.ReplaceTagAsync(hashes, group.Key.Service, group.Key.Tag, LegacyNames.RenameTags(group.Key.Tag)))
                {
                    this.Fail($"Stopped after {renamed} files: Hydrus refused a change. The API key needs the \"edit file tags\" permission. Run it again to continue.");
                    return;
                }

                changed.UnionWith(hashes);
            }

            seen += chunk.Length;
            renamed += changed.Count;
            this.Message = $"{seen} of {ids.Count} files…";
            this.Changed?.Invoke();
        }

        int left = (await FindAsync())?.Count ?? 0;
        this.Found = left;
        this.Finish($"Renamed the tags on {renamed} files."
            + (left > 0 ? $" {left} still show an old tag that isn't in a local tag service, so it can't be changed from here." : string.Empty));
    });

    private static Task<JArray> FindAsync() =>
        App.hydrusApi.SearchFiles(new[] { LegacyNames.OldTagPrefix + "*" });

    /// <summary>Each old tag actually stored on a file in a local tag service.</summary>
    private static IEnumerable<(string Service, string Tag, string Hash)> OldTags(JArray files, HashSet<string> localKeys)
    {
        foreach (JObject file in files.OfType<JObject>())
        {
            string? hash = (string?)file["hash"];

            if (string.IsNullOrEmpty(hash) || file["tags"] is not JObject services)
            {
                continue;
            }

            foreach (JProperty service in services.Properties().Where(s => localKeys.Contains(s.Name)))
            {
                foreach (JToken token in service.Value.SelectToken("storage_tags.0") as JArray ?? new JArray())
                {
                    string tag = (string?)token ?? string.Empty;

                    if (tag.StartsWith(LegacyNames.OldTagPrefix, StringComparison.Ordinal))
                    {
                        yield return (service.Name, tag, hash);
                    }
                }
            }
        }
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (this.IsRunning)
        {
            return;
        }

        this.IsRunning = true;
        this.Failed = false;
        this.Message = string.Empty;
        this.Changed?.Invoke();

        try
        {
            App.hydrusApi.ResetUnreachableFlag();
            await work();
        }
        catch (Exception e)
        {
            this.Fail("Unexpected error: " + e.Message);
        }
        finally
        {
            this.IsRunning = false;
            this.Changed?.Invoke();
        }
    }

    private void Fail(string message)
    {
        this.Failed = true;
        this.Message = message.Trim();
    }

    private void Finish(string message)
    {
        this.Message = message;

        if (Options.Default.TagRenamePending)
        {
            Options.Default.TagRenamePending = false;
            Options.Default.Save();
        }
    }
}
