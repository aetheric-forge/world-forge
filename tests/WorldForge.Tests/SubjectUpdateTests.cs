using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using WorldForge.Web.Plugin;
using Xunit;

public partial class GenesisTests
{
    sealed class Editing(int port) : IAsyncDisposable
    {
        readonly MongoClient client = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=5000");
        readonly WorldForgeFactory factory = new();
        public readonly QueryActor Actor = new(Guid.NewGuid(), Guid.NewGuid(), "issuer", "agent", null, Guid.NewGuid());
        public readonly string WorldId = Genesis.Id();
        public readonly string Id = Genesis.Id();
        public bool Reader = true, Writer = true;
        public IMongoDatabase Db => client.GetDatabase("test_edit_" + WorldId);
        public IMongoCollection<Subject> Subjects => Db.GetCollection<Subject>("subjects");
        public IMongoCollection<BsonDocument> Receipts => Db.GetCollection<BsonDocument>("operationReceipts");
        public Task<Subject> Current() => Subjects.Find(x => x.Id == Id).SingleAsync();
        public async Task Seed(bool withSubject = true)
        {
            await new MongoWorldCatalogue(Db).AddAsync(World.Found("Island", "Test", "actor", "fixture",
                DateTimeOffset.UtcNow) with { Id = WorldId });
            if (!withSubject) return;
            var credit = new Credit(Actor.PrincipalId.ToString("N"), DateTime.UnixEpoch)
                { Participant = Actor.ParticipantId.ToString("N") };
            await Subjects.InsertOneAsync(new(Id, WorldId, credit, "original", "Tower", "Old", ["b", "a"], 1, credit)
                { Details = "Old details", Images = [new("image", [1, 2])] });
        }

        ServiceProvider Services(QueryActor actor) => new ServiceCollection()
            .AddSingleton<IWorldCatalogue>(new MongoWorldCatalogue(Db))
            .AddSingleton<IWorldPermissions>(new FixturePermissions(actor.ParticipantId, () => new(Reader, []), () => Writer))
            .AddKeyedSingleton<IMongoDatabase>("WorldForge", Db).AddSingleton(TimeProvider.System).BuildServiceProvider();

        public async Task<object> Run(object input, QueryActor? caller = null, string name = "update-subject")
        {
            var actor = (caller ?? Actor) with { Correlation = Guid.NewGuid() };
            using var sp = Services(actor);
            var command = factory.Commands.Single(c => c.Contract.Definition.Name == name);
            var request = new CapabilityRequest(actor, "world-forge", "world-forge." + name, OperationKind.Command,
                command.Contract.Permission, JsonSerializer.SerializeToElement(input));
            return await command.ExecuteAsync(sp, request, default);
        }

        public async Task<JsonElement> Read(string id, string name = "subject", object? input = null)
        {
            using var sp = Services(Actor);
            var query = factory.Queries.Single(c => c.Contract.Definition.Name == name);
            var request = new CapabilityRequest(Actor, "world-forge", "world-forge." + name, OperationKind.Query,
                query.Contract.Permission, JsonSerializer.SerializeToElement(input ?? new { world = WorldId, id }));
            return JsonSerializer.SerializeToElement(await query.ReadAsync(sp, request, default));
        }

        public async ValueTask DisposeAsync()
        {
            await client.DropDatabaseAsync(Db.DatabaseNamespace.DatabaseName);
            client.Dispose();
        }
    }

    static void Error(string code, object value) => Assert.Equal(code, Assert.IsType<ApplicationFailure>(value).Code);
    static int RevisionOf(object value) => JsonSerializer.SerializeToElement(value).GetProperty("revision").GetInt32();

