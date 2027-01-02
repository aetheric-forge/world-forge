using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using Xunit;

public partial class GenesisTests
{
    static async Task<GenesisBaseline> CaptureInitial(Editing f)
    {
        await f.Seed();
        return await new GenesisBaselineStore(f.Db, TimeProvider.System).Capture(f.WorldId, Guid.NewGuid(), "migration");
    }

    static CreativeChange ChangeName(Subject subject, string name) =>
        new("subjects", subject.Id, (subject with { Name = name, Revision = subject.Revision + 1 }).ToBsonDocument());

    [MongoFact]
    public async Task CreativePinsPreserveOrderedChangesAndReplayOnlyMatchingRequests()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        var start = CreativeRevisionStream.Start(baseline);
        var stream = new CreativeRevisionStream(f.Db, TimeProvider.System);
        var principal = f.Actor.PrincipalId;
        var participant = f.Actor.ParticipantId;
        var operation = Guid.NewGuid();
        var subject = await f.Current();
        var edited = ChangeName(subject, "Bell tower");
        var label = new Classification(Genesis.Id(), f.WorldId, subject.Created, "request", "Tower");
        var add = new CreativeChange("classifications", label.Id, label.ToBsonDocument());
        var second = await stream.Append(start, operation, principal, participant, [add, edited]);
        Assert.Equal(2, second.Number);
        var third = await stream.Append(second, Guid.NewGuid(), principal, participant,
            [new CreativeChange("classifications", label.Id, null)]);
        Assert.Equal(3, third.Number);
        Assert.Equal(second, await stream.Append(start, operation, principal, participant, [add, edited]));
        await Assert.ThrowsAsync<SubmissionConflictException>(() => stream.Append(start, operation, principal, participant, [edited, add]));
        await Assert.ThrowsAsync<SubmissionConflictException>(() => stream.Append(start, operation, principal, Guid.NewGuid(), [add, edited]));
        await Assert.ThrowsAsync<SubmissionConflictException>(() => stream.Append(second, operation, principal, participant, [add, edited]));
        await Assert.ThrowsAsync<CreativeRevisionConflictException>(() => stream.Append(start, Guid.NewGuid(), principal, participant, [add]));
        Assert.Empty(await stream.Read(baseline, start));
        var saved = Assert.Single(await stream.Read(baseline, second));
        Assert.Equal(operation.ToString("D"), saved.Operation);
        Assert.Equal(principal.ToString("N"), saved.Principal);
        Assert.Equal(participant.ToString("N"), saved.Participant);
        Assert.Equal(new[] { add, edited }, saved.Changes);
        var history = await new CreativeRevisionStream(f.Db, TimeProvider.System).Read(baseline, third);
        Assert.Equal(2, history.Count);
        Assert.Null(Assert.Single(history[1].Changes).After);
        Assert.Equal("Tower", (await f.Current()).Name);
        await Assert.ThrowsAsync<InvalidDataException>(() => stream.Read(baseline, third with { Digest = "different" }));
        await Assert.ThrowsAsync<InvalidDataException>(() => stream.Read(baseline, third with { Number = 4 }));
    }

    [MongoFact]
    public async Task OnlyOneCreativeWriterCanAdvanceAnExpectedRevision()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        var start = CreativeRevisionStream.Start(baseline);
        var stream = new CreativeRevisionStream(f.Db, TimeProvider.System);
        var subject = await f.Current();
        async Task<CreativeRevision?> Try(string title, Guid operation)
        {
            try { return await stream.Append(start, operation, f.Actor.PrincipalId, f.Actor.ParticipantId,
                [ChangeName(subject, title)]); }
            catch (CreativeRevisionConflictException) { return null; }
        }
        var race = await Task.WhenAll(Try("East", Guid.NewGuid()), Try("West", Guid.NewGuid()));
        var winner = Assert.Single(race.OfType<CreativeRevision>());
        Assert.Single(await stream.Read(baseline, winner));
        var operation = Guid.NewGuid();
        Task<CreativeRevision> Repeat() => stream.Append(winner, operation, f.Actor.PrincipalId,
            f.Actor.ParticipantId, [ChangeName(subject, "North")]);
        var pins = await Task.WhenAll(Repeat(), Repeat());
        Assert.Equal(pins[0], pins[1]);
        Assert.Equal(2, (await stream.Read(baseline, pins[0])).Count);
    }

    [MongoFact]
    public async Task StreamRejectsUnknownBaselinesAndForeignChanges()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        var stream = new CreativeRevisionStream(f.Db, TimeProvider.System);
        var start = CreativeRevisionStream.Start(baseline);
        var subject = await f.Current();
        var change = ChangeName(subject, "New");
        Task<CreativeRevision> Append(CreativeRevision pin, params CreativeChange[] changes) =>
            stream.Append(pin, Guid.NewGuid(), f.Actor.PrincipalId, f.Actor.ParticipantId, changes);
        await Assert.ThrowsAsync<ArgumentException>(() => Append(start));
        await Assert.ThrowsAsync<ArgumentException>(() => Append(start, change with { Collection = "worldGrants" }));
        await Assert.ThrowsAsync<ArgumentException>(() => Append(start, change with { Target = Genesis.Id() }));
        await Assert.ThrowsAsync<ArgumentException>(() => Append(start, ChangeName(subject with { WorldId = Genesis.Id() }, "New")));
        await Assert.ThrowsAsync<CreativeRevisionConflictException>(() => Append(start with { Digest = "wrong" }, change));
        var world = Genesis.Id();
        await Assert.ThrowsAsync<InvalidDataException>(() => Append(start with { World = world },
            ChangeName(subject with { WorldId = world }, "New")));
        Assert.Equal(2, (await Append(start, change)).Number);
    }

    [MongoFact]
    public async Task AbortingAnEnlistedWriterLeavesNeitherProjectionNorRevision()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        var stream = new CreativeRevisionStream(f.Db, TimeProvider.System);
        await stream.Initialize();
        var start = CreativeRevisionStream.Start(baseline);
        var operation = Guid.NewGuid();
        var change = ChangeName(await f.Current(), "Proposed");
        using var session = await f.Db.Client.StartSessionAsync();
        session.StartTransaction(new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority));
        await f.Subjects.UpdateOneAsync(session, x => x.Id == f.Id,
            Builders<Subject>.Update.Set(x => x.Name, "Proposed").Inc(x => x.Revision, 1));
        var provisional = await stream.AppendInTransaction(session, start, operation, f.Actor.PrincipalId,
            f.Actor.ParticipantId, [change], default);
        await session.AbortTransactionAsync();
        Assert.Equal("Tower", (await f.Current()).Name);
        await Assert.ThrowsAsync<InvalidDataException>(() => stream.Read(baseline, provisional));
        var committed = await stream.Append(start, operation, f.Actor.PrincipalId, f.Actor.ParticipantId, [change]);
        Assert.Equal(2, committed.Number);
        Assert.Single(await stream.Read(baseline, committed));
    }

    [MongoFact]
    public async Task FailedFragmentRollsBackCommitAndDamagedContentCannotBeReplayed()
    {
        await using var f = new Editing(37027);
        var baseline = await CaptureInitial(f);
        var stream = new CreativeRevisionStream(f.Db, TimeProvider.System);
        var start = CreativeRevisionStream.Start(baseline);
        var operation = Guid.NewGuid();
        var subject = await f.Current();
        var image = new byte[5 * 1024 * 1024];
        image[^1] = 99;
        var change = ChangeName(subject with { Images = [new SubjectImage("image", image)] }, "Archive");
        Task<CreativeRevision> Append() => stream.Append(start, operation, f.Actor.PrincipalId, f.Actor.ParticipantId, [change]);
        await f.Db.CreateCollectionAsync(CreativeRevisionStream.Fragments, new CreateCollectionOptions<BsonDocument>
            { Validator = new BsonDocument("forcedFailure", true) });
        await Assert.ThrowsAsync<MongoWriteException>(Append);
        var all = FilterDefinition<BsonDocument>.Empty;
        Assert.Equal(0, await f.Db.GetCollection<BsonDocument>(CreativeRevisionStream.Commits).CountDocumentsAsync(all));
        await f.Db.DropCollectionAsync(CreativeRevisionStream.Fragments);
        var pin = await Append();
        var entry = Assert.Single(await stream.Read(baseline, pin));
        Assert.Equal(change, Assert.Single(entry.Changes));
        var fragments = f.Db.GetCollection<BsonDocument>(CreativeRevisionStream.Fragments);
        Assert.Equal(2, await fragments.CountDocumentsAsync(all));
        await fragments.DeleteOneAsync(all);
        await Assert.ThrowsAsync<InvalidDataException>(() => stream.Read(baseline, pin));
    }
}
