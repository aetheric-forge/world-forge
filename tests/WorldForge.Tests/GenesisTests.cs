using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorldForge.Web.Pages;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using MongoDB.Bson;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using Xunit;
using static WorldForge.Web.Domain.Genesis;

public class GenesisTests
{
    [Fact]
    public void ReservationNeedsReasonsAndResolutionsSurviveReopening()
    {
        var actor = new Credit(Id(), DateTime.UtcNow);
        var q = new Question(Id(), Id(), actor, "", "Who built it?", [], QuestionState.Open, [], 1);
        Assert.Throws<ArgumentException>(() => q.Decide(QuestionState.Reserved, "", " ", actor));
        q = q.Decide(QuestionState.Reserved, "", "Preserve uncertainty", actor);
        Assert.Throws<ArgumentException>(() => q.Decide(QuestionState.Resolved, "Builders", "", actor));
        var reopened = q.Decide(QuestionState.Resolved, "Builders", "New evidence", actor)
            .Decide(QuestionState.Deferred, "", "Revisit later", actor);
        Assert.Equal("Builders", reopened.History[1].Answer);
        Assert.Equal("New evidence", reopened.History[1].Reason);
        Assert.Empty(reopened.History[2].Answer);
        Assert.Throws<ArgumentException>(() => Line("a\nb", 250));
        Assert.Throws<ArgumentException>(() => Line(new string('a', 251), 250));
    }

    [Fact]
    public void SubjectMarkdownFormatsTextWithoutActiveContent()
    {
        var html = SubjectMarkdown.Render("**Vale** <script>alert(1)</script> [bad](javascript:evil) <javascript:evil> ![remote](https://example.com/img)", "world");
        Assert.Contains("<strong>Vale</strong>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("href=\"javascript:", html);
        Assert.DoesNotContain("<img", html);
        Assert.Throws<ArgumentException>(() => new SubjectImage("fake.png", [1, 2, 3]).Format());
    }

