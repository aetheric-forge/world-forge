using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace WorldForge.Web.Domain;

public static class SubjectMarkdown
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().Build();

    public static string Render(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            // Keep images in the attachment gallery and never load remote media.
            if (link.IsImage || !WebAddress(link.Url)) link.Url = "#";
            link.IsImage = false;
        }
        foreach (var link in document.Descendants<AutolinkInline>())
            if (!link.IsEmail && !WebAddress(link.Url)) link.Url = "#";
        return document.ToHtml(Pipeline);
    }

    static bool WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}