    [MongoFact]
    public async Task PatchesPreserveCreditContentAndCreationRetries()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var id = f.Id;
        var original = await f.Current();
        const string markdown = "# Tower\n\n  * Signal  \n";
        var edit = new { world, id, operationId = Guid.NewGuid(), expectedRevision = 1, details = markdown };
        Assert.Equal(1, (await f.Read(id)).GetProperty("revision").GetInt32());
        var receipt = await f.Run(edit);
        Assert.Equal(2, RevisionOf(receipt));
        var audit = await f.Receipts.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
        Assert.Equal("details", Assert.Single(audit["Fields"].AsBsonArray).AsString);
        Assert.Equal(1, audit["PreviousRevision"].AsInt32);
        Assert.Equal(2, audit["Revision"].AsInt32);
        var read = await f.Read(id);
        Assert.Equal(markdown, read.GetProperty("details").GetString());
        Assert.True(read.GetProperty("createdByCaller").GetBoolean());
        var saved = await f.Current();
        Assert.Equal(original.Created, saved.Created);
        Assert.Equal(original.Name, saved.Name);
        Assert.Equal(original.Summary, saved.Summary);
        Assert.Equal(original.Request, saved.Request);
        Assert.Equal(original.Classes, saved.Classes);
        Assert.Equal(original.Images[0].Bytes, saved.Images[0].Bytes);
        Assert.Equal(original.Created.Participant, saved.Updated.Participant);
        Assert.Equal(original.Created.Principal, saved.Updated.Principal);
        var noop = new { world, id, operationId = Guid.NewGuid(), expectedRevision = 2, name = " Tower " };
        var same = await Task.WhenAll(f.Run(noop), f.Run(noop));
        Assert.Equal(same[0], same[1]);
        Assert.Equal(2, RevisionOf(same[0]));
        Assert.Equal(saved.Updated, (await f.Current()).Updated);
        Assert.Equal(3, RevisionOf(await f.Run(new { world, id, operationId = Guid.NewGuid(),
            expectedRevision = 2, details = "", summary = "", name = "Beacon" })));
        var cleared = await f.Current();
        Assert.Equal("", cleared.Details);
        Assert.Equal("", cleared.Summary);
        Assert.Equal("Beacon", cleared.Name);
        Assert.Equal(receipt, await f.Run(edit));
        Assert.Equal(same[0], await f.Run(noop));
        Error("OperationConflict", await f.Run(edit with { details = "changed" }));
        Error("OperationConflict", await f.Run(new { world, id, edit.operationId, edit.expectedRevision, edit.details, summary = "" }));
        Error("RevisionConflict", await f.Run(noop with { operationId = Guid.NewGuid() }));
        Assert.Equal(3, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));

        var create = new { world, operationId = Guid.NewGuid(), name = "Village" };
        var created = await f.Run(create, name: "create-subject");
        var other = JsonSerializer.SerializeToElement(created).GetProperty("id").GetString()!;
        Assert.Equal(2, RevisionOf(await f.Run(new { world, id = other, operationId = Guid.NewGuid(),
            expectedRevision = 1, summary = "Port" })));
        Assert.Equal(created, await f.Run(create, name: "create-subject"));
        Assert.Equal("Port", (await f.Read(other)).GetProperty("summary").GetString());
    }

    [MongoFact]
    public async Task ReplaySurvivesDeletionButRequiresCurrentAuthority()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var edit = new { world = f.WorldId, id = f.Id, operationId = Guid.NewGuid(), expectedRevision = 1, name = "Pier" };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit, f.Actor with { PrincipalId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit, f.Actor with { ParticipantId = Guid.NewGuid() }));
        var receipt = await f.Run(edit);
        Assert.Equal(2, RevisionOf(receipt));
        await f.Subjects.UpdateOneAsync(x => x.Id == f.Id, Builders<Subject>.Update.Set(x => x.Deleted, (await f.Current()).Updated));
        Assert.Equal(receipt, await f.Run(edit));
        Error("Unavailable", await f.Run(edit with { operationId = Guid.NewGuid() }));
        await f.Subjects.DeleteOneAsync(x => x.Id == f.Id);
        Assert.Equal(receipt, await f.Run(edit));
        f.Reader = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit));
        f.Reader = true;
        f.Writer = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit));
        f.Writer = true;
        await f.Db.GetCollection<World>("worlds").UpdateOneAsync(x => x.Id == f.WorldId,
            Builders<World>.Update.Set(x => x.Phase, WorldPhase.Incubation));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit));
    }

    [MongoFact]
    public async Task ConcurrentUpdatesCommitExactlyOnce()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var edit = new { world = f.WorldId, id = f.Id, operationId = Guid.NewGuid(), expectedRevision = 1, name = "Pier" };
        var replay = await Task.WhenAll(f.Run(edit), f.Run(edit));
        Assert.Equal(replay[0], replay[1]);
        Assert.Equal(2, RevisionOf(replay[0]));
        var race = await Task.WhenAll(new[] { "A", "B" }.Select(name =>
            f.Run(edit with { operationId = Guid.NewGuid(), expectedRevision = 2, name = name })));
        Error("RevisionConflict", Assert.Single(race.OfType<ApplicationFailure>()));
        Assert.Equal(3, (await f.Current()).Revision);
        Assert.Equal(2, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task InvalidOrForeignTargetsLeaveNoReceipts()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var id = f.Id;
        var operationId = Guid.NewGuid();
        var edit = new { world, id, operationId, expectedRevision = 1, name = "Pier" };
        foreach (var input in new object[] { edit with { expectedRevision = 0 }, edit with { expectedRevision = -1 },
            edit with { name = "" }, new { world, id, operationId, expectedRevision = 1 },
            new { world, id, operationId, expectedRevision = 1, summary = (string?)null },
            new { world, id, operationId, expectedRevision = 1, name = "x", classes = new[] { "x" } },
            new { world, id, operationId, expectedRevision = 1, summary = "a\nb\nc\nd" },
            new { world, id, operationId, expectedRevision = 1, details = new string('a', 50001) } })
            Error("InvalidInput", await f.Run(input));
        Error("InvalidOperationId", await f.Run(edit with { operationId = Guid.Empty }));
        Error("Unavailable", await f.Run(edit with { id = Genesis.Id() }));
        var other = World.Found("Other", "Test", "actor", "fixture", DateTimeOffset.UtcNow);
        await new MongoWorldCatalogue(f.Db).AddAsync(other);
        Error("Unavailable", await f.Run(edit with { world = other.Id }));
        await f.Subjects.UpdateOneAsync(x => x.Id == id, Builders<Subject>.Update.Unset(x => x.Created.Participant));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit));
        Assert.Equal(1, (await f.Current()).Revision);
        Assert.Equal(0, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task FailedReceiptInsertRollsBackAndStandaloneFailsClosed()
    {
        foreach (var port in new[] { 37027, 37028 })
        {
            await using var f = new Editing(port);
            await f.Seed();
            await f.Db.CreateCollectionAsync("operationReceipts", new CreateCollectionOptions<BsonDocument>
                { Validator = new BsonDocument("forcedFailure", true) });
            var edit = new { world = f.WorldId, id = f.Id, operationId = Guid.NewGuid(), expectedRevision = 1, name = "Pier" };
            if (port == 37027) await Assert.ThrowsAsync<MongoWriteException>(() => f.Run(edit));
            else Error("TransactionsRequired", await f.Run(edit));
            Assert.Equal(1, (await f.Current()).Revision);
            Assert.Equal("Tower", (await f.Current()).Name);
            Assert.Equal(0, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        }
    }
}
