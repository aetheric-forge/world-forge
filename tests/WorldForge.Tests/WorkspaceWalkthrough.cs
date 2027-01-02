using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using WorldForge.Web.Pages;

#pragma warning disable BL0006 // Test harness dispatches real Blazor events without a browser.
internal sealed class WorkspaceWalkthrough(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
{
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
    protected override void HandleException(Exception exception) => throw new InvalidOperationException("Render failed", exception);
    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    int root;

    IEnumerable<RenderTreeFrame[]> Elements(int component, string tag)
    {
        var tree = GetCurrentRenderTreeFrames(component);
        for (int i = 0; i < tree.Count; i++)
        {
            var frame = tree.Array[i];
            if (frame.FrameType == RenderTreeFrameType.Component)
            {
                foreach (var element in Elements(frame.ComponentId, tag)) yield return element;
                i += frame.ComponentSubtreeLength - 1;
            }
            else if (frame.FrameType == RenderTreeFrameType.Element && frame.ElementName == tag)
                yield return tree.Array.Skip(i + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
        }
    }

    Task Event(string tag, string contains, string attribute, EventArgs args, int index = 0)
    {
        var candidates = new List<string>();
        foreach (var children in Elements(root, tag))
        {
            var text = string.Concat(children.Where(f => f.FrameType == RenderTreeFrameType.Text).Select(f => f.TextContent));
            candidates.Add(text);
            if (!text.Contains(contains) || index-- > 0) continue;
            var handler = children.First(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == attribute);
            return DispatchEventAsync(handler.AttributeEventHandlerId, null, args, waitForQuiescence: true);
        }
        throw new InvalidOperationException($"Missing {tag} {contains} among {string.Join(", ", candidates)}");
    }

    Task Click(string text) => Event("button", text, "onclick", new MouseEventArgs());
    Task Type(string text, int index = 0, string handler = "onchange") =>
        Event("input", "", handler, new ChangeEventArgs { Value = text }, index);

    public Task Investigate(string world) => Dispatcher.InvokeAsync(async () =>
    {
        root = AssignRootComponentId(InstantiateComponent(typeof(CreativeWorkspace)));
        await RenderRootComponentAsync(root, ParameterView.FromDictionary(new Dictionary<string, object?> { ["WorldId"] = world }));
        await Type("Witness", handler: "oninput");
        await Click("Witness");
        await Click("Gloamford");
        await Click("Change state");
        await Event("select", "", "onchange", new ChangeEventArgs { Value = "Resolved" });
        await Type("Heard at dusk");
        await Type("Witness interview", 1);
        await Click("Record decision");
        await Click("Resolved");
        await Click("Calendars");
        await Click("Dusk interview");
    });

    public Task Run(string world) => Dispatcher.InvokeAsync(async () =>
    {
        root = AssignRootComponentId(InstantiateComponent(typeof(CreativeWorkspace)));
        await RenderRootComponentAsync(root, ParameterView.FromDictionary(new Dictionary<string, object?> { ["WorldId"] = world }));
        await Click("Gloamford");
        await Click("+ Connect");
        await Type("owns");
        await Type("owned by", 2);
        await Click("Save relationship type");
        await Type("Blackwater Mill", 3, "oninput");
        await Click("Blackwater Mill");
        await Click("Blackwater Mill");
        await Click("Gloamford");
        await Click("Ask a question");
        await Type("Temporary question?");
        await Click("Ask this question");
        await Click("Delete question");
        await Click("Cancel");
        await Click("Delete question");
        await Click("Confirm deletion");
        await Click("Ask a question");
        await Type("Who?");
        await Click("Ask this question");
        await Click("Edit question");
        await Type("Who works there?");
        await Click("Save question");
        await Click("Change state");
        await Event("select", "", "onchange", new ChangeEventArgs { Value = "Resolved" });
        await Type("The miller");
        await Type("Agreed by contributors", 1);
        await Click("Record decision");
    });
}
