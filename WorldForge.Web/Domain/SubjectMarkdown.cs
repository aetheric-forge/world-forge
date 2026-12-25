using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace WorldForge.Web.Domain;

public static class SubjectMarkdown
{
    static readonly MarkdownPipeline Pipeline = BuildPipeline();

    static MarkdownPipeline BuildPipeline()
    {
        var builder = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables();
        builder.InlineParsers.Insert(0, new WikiLinkParser());
        return builder.Build();
    }

    public static string Render(string text, string worldId, bool preview = false)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            // Keep images in the attachment gallery and never load remote media.
            if (link.IsImage) link.Url = "#";
            else if (!WebAddress(link.Url)) link.Url = SubjectUrl(link.Url, worldId);
            link.IsImage = false;
        }
        foreach (var link in document.Descendants<AutolinkInline>())
            if (!link.IsEmail && !WebAddress(link.Url)) link.Url = "#";
        if (preview)
        {
            foreach (var link in document.Descendants<Inline>().Where(i => i is LinkInline or AutolinkInline))
            {
                link.GetAttributes().AddProperty("target", "_blank");
                link.GetAttributes().AddProperty("rel", "noopener noreferrer");
            }
        }
        return document.ToHtml(Pipeline);
    }

    static bool WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    static string SubjectUrl(string? target, string worldId)
    {
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith('/') || target.IndexOfAny([':', '#', '?', '\\']) >= 0)
            return "#";
        var name = Uri.UnescapeDataString(target[(target.LastIndexOf('/') + 1)..]).Trim();
        if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        return name.Length is > 0 and <= 120 ? $"/world-forge/worlds/{Uri.EscapeDataString(worldId)}?subject=" + Uri.EscapeDataString(name) : "#";
    }

    sealed class WikiLinkParser : InlineParser
    {
        public WikiLinkParser() => OpeningCharacters = ['['];

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (slice.PeekCharExtra(1) != '[') return false;
            var body = slice.Text.AsSpan(slice.Start + 2, slice.End - slice.Start - 1);
            var end = body.IndexOfAny("[]\n\r");
            if (end <= 0 || !body[end..].StartsWith("]]")) return false;
            var parts = body[..end].ToString().Split('|', 2, StringSplitOptions.TrimEntries);
            var target = parts[0];
            if (target.Length == 0 || target.Contains(':')) return false;
            var label = parts.Length == 2 ? parts[1] : target[(target.LastIndexOf('/') + 1)..];
            var link = new LinkInline { Url = target, IsClosed = true };
            link.AppendChild(new LiteralInline(label));
            processor.Inline = link;
            slice.Start += end + 4;
            return true;
        }
    }
}
