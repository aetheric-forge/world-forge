using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using Xunit;

public partial class GenesisTests
{
    [MongoFact]
    public async Task BaselineSurvivesEditsAndMigrationWithoutDependingOnLiveRecords()
    {
        await using var f = new Editing(37027);
        await f.Seed(withSubject: false);
        var world = f.WorldId;
        var catalogue = new MongoWorldCatalogue(f.Db);
        var editor = new GenesisWorkspace(f.Db, FixturePermissions.Access(catalogue, world,
            f.Actor.PrincipalId, () => true), TimeProvider.System).ForGenesis(world);
        var image = new byte[5 * 1024 * 1024];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(image, 0);
        image[^1] = 42;
        await editor.SaveSubject(f.Id, 0, "Bell", "", ["Artefact"], "[[Town]]", [new("bell.png", image)]);
        var town = Genesis.Id();
        await editor.SaveSubject(town, 0, "Town", "", []);
        var deleted = Genesis.Id();
        await editor.SaveSubject(deleted, 0, "Earlier draft", "", []);
        await editor.DeleteSubject(deleted, 1);
        await editor.Define("in", "contains", false);
        var definition = Assert.Single((await editor.Read()).Definitions);
        await editor.Connect(Genesis.Id(), f.Id, definition.Id, false, town, null);
        var question = Genesis.Id();
        await editor.Ask(question, "When?", [f.Id]);
        await editor.Decide(question, 1, QuestionState.Resolved, "Dusk", "Interview");
        var calendar = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), name = "Cycle",
            description = "", definition = JsonSerializer.Serialize(Cycle) }, name: "create-calendar"));
        var rule = new EventRule(new(1,1,1), null, "once", null, null, null, [f.Id]);
        TargetOf(await f.Run(new { world, calendar, operationId = Guid.NewGuid(), name = "Interview",
            summary = "", details = "", rule = JsonSerializer.Serialize(rule) }, name: "create-calendar-event"));
        var original = await f.Current();
        await f.Subjects.InsertOneAsync(original with { Id = Genesis.Id(), WorldId = Genesis.Id(), Images = [] });

        var store = new GenesisBaselineStore(f.Db, TimeProvider.System);
        var operation = Guid.NewGuid();
        var pin = await store.Capture(world, operation, "migration");
        Assert.Equal(9, pin.Records);
        Assert.True(pin.Parts > pin.Records);
        await editor.SaveSubject(f.Id, 1, "Changed", "", [], "", []);
        await editor.Disconnect(Assert.Single((await editor.Read()).Links));
        await editor.Decide(question, 2, QuestionState.Open, "", "Correction");
        Assert.Equal(pin, await store.Capture(world, operation, "migration"));
        await Assert.ThrowsAsync<SubmissionConflictException>(() => store.Capture(world, operation, "other"));
        await Assert.ThrowsAsync<SubmissionConflictException>(() => store.Capture(world, Guid.NewGuid(), "migration"));

        await using var copy = new Editing(37027);
        foreach (var name in new[] { GenesisBaselineStore.Headers, GenesisBaselineStore.Parts })
        {
            var rows = await f.Db.GetCollection<BsonDocument>(name).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            await copy.Db.GetCollection<BsonDocument>(name).InsertManyAsync(rows);
        }
        var migrated = new GenesisBaselineStore(copy.Db, TimeProvider.System);
        var snapshot = await migrated.Reopen(pin);
        Assert.All(snapshot, item => Assert.Equal(world, item.Document["WorldId"].AsString));
        var subjects = snapshot.Where(x => x.Collection == "subjects")
            .Select(x => BsonSerializer.Deserialize<Subject>(x.Document)).ToArray();
        var bell = subjects.Single(x => x.Id == f.Id);
        Assert.Equal("Bell", bell.Name);
        Assert.Equal(original.Created, bell.Created);
        Assert.Equal("[[Town]]", bell.Details);
        Assert.Equal(image, Assert.Single(bell.Images).Bytes);
        Assert.Equal(1, bell.CalendarLinks);
        Assert.NotNull(subjects.Single(x => x.Id == deleted).Deleted);
        Assert.Equal(7, snapshot.Select(x => x.Collection).Distinct().Count());
        var saved = BsonSerializer.Deserialize<Question>(snapshot.Single(x => x.Collection == "creativeQuestions").Document);
        Assert.Equal("Dusk", saved.History.Last().Answer);
        await Assert.ThrowsAsync<InvalidDataException>(() => migrated.Reopen(pin with { Revision = 2 }));
        await copy.Db.GetCollection<BsonDocument>(GenesisBaselineStore.Parts).DeleteOneAsync(FilterDefinition<BsonDocument>.Empty);
        await Assert.ThrowsAsync<InvalidDataException>(() => migrated.Reopen(pin));
    }

    [MongoFact]
    public async Task FailedBaselinePublicationRollsBackPartsAndAllowsRetry()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        await f.Db.CreateCollectionAsync(GenesisBaselineStore.Headers, new CreateCollectionOptions<BsonDocument>
            { Validator = new BsonDocument("forcedFailure", true) });
        var store = new GenesisBaselineStore(f.Db, TimeProvider.System);
        var operation = Guid.NewGuid();
        await Assert.ThrowsAsync<MongoWriteException>(() => store.Capture(f.WorldId, operation, "migration"));
        Assert.Equal(0, await f.Db.GetCollection<BsonDocument>(GenesisBaselineStore.Parts)
            .CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        await f.Db.DropCollectionAsync(GenesisBaselineStore.Headers);
        var pin = await store.Capture(f.WorldId, operation, "migration");
        Assert.Single(await store.Reopen(pin));
    }

    [MongoFact]
    public async Task ConcurrentRetriesShareOneBaselineAndRejectAlteredContent()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var store = new GenesisBaselineStore(f.Db, TimeProvider.System);
        var operation = Guid.NewGuid();
        var pins = await Task.WhenAll(store.Capture(f.WorldId, operation, "migration"),
            store.Capture(f.WorldId, operation, "migration"));
        Assert.Equal(pins[0], pins[1]);
        var parts = f.Db.GetCollection<BsonDocument>(GenesisBaselineStore.Parts);
        var part = await parts.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
        var row = BsonSerializer.Deserialize<BsonDocument>(part["Data"].AsByteArray);
        row["Name"] = "Other"; // Same length and valid BSON, different content.
        await parts.UpdateOneAsync(FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("Data", row.ToBson()));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.Reopen(pins[0]));
    }

    [MongoFact]
    public async Task StandaloneDeclinesBaselineWithoutChangingGenesis()
    {
        await using var f = new Editing(37028);
        await f.Seed();
        var store = new GenesisBaselineStore(f.Db, TimeProvider.System);
        await Assert.ThrowsAsync<NotSupportedException>(() => store.Capture(f.WorldId, Guid.NewGuid(), "migration"));
        Assert.Equal("Tower", (await f.Current()).Name);
        Assert.DoesNotContain(GenesisBaselineStore.Headers, await (await f.Db.ListCollectionNamesAsync()).ToListAsync());
    }
}
