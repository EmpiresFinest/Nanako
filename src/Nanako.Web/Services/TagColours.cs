namespace Nanako.Web.Services;

/// <summary>
/// The colour of a tag by its namespace, as in Hydrus. The colours themselves are in
/// app.css (.ns-*), brightened from Hydrus's defaults to read well on a dark page.
/// </summary>
public static class TagColours
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "character", "creator", "series", "person", "studio", "meta", "system",
    };

    public static string Css(string? tag)
    {
        string text = (tag ?? "").TrimStart('-');
        int colon = text.IndexOf(':');

        if (colon <= 0)
        {
            return "ns-none";
        }

        string ns = text[..colon];
        return Known.Contains(ns) ? "ns-" + ns.ToLowerInvariant() : "ns-other";
    }
}
