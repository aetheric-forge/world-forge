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

    Task Event(string tag, string contains, string attribute, EventArgs args, int index = 0)
    {
        var tree = GetCurrentRenderTreeFrames(root);
        var candidates = new List<string>();
        for (int i = 0; i < tree.Count; i++)
        {
            var frame = tree.Array[i];
            if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != tag) continue;
            var children = tree.Array.Skip(i + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
            var text = string.Concat(children.Where(f => f.FrameType == RenderTreeFrameType.Text).Select(f => f.TextContent));
            candidates.Add(text);
            if (!text.Contains(contains) || index-- > 0) continue;
            var handler = children.First(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == attribute);
            return DispatchEventAsync(handler.AttributeEventHandlerId, null, args);
        }
        throw new InvalidOperationException($"Missing {tag} {contains} among {string.Join(", ", candidates)}");
    }

    Task Click(string text) => Event("button", text, "onclick", new MouseEventArgs());
    Task Type(string text, int index = 0, string handler = "onchange") =>
        Event("input", "", handler, new ChangeEventArgs { Value = text }, index);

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
        await Type("Who works there?");
        await Click("Ask this question");
        await Click("Change state");
        await Event("select", "", "onchange", new ChangeEventArgs { Value = "Resolved" });
        await Type("The miller");
        await Type("Agreed by contributors", 1);
        await Click("Record decision");
    });
}
