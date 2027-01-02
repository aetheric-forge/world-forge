using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using WorldForge.Web.Workspaces;
using Xunit;

public partial class GenesisTests
{
    [MongoFact]
    public async Task GenesisEditorsKeepIndependentTargetsAndRecheckGrants()
    {
        await using var f = new Editing(37027);
        await f.Seed(withSubject: false);
        var catalogue = new MongoWorldCatalogue(f.Db);
        var other = World.Found("Other", "Separate", "actor", "fixture", DateTimeOffset.UtcNow);
        await catalogue.AddAsync(other);
        var readers = new ReaderScope(true, []);
        var permissions = new FixturePermissions(f.Actor.ParticipantId, () => readers, () => f.Writer);
        var access = new WorldAccess(catalogue, permissions, _ => Task.FromResult(f.Actor));
        ICreativeWorkspaceFactory workspaces = new GenesisWorkspace(f.Db, access, TimeProvider.System);
        Assert.Throws<ArgumentException>(() => workspaces.ForGenesis(""));
        var first = workspaces.ForGenesis(f.WorldId);
        var second = workspaces.ForGenesis(other.Id);
        var local = Genesis.Id();
        var foreign = Genesis.Id();
        await first.SaveSubject(local, 0, "Tower", "", ["Place"]);
        await second.SaveSubject(foreign, 0, "Tower", "", ["Building"]);
        Assert.Equal(local, Assert.Single((await first.Read()).Subjects).Id);
        var remote = Assert.Single((await second.Read()).Subjects);
        Assert.Equal(foreign, remote.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => first.Images(remote));
        await Assert.ThrowsAsync<ArgumentException>(() => first.Ask(Genesis.Id(), "Where?", [foreign]));
        await Assert.ThrowsAsync<SubjectConflictException>(() => first.SaveSubject(foreign, 1, "Moved", "", []));
        Assert.Equal("Tower", Assert.Single((await second.Read()).Subjects).Name);

        f.Writer = false;
        Assert.False((await first.Read()).Editable);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => first.DeleteSubject(local, 1));
        readers = new ReaderScope(false, [f.WorldId]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => second.Read());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => second.Images(remote));
        Assert.Single((await first.Read()).Subjects);
    }

    [MongoFact]
    public async Task EditorOpensExistingGenesisWithoutRewritingContentOrHistory()
    {
        await using var f = new Editing(37028);
        await f.Seed(withSubject: false);
        var world = f.WorldId;
        var access = FixturePermissions.Access(new MongoWorldCatalogue(f.Db), world, f.Actor.PrincipalId, () => true);
        var genesis = new GenesisWorkspace(f.Db, access, TimeProvider.System);
        var id = Genesis.Id();
        var question = Genesis.Id();
        var photo = new SubjectImage("view.png", [137, 80, 78, 71, 13, 10, 26, 10]);
        await genesis.SaveSubject(world, id, 0, "Mill", "By the river", ["Landmark"], "[[Gloamford]]", [photo]);
        await genesis.Ask(world, question, "Who works here?", [id]);
        await genesis.Decide(world, question, 1, QuestionState.Resolved, "The miller", "Interview");
        var before = await genesis.Read(world);

        var editor = genesis.ForGenesis(world);
        var atlas = await editor.Read();
        var mill = Assert.Single(atlas.Subjects);
        Assert.Equal(id, mill.Id);
        Assert.Equal(before.Subjects.Single().Created, mill.Created);
        Assert.Equal("[[Gloamford]]", mill.Details);
        Assert.Equal(Assert.Single(atlas.Classes).Id, Assert.Single(mill.Classes));
        Assert.Equal(photo.Bytes, Assert.Single(await editor.Images(mill)).Bytes);
        Assert.Equal(before.Questions.Single().History, Assert.Single(atlas.Questions).History);
        await editor.Decide(question, 2, QuestionState.Open, "", "New witness");
        await Assert.ThrowsAsync<ArgumentException>(() => editor.Decide(question, 2, QuestionState.Deferred, "", ""));
        var updated = Assert.Single((await genesis.Read(world)).Questions);
        Assert.Equal(3, updated.Revision);
        Assert.Equal("The miller", updated.History[1].Answer);
        Assert.Equal("New witness", updated.History[2].Reason);
    }
}
