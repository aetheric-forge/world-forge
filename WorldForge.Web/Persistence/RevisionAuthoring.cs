using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

// Created only by the offline cutover, with writers drained. Capturing a rehearsal
// baseline alone must never change the behaviour of an existing world.
internal sealed record CreativeHead(string Id, CreativeRevision Pin);

internal sealed class RevisionAuthoring(IMongoDatabase db, TimeProvider clock)
{
    // The immutable activation is retained independently of the mutable projection head.
    readonly IMongoCollection<CreativeHead> activations = db.GetCollection<CreativeHead>("creativeActivations");
    readonly IMongoCollection<CreativeHead> heads = db.GetCollection<CreativeHead>("creativeHeads");
    readonly CreativeRevisionStream stream = new(db, clock);

    internal async Task Activate(GenesisBaseline baseline, CancellationToken ct = default)
    {
        var rows = await new GenesisBaselineStore(db, clock).Reopen(baseline, ct);
        var pin = CreativeRevisionStream.Start(baseline);
        if (await Head(baseline.Id, ct) == pin) return;
        await stream.Initialize(ct);
        using var session = await db.Client.StartSessionAsync(cancellationToken: ct);
        await session.WithTransactionAsync(async (s, token) =>
        {
            var world = baseline.Id;
            var current = await db.GetCollection<World>("worlds").Find(s, x => x.Id == world).FirstOrDefaultAsync(token);
            if (current?.Phase != WorldPhase.Genesis) throw new InvalidOperationException("Genesis world unavailable.");
            if (await heads.Find(s, x => x.Id == world).AnyAsync(token) ||
                await db.GetCollection<BsonDocument>(CreativeRevisionStream.Commits)
                    .Find(s, new BsonDocument("World", world)).AnyAsync(token))
                throw new InvalidOperationException("Workspace already has revision history.");
            // Compare even empty source collections. Refuse a stale rehearsal snapshot.
            var index = 0;
            foreach (var name in GenesisBaselineStore.Collections)
            {
                using var cursor = await db.GetCollection<BsonDocument>(name)
                    .Find(s, new BsonDocument("WorldId", world)).Sort(new BsonDocument("_id", 1)).ToCursorAsync(token);
                await cursor.ForEachAsync(row =>
                {
                    if (index >= rows.Count || rows[index].Collection != name || !rows[index].Document.Equals(row))
                        throw new InvalidDataException("Genesis differs from the captured baseline.");
                    index++;
                }, token);
            }
            if (index != rows.Count) throw new InvalidDataException("Missing Genesis records.");
            await activations.InsertOneAsync(s, new CreativeHead(world, pin), cancellationToken: token);
            await heads.InsertOneAsync(s, new CreativeHead(world, pin), cancellationToken: token);
            return true;
        }, new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority), ct);
    }

    internal async Task<CreativeRevision?> Head(string world, CancellationToken ct = default)
    {
        var head = await heads.WithReadPreference(ReadPreference.Primary).Find(x => x.Id == world).FirstOrDefaultAsync(ct);
        if (head != null) return head.Pin ?? throw new InvalidDataException("Invalid workspace head.");
        if (await activations.WithReadPreference(ReadPreference.Primary).Find(x => x.Id == world).AnyAsync(ct))
            throw new InvalidDataException("Missing workspace head. Recover before editing.");
        return null;
    }

    internal async Task Record(IClientSessionHandle session, string world, Credit actor, Guid operation,
        WriteSet writes, WorldAccess access, CancellationToken ct)
    {
        if (writes.Count == 0) return;
        var activated = await activations.Find(session, x => x.Id == world).FirstOrDefaultAsync(ct);
        if (activated == null)
        {
            if (await heads.Find(session, h => h.Id == world).AnyAsync(ct))
                throw new InvalidDataException("Missing workspace activation.");
            return;
        }
        // Serialize writers before assigning a successor. MongoDB retries the complete
        // transaction after a head write conflict, including the domain checks.
        var prior = await heads.FindOneAndUpdateAsync(session, h => h.Id == world,
            Builders<CreativeHead>.Update.Inc(h => h.Pin.Number, 1L), cancellationToken: ct);
        if (prior?.Pin == null || prior.Pin.World != world ||
            (prior.Pin.Number == 1 && prior.Pin != activated.Pin))
            throw new InvalidDataException("Missing or invalid workspace head.");
        var changes = new List<CreativeChange>();
        foreach (var (collection, id, removed) in writes)
        {
            var row = await db.GetCollection<BsonDocument>(collection)
                .Find(session, new BsonDocument { { "_id", id }, { "WorldId", world } }).FirstOrDefaultAsync(ct);
            if ((row == null) != removed) throw new InvalidDataException("Unexpected workspace change.");
            changes.Add(new(collection, id, row));
        }
        var caller = await access.GenesisContributor(world, ct);
        if (caller == null || caller.PrincipalId.ToString("N") != actor.Principal ||
            caller.ParticipantId.ToString("N") != actor.Participant) throw new UnauthorizedAccessException();
        var next = await stream.AppendInTransaction(session, prior.Pin, operation,
            caller.PrincipalId, caller.ParticipantId, changes, ct);
        await heads.ReplaceOneAsync(session, h => h.Id == world, new CreativeHead(world, next), cancellationToken: ct);
    }
}

internal sealed class WriteSet : List<(string Collection, string Id, bool Removed)>
{
    public void Add<T>(IMongoCollection<T> collection, string id, bool removed = false) =>
        Add((collection.CollectionNamespace.CollectionName, id, removed));
}

public sealed partial class GenesisWorkspace
{
    readonly RevisionAuthoring revisions = new(db, clock);

    async Task Edit(string world, Func<IClientSessionHandle, Credit, WriteSet, Task> edit)
    {
        var actor = await Write(world);
        using var session = await db.Client.StartSessionAsync();
        if (await revisions.Head(world) == null)
        {
            await edit(session, actor, new WriteSet());
            return;
        }
        if (transactions != true) throw new InvalidOperationException("Revision tracking requires transactions.");
        var operation = Guid.NewGuid();
        await session.WithTransactionAsync(async (s, token) =>
        {
            var writes = new WriteSet();
            await edit(s, actor, writes);
            await revisions.Record(s, world, actor, operation, writes, access, token);
            return true;
        }, new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority));
    }
}
