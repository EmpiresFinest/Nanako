namespace Nanako.Web.Services;

/// <summary>Splits a comma- or line-separated search into its entries.</summary>
public static class SearchQuery
{
    /// <summary>Hydrus's own names for filetypes, grouped as the filter picker shows them.</summary>
    public static readonly IReadOnlyList<(string Group, string AnyName, string[] Types)> FileTypes = new[]
    {
        ("Images", "image", new[] { "jpeg", "png", "static gif", "webp", "avif", "jxl", "bitmap", "heic", "heif", "tiff", "svg", "qoi", "icon" }),
        ("Animations", "animation", new[] { "animated gif", "apng", "animated webp", "ugoira" }),
        ("Videos", "video", new[] { "mp4", "webm", "matroska", "quicktime", "avi", "wmv", "flv", "mpeg", "ogv" }),
        ("Audio", "audio", new[] { "mp3", "flac", "ogg", "m4a", "wave", "wma" }),
        ("Documents and archives", "application", new[] { "pdf", "epub", "cbz", "zip", "rar", "7z", "flash" }),
        ("Art projects", "image project file", new[] { "psd", "clip", "krita", "procreate", "sai2", "xcf" }),
    };

    private const string FileTypePrefix = "system:filetype";

    private static readonly HashSet<string> FileTypeNames = new(
        FileTypes.SelectMany(g => g.Types.Append(g.AnyName)).Append("gif"), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The entries, in order and without repeats. Hydrus separates several filetypes with
    /// commas too ("system:filetype is jpeg, png"), so those stay together as one entry.
    /// </summary>
    public static List<string> Split(string? query)
    {
        var entries = new List<string>();

        foreach (string part in (query ?? "").Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entries.Count > 0 && IsFileType(entries[^1]) && IsFileTypeName(part))
            {
                entries[^1] += ", " + part;
            }
            else
            {
                entries.Add(part);
            }
        }

        return entries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsFileType(string entry) => entry.StartsWith(FileTypePrefix, StringComparison.OrdinalIgnoreCase);

    // A mimetype works as well: "system:filetype = image/jpeg, image/png".
    private static bool IsFileTypeName(string part) =>
        FileTypeNames.Contains(part) || part.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || part.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

    public static string FileType(bool isNot, IEnumerable<string> types) =>
        FileTypePrefix + (isNot ? " is not " : " is ") + string.Join(", ", types);

    /// <summary>Read a filetype entry back into its choices, to edit it.</summary>
    public static (bool IsNot, List<string> Types)? ReadFileType(string entry)
    {
        if (!IsFileType(entry))
        {
            return null;
        }

        string rest = entry[FileTypePrefix.Length..].Trim().ToLowerInvariant();

        foreach (var (op, isNot) in new[] { ("is not ", true), ("!=", true), ("is ", false), ("==", false), ("=", false) })
        {
            if (rest.StartsWith(op, StringComparison.Ordinal))
            {
                var types = rest[op.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

                // Something this picker can't show (a mimetype, say) is left to be edited as text.
                return types.Count > 0 && types.All(t => FileTypeNames.Contains(t) && t != "gif") ? (isNot, types) : null;
            }
        }

        return null;
    }
}
