using System.Security.Cryptography;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

// Internal migration data, including deleted content. Never return it as a participant view.
internal sealed record GenesisBaseline(string Id, string Operation, string Actor, DateTime RecordedUtc,
    int Format, int Revision, int Parts, int Records, string Digest);
internal sealed record BaselineRecord(string Collection, BsonDocument Document);

internal sealed class GenesisBaselineStore(IMongoDatabase db, TimeProvider clock)
{
    internal const string Headers = "genesisBaselines";
    internal const string Parts = "genesisBaselineParts";
    const int PartSize = 4 * 1024 * 1024;
    const int MaxRecordSize = 16 * 1024 * 1024;
    static readonly string[] Sources = ["subjects", "classifications", "relationshipTypes",
        "relationships", "creativeQuestions", "calendars", "calendarEvents"];

    internal static IReadOnlyList<string> Collections { get; } = Array.AsReadOnly(Sources);
    internal static bool IsSource(string name) => Sources.Contains(name);

    sealed record Part(string Id, string Collection, int Offset, int Length, byte[] Data);
    readonly IMongoCollection<GenesisBaseline> headers = db.GetCollection<GenesisBaseline>(Headers);
    readonly IMongoCollection<Part> parts = db.GetCollection<Part>(Parts);

    static string Key(string world, int index) => FormattableString.Invariant($"{world}/1/{index:D10}");

    // One baseline per world. Only a retry of the original administrative operation may reuse it.
    internal async Task<GenesisBaseline> Capture(string world, Guid operation, string actor, CancellationToken ct = default)
    {
        if (!WorldGrant.ValidWorld(world) || operation == Guid.Empty || string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("A world, operation and migration actor are required.");
        var hello = await db.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: ct);
        if (!hello.Contains("setName") || hello.GetValue("maxWireVersion", 0).ToInt32() < 9)
            throw new NotSupportedException("Baseline capture requires a transaction-capable MongoDB replica set.");

        GenesisBaseline Retry(GenesisBaseline existing) =>
            existing.Operation == operation.ToString("D") && existing.Actor == actor
                ? existing : throw new SubmissionConflictException();

        async Task<GenesisBaseline> Import(IClientSessionHandle session, CancellationToken token)
        {
            var prior = await headers.Find(session, h => h.Id == world).FirstOrDefaultAsync(token);
            if (prior != null) return Retry(prior);
            var source = await db.GetCollection<World>("worlds").Find(session, w => w.Id == world)
                .FirstOrDefaultAsync(token);
            if (source?.Phase != WorldPhase.Genesis) throw new ArgumentException("Genesis world unavailable.");

            var index = 0;
            var count = 0;
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var name in Sources)
            {
                var collection = db.GetCollection<BsonDocument>(name);
                using var cursor = await collection.Find(session, new BsonDocument("WorldId", world))
                    .Sort(new BsonDocument("_id", 1)).ToCursorAsync(token);
                await cursor.ForEachAsync(async row =>
                {
                    var bytes = row.ToBson();
                    for (var offset = 0; offset < bytes.Length; offset += PartSize)
                    {
                        var data = bytes.AsSpan(offset, Math.Min(PartSize, bytes.Length - offset)).ToArray();
                        var part = new Part(Key(world, index++), name, offset, bytes.Length, data);
                        digest.AppendData(part.ToBson());
                        await parts.InsertOneAsync(session, part, cancellationToken: token);
                    }
                    count++;
                }, token);
            }
            // BSON dates round-trip at millisecond precision. Return exactly the persisted pin.
            var recorded = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
            var header = new GenesisBaseline(world, operation.ToString("D"), actor, recorded.UtcDateTime,
                1, 1, index, count, Convert.ToHexString(digest.GetHashAndReset()));
            await headers.InsertOneAsync(session, header, cancellationToken: token);
            return header;
        }

        using var session = await db.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(Import, new TransactionOptions(
                ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var winner = await headers.WithReadConcern(ReadConcern.Majority).WithReadPreference(ReadPreference.Primary)
                .Find(h => h.Id == world).FirstOrDefaultAsync(ct);
            if (winner == null) throw;
            return Retry(winner);
        }
    }

    // A retained pin can be resolved in a migrated database with no live Genesis collections.
    internal async Task<IReadOnlyList<BaselineRecord>> Reopen(GenesisBaseline pin, CancellationToken ct = default)
    {
        var saved = await headers.WithReadConcern(ReadConcern.Majority).Find(h => h.Id == pin.Id).FirstOrDefaultAsync(ct);
        if (saved != pin || pin.Format != 1 || pin.Revision != 1 || pin.Parts < 0 || pin.Records < 0)
            throw new InvalidDataException("Unknown Genesis baseline.");
        var result = new List<BaselineRecord>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var records = parts.WithReadConcern(ReadConcern.Majority);
        var index = 0;
        while (index < pin.Parts)
        {
            var key = Key(pin.Id, index);
            var first = await records.Find(p => p.Id == key).FirstOrDefaultAsync(ct);
            if (first == null || !Sources.Contains(first.Collection) || first.Length is <= 0 or > MaxRecordSize)
                throw new InvalidDataException("Invalid Genesis baseline record.");
            var bytes = new byte[first.Length];
            for (var offset = 0; offset < bytes.Length; offset += PartSize)
            {
                key = Key(pin.Id, index++);
                var part = offset == 0 ? first : await records.Find(p => p.Id == key).FirstOrDefaultAsync(ct);
                if (part == null || index > pin.Parts || part.Collection != first.Collection ||
                    part.Offset != offset || part.Length != bytes.Length ||
                    part.Data.Length != Math.Min(PartSize, bytes.Length - offset))
                    throw new InvalidDataException("Incomplete Genesis baseline record.");
                digest.AppendData(part.ToBson());
                part.Data.CopyTo(bytes, offset);
            }
            var row = BsonSerializer.Deserialize<BsonDocument>(bytes);
            if (row.GetValue("WorldId", BsonNull.Value) != pin.Id)
                throw new InvalidDataException("Baseline record belongs to another world.");
            result.Add(new(first.Collection, row));
        }
        if (result.Count != pin.Records || Convert.ToHexString(digest.GetHashAndReset()) != pin.Digest)
            throw new InvalidDataException("Genesis baseline verification failed.");
        return result;
    }
}
