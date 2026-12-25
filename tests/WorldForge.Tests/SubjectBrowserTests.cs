using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorldForge.Web.Domain;
using WorldForge.Web.Pages;
using Xunit;

public class SubjectBrowserTests
{
    static Atlas Example()
    {
        var credit = new Credit("author", DateTime.UtcNow);
        Subject Person(string id, string name) => new(id, "world", credit, "", name, "", ["person"], 1, credit);
        return new Atlas(
            [Person("00000001", "Ord"), Person("00000002", "Vale"), Person("00000003", "Ada")],
            [new("person", "world", credit, "", "Person")],
            [new("mentor", "world", credit, "", "mentors", "mentored by", false)],
            [new("a", "world", credit, "", "00000002", "00000001", "mentor"),
             new("b", "world", credit, "", "00000003", "00000001", "mentor"),
             new("c", "world", credit, "", "00000001", "00000002", "mentor")],
            [new("q", "world", credit, "", "Where?", ["00000001", "00000003"], QuestionState.Open, [], 1),
             new("r", "world", credit, "", "When?", ["00000001"], QuestionState.Resolved, [], 1)], false);
    }

    static async Task<string> Render<T>(Dictionary<string, object?> parameters) where T : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    [Fact]
    public async Task FilteredCardIncludesAllConnectionsAndOnlyOpenQuestions()
    {
        var data = Example();
        var html = await Render<SubjectCards>(new() { ["Data"] = data, ["Subjects"] = data.Subjects.Take(1) });
        Assert.Contains("Person", html);
        Assert.Contains("3 connections", html);
        Assert.Contains("1 open question", html);
        Assert.DoesNotContain("Vale", html);
    }

    [Fact]
    public async Task ConnectionsGroupByDirectionAndRespectEditAccess()
    {
        var data = Example();
        var parameters = new Dictionary<string, object?> { ["Data"] = data, ["Current"] = data.Subjects[0] };
        var html = await Render<SubjectConnections>(parameters);
        Assert.Contains("mentored by · 2", html);
        Assert.Contains("mentors · 1", html);
        Assert.True(html.Contains("Ada") && html.IndexOf("Ada", StringComparison.Ordinal) < html.IndexOf("Vale", StringComparison.Ordinal));
        Assert.DoesNotContain("Edit connection", html);
        parameters["Data"] = data with { Editable = true };
        Assert.Contains("Edit connection", await Render<SubjectConnections>(parameters));
    }
}
