using WorldForge.Web.Domain;
using WorldForge.Web.Workspaces;

namespace WorldForge.Web.Persistence;

public sealed partial class GenesisWorkspace : ICreativeWorkspaceFactory
{
    public ICreativeWorkspace ForGenesis(string worldId)
    {
        if (!WorldGrant.ValidWorld(worldId)) throw new ArgumentException("Invalid world identifier.", nameof(worldId));
        return new GenesisEditor(this, worldId);
    }

    // Keep only the target. The underlying service resolves the caller and current
    // grants on every operation, including after a long-lived Blazor circuit resumes.
    sealed class GenesisEditor(GenesisWorkspace store, string world) : ICreativeWorkspace
    {
        T Local<T>(T entry) where T : Entry => entry.WorldId == world
            ? entry : throw new ArgumentException("This entry belongs to another workspace.");

        public Task<Atlas> Read() => store.Read(world);
        public Task<SubjectImage[]> Images(Subject subject) => store.Images(world, Local(subject));
        public Task SaveSubject(string id, int revision, string name, string summary, string[] labels,
            string? details = null, SubjectImage[]? images = null) =>
            store.SaveSubject(world, id, revision, name, summary, labels, details, images);
        public Task DeleteSubject(string id, int revision) => store.DeleteSubject(world, id, revision);

        public Task Define(string forward, string inverse, bool symmetric, Definition? original = null) =>
            store.Define(world, forward, inverse, symmetric, original == null ? null : Local(original));
        public Task Connect(string operation, string from, string definition, bool inverse, string target, string? newName) =>
            store.Connect(world, operation, from, definition, inverse, target, newName);
        public Task EditConnection(Connection edge, string from, string target, string definition, bool inverse) =>
            store.EditConnection(world, Local(edge), from, target, definition, inverse);
        public Task Disconnect(Connection edge) => store.Disconnect(world, Local(edge));

        public Task Ask(string operation, string text, string[] ids) => store.Ask(world, operation, text, ids);
        public Task EditQuestion(string id, int revision, string text, string[] ids) =>
            store.EditQuestion(world, id, revision, text, ids);
        public Task DeleteQuestion(string id, int revision) => store.DeleteQuestion(world, id, revision);
        public Task Decide(string id, int revision, QuestionState state, string answer, string reason) =>
            store.Decide(world, id, revision, state, answer, reason);
    }
}
