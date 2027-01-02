using System.Security.Cryptography;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

// A null post-image records a physical removal. Soft deletions retain their complete document.
internal sealed record CreativeChange(string Collection, string Target, BsonDocument? After);
internal sealed record CreativeRevision(string World, long Number, string Digest);
internal sealed record CreativeEntry(CreativeRevision Revision, string Operation, string Principal,
    string Participant, DateTime RecordedUtc, IReadOnlyList<CreativeChange> Changes);
internal sealed class CreativeRevisionConflictException() : InvalidOperationException("Workspace revision changed.");

internal sealed class CreativeRevisionStream(IMongoDatabase db, TimeProvider clock)
{
    internal const string Commits = "creativeCommits";
    internal const string Fragments = "creativeCommitFragments";
    const int ChunkSize = 4 * 1024 * 1024;
    const int MaxDocument = 16 * 1024 * 1024;

    sealed record ChangeRef(string Collection, string Target, int Length, string Digest);
    sealed record Commit(string Id, string World, long Revision, CreativeRevision Previous,
        string Operation, string Principal, string Participant, DateTime RecordedUtc, ChangeRef[] Changes);
    sealed record Fragment(string Id, byte[] Bytes);
    readonly IMongoCollection<Commit> commits = db.GetCollection<Commit>(Commits);
    readonly IMongoCollection<Fragment> fragments = db.GetCollection<Fragment>(Fragments);

    static string Key(string world, long revision) => FormattableString.Invariant($"{world}/{revision}");
    static string Part(string key, int item, int offset) => FormattableString.Invariant($"{key}/{item}/{offset}");
    static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static CreativeRevision Pin(Commit commit) => new(commit.World, commit.Revision, Digest(commit.ToBson()));
    internal static CreativeRevision Start(GenesisBaseline baseline) => new(baseline.Id, 1, Digest(baseline.ToBson()));

    // Run before opening a writer transaction. Mongo's _id enforces one successor per revision.
    internal Task Initialize(CancellationToken ct = default) => commits.Indexes.CreateManyAsync(
        [
            new(Builders<Commit>.IndexKeys.Ascending(c => c.World).Ascending(c => c.Operation),
                new CreateIndexOptions { Unique = true }),
            new(Builders<Commit>.IndexKeys.Ascending(c => c.World).Descending(c => c.Revision),
                new CreateIndexOptions { Unique = true })
        ], cancellationToken: ct);

    internal async Task<CreativeRevision> Append(CreativeRevision previous, Guid operation, Guid principal,
        Guid participant, IReadOnlyList<CreativeChange> changes, CancellationToken ct = default)
    {
        await Initialize(ct);
        using var session = await db.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync((s, token) =>
                AppendInTransaction(s, previous, operation, principal, participant, changes, token),
                new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // A concurrent submission won either the revision or the operation ID.
            var winner = await commits.WithReadPreference(ReadPreference.Primary).WithReadConcern(ReadConcern.Majority)
                .Find(c => c.World == previous.World && c.Operation == operation.ToString("D")).FirstOrDefaultAsync(ct);
            if (winner == null) throw new CreativeRevisionConflictException();
            return Retry(winner, previous, principal, participant, Describe(previous.World, changes).Refs);
        }
    }

    static (ChangeRef[] Refs, byte[][] Bodies) Describe(string world, IReadOnlyList<CreativeChange> changes)
    {
        if (changes.Count == 0) throw new ArgumentException("An empty submission cannot advance a workspace.");
        var refs = new ChangeRef[changes.Count];
        var bodies = new byte[changes.Count][];
        for (int i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (!GenesisBaselineStore.IsSource(change.Collection) || string.IsNullOrWhiteSpace(change.Target) ||
                change.After is { } row && (row.GetValue("WorldId", BsonNull.Value) != world ||
                    row.GetValue("_id", BsonNull.Value) != change.Target))
                throw new ArgumentException("Change must identify a record in this workspace.");
            var bytes = change.After?.ToBson() ?? [];
            if (bytes.Length > MaxDocument) throw new ArgumentException("Record exceeds MongoDB's document limit.");
            bodies[i] = bytes;
            refs[i] = new(change.Collection, change.Target, bytes.Length, Digest(bytes));
        }
        return (refs, bodies);
    }

    static CreativeRevision Retry(Commit saved, CreativeRevision previous, Guid principal, Guid participant, ChangeRef[] changes)
    {
        if (saved.Previous != previous || saved.Principal != principal.ToString("N") ||
            saved.Participant != participant.ToString("N") || !saved.Changes.SequenceEqual(changes))
            throw new SubmissionConflictException();
        return Pin(saved);
    }

