using WorldForge.Web.Domain;
using Xunit;

public class MarkdownTests
{
    [Fact]
    public void TablesSupportSubjectLinksAndAlignment()
    {
        var html = SubjectMarkdown.Render("""
            | Subject | Count |
            | --- | ---: |
            | [[Ord]] | 3 |
            | [Church](Religions/Four%20Lords.md) | 2 |
            """, "world");
        Assert.Contains("<table>", html);
        Assert.Contains("<td", html);
        Assert.Contains("right", html);
        Assert.Contains("href=\"/world-forge/worlds/world?subject=Ord\"", html);
        Assert.Contains("?subject=Four%20Lords", html);
    }

    [Fact]
    public void PreviewPreservesAliasesCodeAndWebLinks()
    {
        var html = SubjectMarkdown.Render("[[Religions/Saint Orin|Orin]] `[[Ord]]` [web](https://example.com/)", "world", preview: true);
        Assert.Contains("?subject=Saint%20Orin", html);
        Assert.Contains(">Orin</a>", html);
        Assert.Contains("<code>[[Ord]]</code>", html);
        Assert.Contains("href=\"https://example.com/\"", html);
        Assert.Contains("target=\"_blank\"", html);
    }
}
