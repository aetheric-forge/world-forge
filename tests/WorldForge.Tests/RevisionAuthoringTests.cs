using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using WorldForge.Web.Workspaces;
using Xunit;

public partial class GenesisTests
{
    static ICreativeWorkspace EditorFor(Editing f)
    {
        var access = new WorldAccess(new MongoWorldCatalogue(f.Db),
            new FixturePermissions(f.Actor.ParticipantId, () => new(f.Reader, []), () => f.Writer),
            _ => Task.FromResult(f.Actor));
        return new GenesisWorkspace(f.Db, access, TimeProvider.System).ForGenesis(f.WorldId);
    }

    static async Task<GenesisBaseline> Activate(Editing f)
    {
        await f.Seed(withSubject: false);
        var baseline = await new GenesisBaselineStore(f.Db, TimeProvider.System)
            .Capture(f.WorldId, Guid.NewGuid(), "fixture");
        await new RevisionAuthoring(f.Db, TimeProvider.System).Activate(baseline);
        return baseline;
    }

    static async Task<IReadOnlyList<CreativeEntry>> Recorded(Editing f, GenesisBaseline baseline)
    {
        var pin = await new RevisionAuthoring(f.Db, TimeProvider.System).Head(f.WorldId);
        Assert.NotNull(pin);
        return await new CreativeRevisionStream(f.Db, TimeProvider.System).Read(baseline, pin!);
    }

    // Compare each stored BSON post-image with the projection, including fields hidden by Atlas.
    static async Task AssertProjection(Editing f, GenesisBaseline baseline)
    {
        var rows = (await new GenesisBaselineStore(f.Db, TimeProvider.System).Reopen(baseline))
            .ToDictionary(r => (r.Collection, r.Document["_id"].AsString), r => r.Document);
        foreach (var entry in await Recorded(f, baseline))
        foreach (var change in entry.Changes)
        {
            var key = (change.Collection, change.Target);
            if (change.After == null) Assert.True(rows.Remove(key));
            else rows[key] = change.After;
        }
        foreach (var name in GenesisBaselineStore.Collections)
        {
            var current = await f.Db.GetCollection<BsonDocument>(name).Find(new BsonDocument("WorldId", f.WorldId)).ToListAsync();
            foreach (var row in current)
            {
                Assert.True(rows.Remove((name, row["_id"].AsString), out var recorded));
                Assert.Equal(row, recorded);
            }
        }
        Assert.Empty(rows);
    }

    [MongoFact]
    public async Task BrowserEditsIncludeInlineSubjectsVocabularyAndRemovals()
    {
        await using var f = new Editing(37027);
        var baseline = await Activate(f);
        var editor = EditorFor(f);
        await editor.SaveSubject(f.Id, 0, "Town", "", ["Location"]);
        await editor.SaveSubject(f.Id, 0, "Town", "", ["Location"]);
        await editor.SaveSubject(f.Id, 1, "Town", "Beside the mill", ["Location"], "[[Mill]]");
        await editor.Define("contains", "within", false);
        var kind = Assert.Single((await editor.Read()).Definitions);
        await editor.Define("includes", "part of", false, kind);
        var mill = Genesis.Id();
        await editor.Connect(mill, f.Id, kind.Id, false, "", "Mill");
        await editor.Connect(mill, f.Id, kind.Id, false, "", "Mill");
        var edge = Assert.Single((await editor.Read()).Links);
        await editor.EditConnection(edge, f.Id, mill, kind.Id, true);
        var q = Genesis.Id();
        await editor.Ask(q, "Who?", [mill]);
        await editor.EditQuestion(q, 1, "Who operates it?", [mill]);
        await editor.Decide(q, 2, QuestionState.Resolved, "The miller", "");
        await AssertProjection(f, baseline);
        await editor.DeleteQuestion(q, 3);
        await editor.Disconnect(Assert.Single((await editor.Read()).Links));
        await editor.DeleteSubject(mill, 1);
        var log = await Recorded(f, baseline);
        Assert.Equal(12, log.Count);
        Assert.Equal(new[] { "classifications", "subjects" }, log[0].Changes.Select(c => c.Collection));
        Assert.Equal(new[] { "subjects", "relationships" }, log[4].Changes.Select(c => c.Collection));
        Assert.Null(Assert.Single(log[^2].Changes).After);
        Assert.True(Assert.Single(log[^1].Changes).After!.Contains("Deleted"));
        Assert.All(log, e => Assert.Equal(f.Actor.ParticipantId.ToString("N"), e.Participant));
        await AssertProjection(f, baseline);
    }