    sealed class Auth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity("test"))));
    }

    static async Task<string> Render(IMongoDatabase db, IWorldCatalogue catalogue, string world, Guid? contributor)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKeyedSingleton("WorldForge", db);
        services.AddSingleton(catalogue);
        services.AddSingleton<AuthenticationStateProvider, Auth>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<GenesisWorkspace>();
        if (contributor.HasValue)
            services.AddKeyedScoped<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>(
                "WorldForge.Contribute", (_, _) => (_, target, _) => Task.FromResult(target == world ? contributor : null));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = await renderer.RenderComponentAsync<CreativeWorkspace>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["WorldId"] = world }));
            if (contributor.HasValue)
            {
                await using var walk = new WorkspaceWalkthrough(scope.ServiceProvider, provider.GetRequiredService<ILoggerFactory>());
                await walk.Run(world);
            }
            return result.ToHtmlString();
        });
    }

    sealed class MongoFact : FactAttribute
    {
        public MongoFact()
        {
            if (Environment.GetEnvironmentVariable("GENESIS_TEST_MONGO") != "1")
                Skip = "Requires disposable MongoDB fixtures on loopback ports 37027 and 37028.";
        }
    }

    [MongoFact]
    public async Task ReplicaSet() => await Exercise(37027, true);
    [MongoFact]
    public async Task Standalone() => await Exercise(37028, false);

    static async Task Exercise(int port, bool transactional)
    {
        using var client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=4000");
        var db = client.GetDatabase("test_genesis_" + Id());
        try
        {
            var catalogue = new MongoWorldCatalogue(db);
            var world = World.Found("Village", "Premise", "user", "scheme", DateTimeOffset.UtcNow);
            await catalogue.AddAsync(world);
            var w = world.Id;
            var principal = Guid.NewGuid();
            var allowed = true;
            var service = new GenesisWorkspace(db, catalogue, new Auth(), TimeProvider.System,
                NullLogger<GenesisWorkspace>.Instance, (_, target, _) =>
                    Task.FromResult<Guid?>(allowed && target == w ? principal : null));
            await db.CreateCollectionAsync("relationships", new CreateCollectionOptions<BsonDocument>
            {
                Validator = new BsonDocument("forceFailure", true)
            });
            var start = Id();
            await service.SaveSubject(w, start, 0, "Gloamford", "", ["Village", "Settlement"]);
            await service.Define(w, "contains", "inside", false);
            var duplicate = Id();
            await service.SaveSubject(w, duplicate, 0, "Gloamford", "", []);
            await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteSubject(w, duplicate, 2));
            await service.DeleteSubject(w, duplicate, 1);
            Assert.Equal(start, Assert.Single((await service.Read(w)).Subjects).Id);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Ask(w, Id(), "Deleted?", [duplicate]));
            var kind = Assert.Single((await service.Read(w)).Definitions).Id;
            var operation = Id();
            Task Attempt() => service.Connect(w, operation, start, kind, false, "", "Mill");
            await Assert.ThrowsAnyAsync<MongoException>(Attempt);
            Assert.Equal(transactional ? 1 : 2, (await service.Read(w)).Subjects.Count);
            await db.RunCommandAsync<BsonDocument>(new BsonDocument { { "collMod", "relationships" },
                { "validator", new BsonDocument() } });
            await Attempt();
            await Attempt();
            var atlas = await service.Read(w);
            Assert.Equal(2, atlas.Classes.Count);
            Assert.Equal(2, atlas.Subjects.Count);
            Assert.Equal(operation, Assert.Single(atlas.Links).To);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Connect(w, Id(), operation, kind, true, start, null));
            await service.Define(w, "friends", "", true);
            await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteSubject(w, start, 1));
            var friendship = (await service.Read(w)).Definitions.Single(d => d.Symmetric).Id;
            await service.Connect(w, Id(), start, friendship, false, operation, null);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Connect(w, Id(), operation, friendship, false, start, null));
            await service.Ask(w, Id(), "Who?", [start, operation]);
            var q = Assert.Single((await service.Read(w)).Questions);
            await service.Decide(w, q.Id, 1, QuestionState.Resolved, "Mara", "Agreed");
            await Assert.ThrowsAsync<ArgumentException>(() => service.Decide(w, q.Id, 1, QuestionState.Open, "", ""));
            await service.SaveSubject(w, operation, 1, "Old Mill", "Riverside", []);
            await Assert.ThrowsAsync<ArgumentException>(() => service.SaveSubject(w, operation, 1, "Stale", "", []));
            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => service.SaveSubject(w, Id(), 0, "Mill", "", [])));
            atlas = await service.Read(w);
            Assert.Equal(2, atlas.Subjects.Count(s => s.Name == "Mill"));
            Assert.Equal("Mara", atlas.Questions.Single().History.Last().Answer);
            Assert.Contains(operation, atlas.Questions.Single().Subjects);
            var foreign = Id();
            await db.GetCollection<Subject>("subjects").InsertOneAsync(atlas.Subjects.First() with { WorldId = Id(), Id = foreign });
            await Assert.ThrowsAsync<ArgumentException>(() => service.Ask(w, Id(), "Who?", [foreign]));
            await Assert.ThrowsAsync<ArgumentException>(() => service.Connect(w, Id(), start, kind, false, foreign, null));
            var reader = await Render(db, catalogue, w, null);
            Assert.Contains("Old Mill", reader);
            Assert.DoesNotContain("New subject", reader);
            var writer = await Render(db, catalogue, w, principal);
            Assert.Contains("New subject", writer);
            Assert.Contains("Ask a question", writer);
            var resolved = (await service.Read(w)).Questions.Single(item => item.Text == "Who works there?");
            Assert.Equal("The miller", resolved.History.Last().Answer);
            Assert.Equal("Agreed by contributors", resolved.History.Last().Reason);
            var rev = resolved.Revision;
            await Assert.ThrowsAsync<ArgumentException>(() => service.EditQuestion(w, resolved.Id, rev, "Who?", [foreign]));
            await service.EditQuestion(w, resolved.Id, rev, " Who runs it? ", [start, start]);
            var edited = (await service.Read(w)).Questions.Single(item => item.Id == resolved.Id);
            Assert.Equal("Who runs it?", edited.Text);
            Assert.Equal(start, Assert.Single(edited.Subjects));
            Assert.Equal(resolved.State, edited.State);
            Assert.Equal(resolved.History, edited.History);
            await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteQuestion(w, resolved.Id, rev));
            await Assert.ThrowsAsync<ArgumentException>(() => service.EditQuestion(w, resolved.Id, rev, "Old?", []));
            await service.DeleteQuestion(w, resolved.Id, edited.Revision);
            Assert.DoesNotContain((await service.Read(w)).Questions, item => item.Id == resolved.Id);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Decide(w, resolved.Id, edited.Revision + 1, QuestionState.Open, "", ""));
            var saved = (await service.Read(w)).Subjects.Single(s => s.Id == operation);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
            await Assert.ThrowsAsync<ArgumentException>(() => service.SaveSubject(w, operation, saved.Revision,
                saved.Name, "a\nb\nc\nd", []));
            await service.SaveSubject(w, operation, saved.Revision, saved.Name, "a\r\nb\nc", [], "**Mill**",
                [new("a.png", png), new("b.png", png)]);
            var rich = (await service.Read(w)).Subjects.Single(s => s.Id == operation);
            Assert.Equal("a\nb\nc", rich.Summary);
            Assert.Equal("**Mill**", rich.Details);
            Assert.Empty(rich.Images);
            var images = await service.Images(w, rich);
            Assert.Equal(2, images.Length);
            Assert.Equal(png, images[1].Bytes);
            await service.SaveSubject(w, operation, rich.Revision, rich.Name, rich.Summary, [], images: []);
            Assert.Empty(await service.Images(w, (await service.Read(w)).Subjects.Single(s => s.Id == operation)));

            var original = atlas.Definitions.Single(d => d.Id == kind);
            await service.Define(w, "includes", "part of", false, original);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Define(w, "stale", "edit", false, original));
            await service.Define(w, "contains", "inside", false);
            var updated = await service.Read(w);
            Assert.Equal("part of", updated.Definitions.Single(d => d.Id == kind).Inverse);
            Assert.NotEqual(kind, updated.Definitions.Single(d => d.Forward == "contains").Id);
            var edge = updated.Links.Single(e => e.DefinitionId == kind);
            await Assert.ThrowsAsync<ArgumentException>(() => service.EditConnection(w, edge, start, operation, friendship, true));
            await service.EditConnection(w, edge, operation, start, kind, false);
            await Assert.ThrowsAsync<ArgumentException>(() => service.Disconnect(w, edge));
            var reversed = (await service.Read(w)).Links.Single(e => e.Id == edge.Id);
            Assert.Equal(operation, reversed.From);
            await service.Disconnect(w, reversed);
            Assert.DoesNotContain((await service.Read(w)).Links, e => e.Id == edge.Id);
            allowed = false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.EditQuestion(w, q.Id, 2, "Why?", []));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DeleteQuestion(w, q.Id, 2));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.Disconnect(w, reversed));
            Assert.False((await service.Read(w)).Editable);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.Ask(w, Id(), "Why?", []));
        }
        finally { await client.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName); }
    }
}
