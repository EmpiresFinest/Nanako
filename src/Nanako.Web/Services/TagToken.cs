namespace Nanako.Web.Services;

/// <summary>
/// Finds the one tag being typed inside a longer list, and swaps it for another. Entries
/// are separated by commas or new lines; in a search query an entry can also be negated
/// ("-tag") or hold alternatives ("a OR b"), and only the tag itself counts.
/// </summary>
public readonly record struct TagToken(int Start, int End)
{
    private const string Or = " OR ";
    private static readonly char[] Separators = { ',', '\n' };

    public static TagToken At(string text, int caret, bool isQuery)
    {
        caret = Math.Clamp(caret, 0, text.Length);

        int start = text.LastIndexOfAny(Separators, Math.Max(caret - 1, 0), caret) + 1;
        int next = text.IndexOfAny(Separators, caret);
        int end = next < 0 ? text.Length : next;

        if (isQuery)
        {
            int before = text[start..caret].LastIndexOf(Or, StringComparison.Ordinal);
            int after = text[caret..end].IndexOf(Or, StringComparison.Ordinal);

            end = after < 0 ? end : caret + after;
            start = before < 0 ? start : start + before + Or.Length;
        }

        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        if (isQuery && start < end && text[start] == '-')
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return new TagToken(start, end);
    }

    public string Of(string text) => text[this.Start..this.End];

    /// <summary>The text with this tag replaced, and where the caret belongs afterwards.</summary>
    public (string Text, int Caret) Replace(string text, string tag)
    {
        string before = text[..this.Start];
        string after = text[this.End..];

        if (before.EndsWith(','))
        {
            before += " ";
        }

        // At the end of the list, leave ", " ready for the next tag.
        if (string.IsNullOrWhiteSpace(after))
        {
            after = ", ";
            return (before + tag + after, before.Length + tag.Length + after.Length);
        }

        return (before + tag + after, before.Length + tag.Length);
    }
}
