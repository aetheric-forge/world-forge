using System.Security.Claims;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using WorldForge.Web.Plugin;
using Xunit;

public sealed class ScopedGenesisTests
{
    sealed class Session : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity("fixture"))));
    }

    sealed class MongoFact : FactAttribute
    {
        public MongoFact()
        {
            if (Environment.GetEnvironmentVariable("WORLD_GRANTS_TEST_MONGO") != "1")
                Skip = "Requires disposable MongoDB on loopback port 37029.";
        }
    }

    // These adapters exercise the existing browser save path separately from Campus updates.
    static GenesisWorkspace Workspace(IServiceProvider sp, CapabilityRequest request) =>
        new(sp.GetRequiredService<IMongoDatabase>(), WorldForgeFactory.Invocation(sp, request), TimeProvider.System);

    static async Task<object> Read(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
    {
        var input = request.Arguments!.Value;
        var subject = await Workspace(sp, request).ReadSubject(input.GetProperty("world").GetString()!,
            input.GetProperty("id").GetString()!, ct);
        return subject == null ? new ApplicationFailure("Unavailable") :
            new Snapshot(subject.Id, subject.Name, subject.Summary, subject.Revision, subject.Updated.Principal);
    }

    sealed record Snapshot(string Id, string Name, string Summary, int Revision, string Principal);

    static async Task<object> Save(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
    {
        var input = request.Arguments!.Value;
        try
        {
            await Workspace(sp, request).SaveSubject(input.GetProperty("world").GetString()!,
                input.GetProperty("id").GetString()!, input.GetProperty("revision").GetInt32(),
                input.GetProperty("name").GetString()!, input.GetProperty("summary").GetString()!,
                input.GetProperty("labels").Deserialize<string[]>()!);
        }
        catch (SubjectConflictException) { return new ApplicationFailure("RevisionConflict", true); }
        return await Read(sp, request, ct);
    }

    [MongoFact]
    public async Task CommandsShareBrowserStateAndRetriesNeverOverwriteEdits()
    {
        using var client = new MongoClient("mongodb://127.0.0.1:37029/?directConnection=true&serverSelectionTimeoutMS=5000");
        var db = client.GetDatabase("test_commands_" + Genesis.Id());
        try
        {
            var worlds = new MongoWorldCatalogue(db);
            var grants = new WorldGrantStore(db, TimeProvider.System);
            var actor = new QueryActor(Guid.NewGuid(), Guid.NewGuid(), "issuer", "agent", null, Guid.NewGuid());
            using var sp = new ServiceCollection().AddSingleton<IWorldCatalogue>(worlds)
                .AddSingleton<IWorldPermissions>(grants).AddKeyedSingleton<IMongoDatabase>("WorldForge", db)
                .AddSingleton(TimeProvider.System).BuildServiceProvider();
            var commands = new WorldForgeFactory().Commands.ToDictionary(c => c.Contract.Definition.Name);
            var issuer = Guid.NewGuid();
            async Task<Guid> Grant(WorldRole role, string? target = null)
            {
                var id = Guid.NewGuid();
                await grants.RecordAsync(new(id, actor.ParticipantId, role, target, "fixture", "test",
                    DateTimeOffset.UtcNow), issuer);
                return id;
            }
            CapabilityRequest Request(string name, object? args = null) => new(actor with { Correlation = Guid.NewGuid() },
                "world-forge", "world-forge." + name, OperationKind.Command, commands[name].Contract.Permission,
                args == null ? null : JsonSerializer.SerializeToElement(args));
            Task<bool> Available(string name) => commands[name].Contract.AuthorizeAsync(sp, Request(name), default);
            Task<object> Run(string name, object args) => commands[name].ExecuteAsync(sp, Request(name, args), default);

            const string found = "found-world", create = "create-subject";
            var input = new { operationId = Guid.NewGuid(), name = "Delta", premise = "An island" };
            await Grant(WorldRole.Reader);
            Assert.False(await Available(found));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(found, input));
            var creator = await Grant(WorldRole.Creator);
            Assert.True(await Available(found));
            var receipts = await Task.WhenAll(Run(found, input), Run(found, input));
            Assert.Equal(receipts[0], receipts[1]);
            var world = Assert.Single(await worlds.ListAsync());
            Assert.Equal(actor.Subject, world.FounderSubject);
            Assert.Equal(actor.Issuer, world.FounderIssuer);
            Assert.Equal("CampusBearer", world.FounderScheme);
            Assert.Equal(actor.PrincipalId.ToString("N"), world.FounderPrincipal);
            Assert.Equal(actor.ParticipantId.ToString("N"), world.FounderParticipant);
            var contribution = new { operationId = Guid.NewGuid(), world = world.Id, name = "Signal Tower" };
            Assert.False(await Available(create));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(create, contribution));
            await grants.RevokeAsync(creator, issuer, "withdraw");
            var writer = await Grant(WorldRole.Contributor, world.Id);
            Assert.False(await Available(found));
            Assert.True(await Available(create));
            Assert.Equal("InvalidOperationId", Assert.IsType<ApplicationFailure>(
                await Run(create, contribution with { operationId = Guid.Empty })).Code);
            Assert.Equal("InvalidInput", Assert.IsType<ApplicationFailure>(
                await Run(create, contribution with { name = " " })).Code);
            var results = await Task.WhenAll(Run(create, contribution), Run(create, contribution));
            Assert.Equal(results[0], results[1]);
            var ui = new GenesisWorkspace(db, FixturePermissions.Access(worlds, world.Id, Guid.NewGuid(), () => true),
                TimeProvider.System);
            var subject = Assert.Single((await ui.Read(world.Id)).Subjects);
            Assert.Equal(actor.PrincipalId.ToString("N"), subject.Created.Principal);
            Assert.Equal(actor.ParticipantId.ToString("N"), subject.Created.Participant);
            Assert.Contains("Signal Tower", await GenesisTests.Render(db, worlds, world.Id, null));
            await ui.SaveSubject(world.Id, subject.Id, 1, "Rebuilt Tower", "Updated", []);
            Assert.Equal(results[0], await Run(create, contribution));
            var updated = Assert.Single((await ui.Read(world.Id)).Subjects);
            Assert.Equal(2, updated.Revision);
            Assert.Equal("Rebuilt Tower", updated.Name);
            Assert.Equal(subject.Created, updated.Created);
            Assert.True(Assert.IsType<ApplicationFailure>(await Run(create, contribution with { name = "New" })).Conflict);
            await grants.RevokeAsync(writer, issuer, "withdraw");
            Assert.False(await Available(create));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(create, contribution));
        }
        finally { await client.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName); }
    }

    [MongoFact]
    public async Task ScopedCatalogueAndBothAdaptersRecheckGrantsAndRecoverFromConcurrentEdit()
    {
        using var client = new MongoClient("mongodb://127.0.0.1:37029/?directConnection=true&serverSelectionTimeoutMS=5000");
        var db = client.GetDatabase("test_scoped_" + Guid.NewGuid().ToString("N"));
        try
        {
            var worlds = new MongoWorldCatalogue(db);
            var grants = new WorldGrantStore(db, TimeProvider.System);
            World New(string name) => World.Found(name, "Private", "founder", "scheme", DateTimeOffset.UtcNow);
            var first = New("First");
            var other = New("Other") with { Phase = WorldPhase.Continuity };
            var hidden = New("Hidden");
            foreach (var item in new[] { first, other, hidden }) await worlds.AddAsync(item);
            var actor = new QueryActor(Guid.NewGuid(), Guid.NewGuid(), "issuer", "subject", null, Guid.NewGuid());
            var active = true;
            using var sp = new ServiceCollection().AddSingleton<IWorldCatalogue>(worlds)
                .AddSingleton<IWorldPermissions>(grants).AddSingleton(db).AddKeyedSingleton<IMongoDatabase>("WorldForge", db)
                .AddSingleton<AuthenticationStateProvider, Session>()
                .AddKeyedSingleton<Func<ClaimsPrincipal, CancellationToken, Task<QueryActor>>>("WorldForge.Caller",
                    (user, _) => active && user.Identity!.IsAuthenticated ? Task.FromResult(actor) : throw new UnauthorizedAccessException())
                .BuildServiceProvider();
            var browser = BrowserAccess.Create(sp);
            var ui = new GenesisWorkspace(db, browser, TimeProvider.System);
            var issuer = Guid.NewGuid();
            async Task<Guid> Grant(WorldRole role, string? target, int days = 0)
            {
                var id = Guid.NewGuid();
                await grants.RecordAsync(new(id, actor.ParticipantId, role, target, "fixture", "test",
                    DateTimeOffset.UtcNow.AddDays(days)), issuer);
                return id;
            }

            var query = Assert.Single(new WorldForgeFactory().Queries, q => q.Contract.Definition.Name == "worlds");
            var discovery = new CapabilityRequest(actor, "world-forge", "world-forge.worlds", OperationKind.Query,
                "WorldForge.Read", null);
            var invocation = discovery with { Arguments = JsonSerializer.SerializeToElement(new { }) };
            var world = first.Id;
            var id = Guid.NewGuid().ToString("N");
            var read = discovery with { Capability = "world-forge.subject", Arguments = JsonSerializer.SerializeToElement(new { world, id }) };
            CapabilityRequest Edit(int revision, string summary) => read with
            {
                Capability = "world-forge.save", Kind = OperationKind.Command, Permission = "WorldForge.Contribute",
                Arguments = JsonSerializer.SerializeToElement(new { world, id, revision, name = "Mill", summary, labels = new[] { "Place" } })
            };
            await Grant(WorldRole.Creator, null);
            await Grant(WorldRole.Reader, hidden.Id, 1);
            var writer = await Grant(WorldRole.Contributor, world);
            Assert.False(await query.Contract.AuthorizeAsync(sp, discovery, default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Save(sp, Edit(0, ""), default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ui.Read(world));
            var reader = await Grant(WorldRole.Reader, world);
            var second = await Grant(WorldRole.Reader, other.Id);
            Assert.True(await query.Contract.AuthorizeAsync(sp, discovery, default));
            Assert.Equal(2, (await browser.ListAsync()).Count);
            Assert.Null(await browser.FindAsync(hidden.Id));
            Assert.Null(await browser.FindAsync("invalid"));
            Assert.Throws<UnauthorizedAccessException>(() => WorldForgeFactory.Invocation(sp, read with { Institution = "other" }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ui.Read(other.Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(sp, read with
                { Arguments = JsonSerializer.SerializeToElement(new { world = hidden.Id, id }) }, default));
            var queries = new WorldForgeFactory().Queries.ToDictionary(q => q.Contract.Definition.Name);
            async Task<JsonElement> Invoke(string name, object input)
            {
                var request = discovery with { Capability = "world-forge." + name,
                    Arguments = JsonSerializer.SerializeToElement(input) };
                return JsonSerializer.SerializeToElement(await queries[name].ReadAsync(sp, request, default));
            }
            foreach (var target in new[] { other.Id, hidden.Id, Genesis.Id(), "invalid" })
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Invoke("world", new { world = target }));
            await grants.RevokeAsync(second, issuer, "withdraw");
            var result = JsonSerializer.SerializeToElement(await query.ReadAsync(sp, invocation, default));
            Assert.Equal(world, Assert.Single(result.EnumerateArray()).GetProperty("id").GetString());
            Assert.DoesNotContain("Private", result.GetRawText());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                browser.FoundAsync("No", "No", TimeProvider.System));
            var saved = Assert.IsType<Snapshot>(await Save(sp, Edit(0, "original"), default));
            Assert.Equal(actor.PrincipalId.ToString("N"), saved.Principal);
            Assert.Equal(1, saved.Revision);
            Assert.Equal(saved, await Save(sp, Edit(0, "original"), default));
            await ui.SaveSubject(world, id, 1, "Mill", "browser", ["Place"], "details", [new("photo.jpg", [255,216,255])]);
            var stale = Assert.IsType<ApplicationFailure>(await Save(sp, Edit(1, "stale"), default));
            Assert.True(stale.Conflict);
            var current = Assert.IsType<Snapshot>(await Read(sp, read, default));
            Assert.Equal("browser", current.Summary);
            var refreshed = Assert.IsType<Snapshot>(await Save(sp, Edit(current.Revision, "reconciled"), default));
            Assert.Equal(3, refreshed.Revision);
            var subject = Assert.Single((await ui.Read(world)).Subjects);
            Assert.Equal("reconciled", subject.Summary);
            Assert.Equal("details", subject.Details);
            Assert.Single(await ui.Images(world, subject));
            var targetId = Genesis.Id();
            await ui.SaveSubject(world, targetId, 0, "River", "", []);
            await ui.Define(world, "beside", "beside", true);
            var type = Assert.Single((await ui.Read(world)).Definitions);
            await ui.Connect(world, Genesis.Id(), id, type.Id, false, targetId, null);
            var question = Genesis.Id();
            await ui.Ask(world, question, "Who built it?", [id]);
            await ui.Decide(world, question, 1, QuestionState.Resolved, "Builders", "Evidence");
            await grants.RevokeAsync(writer, issuer, "withdraw");
            Assert.False((await ui.Read(world)).Editable);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Save(sp, Edit(3, "denied"), default));
            var detail = await Invoke("subject", new { world, id });
            Assert.Equal("details", detail.GetProperty("details").GetString());
            Assert.DoesNotContain("photo", detail.GetRawText());
            Assert.DoesNotContain(actor.PrincipalId.ToString("N"), detail.GetRawText());
            Assert.Equal(detail.GetProperty("classes")[0].GetString(),
                (await Invoke("classifications", new { world }))[0].GetProperty("id").GetString());
            Assert.Equal(type.Id, (await Invoke("relationships", new { world }))[0].GetProperty("definition").GetString());
            Assert.True((await Invoke("relationship-types", new { world }))[0].GetProperty("symmetric").GetBoolean());
            Assert.Equal(question, (await Invoke("questions", new { world }))[0].GetProperty("id").GetString());
            var history = await Invoke("decisions", new { world, id = question, offset = 1 });
            Assert.Equal("Builders", Assert.Single(history.EnumerateArray()).GetProperty("answer").GetString());
            Assert.Equal(0, (await Invoke("subjects", new { world, search = ".*" })).GetArrayLength());
            Assert.Equal(id, (await Invoke("subjects", new { world, search = "RECON" }))[0].GetProperty("id").GetString());
            var rows = Enumerable.Range(0, 26).Select(n => subject with
                { Id = Genesis.Id(), Name = $"Page {n:00}", Images = [] });
            await db.GetCollection<Subject>("subjects").InsertManyAsync(rows);
            Assert.Equal(25, (await Invoke("subjects", new { world, search = "Page" })).GetArrayLength());
            Assert.Equal(1, (await Invoke("subjects", new { world, search = "Page", offset = 25 })).GetArrayLength());
            await grants.RevokeAsync(reader, issuer, "withdraw");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Invoke("subject", new { world, id }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => query.ReadAsync(sp, invocation, default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ui.Images(world, subject));
            await Grant(WorldRole.Reader, null);
            Assert.Equal(3, (await browser.ListAsync()).Count);
            var created = await browser.FoundAsync("New", "Premise", TimeProvider.System);
            var founded = await browser.FindAsync(created);
            Assert.Equal(actor.Subject, founded!.FounderSubject);
            Assert.Equal("OpenIdConnect", founded.FounderScheme);
            Assert.False((await ui.Read(created)).Editable);
            active = false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ui.Read(world));
        }
        finally { await client.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName); }
    }
}