    // Revision-aware writers can enlist this in the same transaction as their projection and receipt.
    internal async Task<CreativeRevision> AppendInTransaction(IClientSessionHandle session, CreativeRevision previous,
        Guid operation, Guid principal, Guid participant, IReadOnlyList<CreativeChange> changes, CancellationToken ct)
    {
        if (!session.IsInTransaction) throw new InvalidOperationException("An active writer transaction is required.");
        var world = previous.World;
        if (!WorldGrant.ValidWorld(world) || previous.Number is < 1 or long.MaxValue ||
            operation == Guid.Empty || principal == Guid.Empty || participant == Guid.Empty)
            throw new ArgumentException("A valid workspace pin, operation and actor are required.");
        var (refs, bodies) = Describe(world, changes);
        var op = operation.ToString("D");
        var saved = await commits.Find(session, c => c.World == world && c.Operation == op).FirstOrDefaultAsync(ct);
        if (saved != null) return Retry(saved, previous, principal, participant, refs);

        var baseline = await db.GetCollection<GenesisBaseline>(GenesisBaselineStore.Headers)
            .Find(session, b => b.Id == world).FirstOrDefaultAsync(ct);
        if (baseline is not { Format: 1, Revision: 1 }) throw new InvalidDataException("Missing Genesis baseline.");
        if (baseline.Operation == op) throw new SubmissionConflictException();
        var last = await commits.Find(session, c => c.World == world).SortByDescending(c => c.Revision).FirstOrDefaultAsync(ct);
        if ((last == null ? Start(baseline) : Pin(last)) != previous) throw new CreativeRevisionConflictException();

        var revision = previous.Number + 1;
        var key = Key(world, revision);
        var recorded = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds()).UtcDateTime;
        var commit = new Commit(key, world, revision, previous, op, principal.ToString("N"),
            participant.ToString("N"), recorded, refs);
        if (commit.ToBson().Length > MaxDocument) throw new ArgumentException("Commit metadata is too large.");
        await commits.InsertOneAsync(session, commit, cancellationToken: ct);
        for (int i = 0; i < bodies.Length; i++)
        {
            var bytes = bodies[i];
            for (int offset = 0; offset < bytes.Length; offset += ChunkSize)
            {
                var chunk = bytes.AsSpan(offset, Math.Min(ChunkSize, bytes.Length - offset)).ToArray();
                await fragments.InsertOneAsync(session, new Fragment(Part(key, i, offset), chunk), cancellationToken: ct);
            }
        }
        return Pin(commit);
    }

    // Only return complete, ordered commits through the requested pin. Never read mutable Genesis rows.
    internal async Task<IReadOnlyList<CreativeEntry>> Read(GenesisBaseline baseline, CreativeRevision through,
        CancellationToken ct = default)
    {
        var current = Start(baseline);
        if (baseline is not { Format: 1, Revision: 1 } || !WorldGrant.ValidWorld(baseline.Id) ||
            through.World != baseline.Id || through.Number < 1) throw new InvalidDataException("Invalid workspace pin.");
        var stored = await db.GetCollection<GenesisBaseline>(GenesisBaselineStore.Headers)
            .WithReadConcern(ReadConcern.Majority).Find(b => b.Id == baseline.Id).FirstOrDefaultAsync(ct);
        if (stored != baseline) throw new InvalidDataException("Missing or altered Genesis baseline header.");
        var result = new List<CreativeEntry>();
        var source = commits.WithReadConcern(ReadConcern.Majority);
        var payloads = fragments.WithReadConcern(ReadConcern.Majority);
        while (current.Number < through.Number)
        {
            var key = Key(baseline.Id, current.Number + 1);
            var commit = await source.Find(c => c.Id == key).FirstOrDefaultAsync(ct);
            if (commit == null || commit.Previous != current || commit.World != baseline.Id ||
                commit.Revision != current.Number + 1 || commit.Changes.Length == 0)
                throw new InvalidDataException("Incomplete creative revision chain.");
            var changes = new List<CreativeChange>();
            for (int i = 0; i < commit.Changes.Length; i++)
            {
                var item = commit.Changes[i];
                if (item.Length is < 0 or > MaxDocument) throw new InvalidDataException("Invalid change size.");
                var bytes = new byte[item.Length];
                for (int offset = 0; offset < bytes.Length; offset += ChunkSize)
                {
                    var id = Part(key, i, offset);
                    var chunk = await payloads.Find(p => p.Id == id).FirstOrDefaultAsync(ct);
                    if (chunk == null || chunk.Bytes.Length != Math.Min(ChunkSize, bytes.Length - offset))
                        throw new InvalidDataException("Incomplete creative change.");
                    chunk.Bytes.CopyTo(bytes, offset);
                }
                if (Digest(bytes) != item.Digest) throw new InvalidDataException("Damaged creative change.");
                changes.Add(new(item.Collection, item.Target, item.Length == 0 ? null : BsonSerializer.Deserialize<BsonDocument>(bytes)));
            }
            current = Pin(commit);
            result.Add(new(current, commit.Operation, commit.Principal, commit.Participant, commit.RecordedUtc, changes));
        }
        if (current != through) throw new InvalidDataException("Creative revision differs from the requested pin.");
        return result;
    }
}
