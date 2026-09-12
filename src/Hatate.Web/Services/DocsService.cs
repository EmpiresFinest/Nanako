using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Hatate.Web.Services;

/// <summary>
/// The in-app Help. Pages are the repo's docs/*.md files, embedded into the assembly at build
/// time (see Hatate.Web.csproj) and rendered once with Markdig — so the same files read correctly
/// on GitHub and inside the app. Links between pages (other.md#section) are rewritten to the
/// app's /help routes, and headings get GitHub-style ids so #anchors work in both places.
/// </summary>
public sealed class DocsService
{
    public sealed record Heading(int Level, string Id, string Text);

    public sealed class DocPage
    {
        public string Slug { get; init; } = "";
        public string Title { get; init; } = "";
        public string Html { get; init; } = "";
        public string PlainText { get; init; } = "";
        public IReadOnlyList<Heading> Headings { get; init; } = Array.Empty<Heading>();
    }

    private const string ResourcePrefix = "docs/";

    // Sidebar order; any page not listed is appended alphabetically.
    private static readonly string[] PageOrder =
    {
        "index", "getting-started", "dashboard", "monitor", "browse", "archive-delete",
        "ai-tagging", "ai-vision", "tags-and-services", "settings", "troubleshooting",
    };

    private readonly Lazy<IReadOnlyList<DocPage>> pages = new(Load);

    public IReadOnlyList<DocPage> Pages => this.pages.Value;

    public DocPage? Find(string? slug)
    {
        string wanted = string.IsNullOrWhiteSpace(slug) ? "index" : slug.Trim();

        return this.Pages.FirstOrDefault(p => string.Equals(p.Slug, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Pages containing every word of the query, best match first, each with a text snippet.</summary>
    public List<(DocPage Page, string Snippet)> Search(string? query)
    {
        string[] terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (terms.Length == 0)
        {
            return new List<(DocPage, string)>();
        }

        var hits = new List<(DocPage Page, string Snippet, int Score)>();

        foreach (DocPage page in this.Pages)
        {
            string text = page.Title + "\n" + page.PlainText;

            if (!terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            int score = terms.Sum(t => Occurrences(text, t))
                + (terms.Any(t => page.Title.Contains(t, StringComparison.OrdinalIgnoreCase)) ? 25 : 0);

            hits.Add((page, Snippet(page.PlainText, terms[0]), score));
        }

        return hits.OrderByDescending(h => h.Score).Select(h => (h.Page, h.Snippet)).ToList();
    }

    private static IReadOnlyList<DocPage> Load()
    {
        // Registered before the advanced extensions so the GitHub id style wins.
        MarkdownPipeline pipeline = new MarkdownPipelineBuilder()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
            .UseAdvancedExtensions()
            .Build();

        var assembly = typeof(DocsService).Assembly;
        var list = new List<DocPage>();

        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using Stream? stream = assembly.GetManifestResourceStream(name);

            if (stream is null)
            {
                continue;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            string slug = Path.GetFileNameWithoutExtension(name.Substring(ResourcePrefix.Length)).ToLowerInvariant();

            list.Add(Render(slug, reader.ReadToEnd(), pipeline));
        }

        return list
            .OrderBy(p =>
            {
                int position = Array.IndexOf(PageOrder, p.Slug);
                return position < 0 ? int.MaxValue : position;
            })
            .ThenBy(p => p.Slug, StringComparer.Ordinal)
            .ToList();
    }

    private static DocPage Render(string slug, string markdown, MarkdownPipeline pipeline)
    {
        MarkdownDocument document = Markdown.Parse(markdown, pipeline);
        string title = slug;
        bool haveTitle = false;
        var headings = new List<Heading>();

        foreach (HeadingBlock heading in document.Descendants<HeadingBlock>())
        {
            string text = InlineText(heading.Inline);

            if (heading.Level == 1 && !haveTitle)
            {
                title = text;
                haveTitle = true;
            }
            else if (heading.Level is 2 or 3)
            {
                headings.Add(new Heading(heading.Level, heading.GetAttributes().Id ?? "", text));
            }
        }

        foreach (LinkInline link in document.Descendants<LinkInline>())
        {
            if (link.IsImage || string.IsNullOrEmpty(link.Url))
            {
                continue;
            }

            if (link.Url.Contains("://", StringComparison.Ordinal))
            {
                // External links open in a new tab so the app stays put.
                link.GetAttributes().AddPropertyIfNotExist("target", "_blank");
                link.GetAttributes().AddPropertyIfNotExist("rel", "noopener noreferrer");
            }
            else
            {
                link.Url = RewriteLink(slug, link.Url);
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();

        return new DocPage
        {
            Slug = slug,
            Title = title,
            Html = writer.ToString(),
            PlainText = Markdown.ToPlainText(markdown, pipeline),
            Headings = headings,
        };
    }

    /// <summary>other.md#part → help/other#part and #part → help/{current}#part; anything else is left alone.</summary>
    private static string RewriteLink(string currentSlug, string url)
    {
        if (url.StartsWith('#'))
        {
            return "help/" + currentSlug + url;
        }

        int hash = url.IndexOf('#');
        string path = hash >= 0 ? url[..hash] : url;
        string fragment = hash >= 0 ? url[hash..] : "";

        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        string target = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();

        return "help/" + (target == "readme" ? "index" : target) + fragment;
    }

    private static string InlineText(ContainerInline? inline)
    {
        if (inline is null)
        {
            return "";
        }

        var text = new StringBuilder();

        foreach (Inline child in inline.Descendants<Inline>())
        {
            switch (child)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case LineBreakInline:
                    text.Append(' ');
                    break;
            }
        }

        return text.ToString().Trim();
    }

    private static int Occurrences(string text, string term)
    {
        int count = 0;

        for (int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
        {
            count++;
        }

        return count;
    }

    private static string Snippet(string text, string term)
    {
        int at = Math.Max(0, text.IndexOf(term, StringComparison.OrdinalIgnoreCase));
        int start = Math.Max(0, at - 60);
        int end = Math.Min(text.Length, at + term.Length + 90);
        string snippet = Regex.Replace(text[start..end], @"\s+", " ").Trim();

        return (start > 0 ? "…" : "") + snippet + (end < text.Length ? "…" : "");
    }
}