    [MongoFact]
    public async Task CampusReceiptsNoOpsAndCalendarSideEffectsShareRevisionBoundaries()
    {
        await using var f = new Editing(37027);
        var baseline = await Activate(f);
        var world = f.WorldId;
        var create = new { world, operationId = Guid.NewGuid(), name = "Witness" };
        var id = TargetOf(await f.Run(create, name: "create-subject"));
        var town = TargetOf(await f.Run(create with { operationId = Guid.NewGuid(), name = "Town" }, name: "create-subject"));
        var edit = new { world, operationId = Guid.NewGuid(), id, expectedRevision = 1, summary = "At dusk" };
        Assert.Equal(2, RevisionOf(await f.Run(edit)));
        Assert.Equal(2, RevisionOf(await f.Run(edit)));
        Assert.Equal(2, RevisionOf(await f.Run(edit with { expectedRevision = 2, operationId = Guid.NewGuid() })));
        Error("RevisionConflict", await f.Run(edit with { operationId = Guid.NewGuid() }));
        var label = new { world, id, operationId = Guid.NewGuid(), expectedRevision = 2, name = "Person" };
        Assert.Equal(3, RevisionOf(await f.Run(label, name: "assign-classification")));
        Assert.Equal(3, RevisionOf(await f.Run(label with { operationId = Guid.NewGuid(), expectedRevision = 3 }, name: "assign-classification")));
        var kind = new { world, operationId = Guid.NewGuid(), forward = "at", inverse = "site of", symmetric = false };
        var definition = TargetOf(await f.Run(kind, name: "define-relationship"));
        Assert.Equal(definition, TargetOf(await f.Run(kind with { operationId = Guid.NewGuid() }, name: "define-relationship")));
        TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), definition, from = id, to = town, inverse = false },
            name: "connect-subjects"));
        var question = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), text = "When?", subjects = new[] { id } },
            name: "ask-question"));
        Assert.Equal(2, RevisionOf(await f.Run(new { world, id = question, operationId = Guid.NewGuid(),
            expectedRevision = 1, state = "Resolved", answer = "Dusk" }, name: "decide-question")));
        var calendar = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), name = "Time", description = "",
            definition = JsonSerializer.Serialize(Cycle) }, name: "create-calendar"));
        var rule = new EventRule(new(1,1,1), null, "once", null, null, null, [id]);
        var add = new { world, calendar, operationId = Guid.NewGuid(), name = "Interview", summary = "",
            details = "", rule = JsonSerializer.Serialize(rule) };
        var eventId = TargetOf(await f.Run(add, name: "create-calendar-event"));
        Assert.Equal(eventId, TargetOf(await f.Run(add, name: "create-calendar-event")));
        Assert.Equal(2, RevisionOf(await f.Run(new { world, calendar, operationId = Guid.NewGuid(), id = eventId,
            expectedRevision = 1, add.name, add.summary, add.details, rule = JsonSerializer.Serialize(rule with { Subjects = [town] }) },
            name: "update-calendar-event")));
        var log = await Recorded(f, baseline);
        Assert.Equal(11, log.Count);
        Assert.Equal(new[] { "calendars", "subjects", "subjects", "calendarEvents" }, log[^1].Changes.Select(c => c.Collection));
        await AssertProjection(f, baseline);
    }

    [MongoFact]
    public async Task StaleRehearsalCannotEnableTracking()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        await EditorFor(f).SaveSubject(f.Id, 1, "Changed", "", []);
        var revisions = new RevisionAuthoring(f.Db, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidDataException>(() => revisions.Activate(baseline));
        Assert.Null(await revisions.Head(f.WorldId));
        Assert.Equal("Changed", (await f.Current()).Name);
    }

    [MongoFact]
    public async Task FailedRevisionRollsBackBrowserAndCampusChangesAndReceipt()
    {
        await using var f = new Editing(37027);
        var baseline = await Activate(f);
        var editor = EditorFor(f);
        await f.Db.CreateCollectionAsync(CreativeRevisionStream.Fragments, new CreateCollectionOptions<BsonDocument>
            { Validator = new BsonDocument("forceFailure", true) });
        await Assert.ThrowsAsync<MongoWriteException>(() => editor.SaveSubject(f.Id, 0, "Mill", "", ["Place"]));
        var ask = new { world = f.WorldId, operationId = Guid.NewGuid(), text = "When?", subjects = Array.Empty<string>() };
        await Assert.ThrowsAsync<MongoWriteException>(() => f.Run(ask, name: "ask-question"));
        Assert.Empty(await Recorded(f, baseline));
        Assert.Equal(0, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        await AssertProjection(f, baseline);
        await f.Db.DropCollectionAsync(CreativeRevisionStream.Fragments);
        Assert.Equal(1, RevisionOf(await f.Run(ask, name: "ask-question")));
        Assert.Single(await Recorded(f, baseline));
    }

    [MongoFact]
    public async Task ConcurrentBrowserAndCampusWritersPreserveBothChangesAndOneReceipt()
    {
        await using var f = new Editing(37027);
        var baseline = await Activate(f);
        var editor = EditorFor(f);
        var ask = new { world = f.WorldId, operationId = Guid.NewGuid(), text = "Who?", subjects = Array.Empty<string>() };
        var first = f.Run(ask, name: "ask-question");
        var retry = f.Run(ask, name: "ask-question");
        await Task.WhenAll(first, retry, editor.SaveSubject(f.Id, 0, "Town", "", []));
        Assert.Equal(TargetOf(await first), TargetOf(await retry));
        var history = await Recorded(f, baseline);
        Assert.Equal(new long[] { 2, 3 }, history.Select(entry => entry.Revision.Number));
        Assert.Equal(1, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        await AssertProjection(f, baseline);
    }

    [MongoFact]
    public async Task MissingHeadBlocksEditsOnBothPaths()
    {
        await using var f = new Editing(37027);
        await Activate(f);
        await f.Db.DropCollectionAsync("creativeHeads");
        await Assert.ThrowsAsync<InvalidDataException>(() => EditorFor(f).SaveSubject(f.Id, 0, "Town", "", []));
        var ask = new { world = f.WorldId, operationId = Guid.NewGuid(), text = "Where?", subjects = Array.Empty<string>() };
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Run(ask, name: "ask-question"));
        Assert.Empty((await EditorFor(f).Read()).Questions);
        Assert.Empty((await EditorFor(f).Read()).Subjects);
        Assert.Equal(0, await f.Receipts.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task ContributorRevokedDuringAnEditCannotCommit()
    {
        await using var f = new Editing(37027);
        var baseline = await Activate(f);
        int checks = 0;
        var permissions = new FixturePermissions(f.Actor.ParticipantId, () => new(true, []), () => ++checks == 1);
        var access = new WorldAccess(new MongoWorldCatalogue(f.Db), permissions, _ => Task.FromResult(f.Actor));
        var editor = new GenesisWorkspace(f.Db, access, TimeProvider.System).ForGenesis(f.WorldId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => editor.SaveSubject(f.Id, 0, "Town", "", ["Place"]));
        Assert.Empty(await Recorded(f, baseline));
        await AssertProjection(f, baseline);
    }
}
