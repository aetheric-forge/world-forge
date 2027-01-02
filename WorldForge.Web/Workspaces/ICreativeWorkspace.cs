using WorldForge.Web.Domain;

namespace WorldForge.Web.Workspaces;

/// <summary>One editor's target. Binding selects content, never grants access.</summary>
public interface ICreativeWorkspace
{
    Task<Atlas> Read();
    Task<SubjectImage[]> Images(Subject subject);
    Task SaveSubject(string id, int revision, string name, string summary, string[] labels,
        string? details = null, SubjectImage[]? images = null);
    Task DeleteSubject(string id, int revision);

    Task Define(string forward, string inverse, bool symmetric, Definition? original = null);
    Task Connect(string operation, string from, string definition, bool inverse, string target, string? newName);
    Task EditConnection(Connection edge, string from, string target, string definition, bool inverse);
    Task Disconnect(Connection edge);

    Task Ask(string operation, string text, string[] ids);
    Task EditQuestion(string id, int revision, string text, string[] ids);
    Task DeleteQuestion(string id, int revision);
    Task Decide(string id, int revision, QuestionState state, string answer, string reason);
}

public interface ICreativeWorkspaceFactory
{
    ICreativeWorkspace ForGenesis(string worldId);
}
