using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

internal sealed record SubjectPatch(string Id, int ExpectedRevision, string? Name, string? Summary, string? Details)
{
    internal static bool TryParse(JsonElement args, out SubjectPatch? patch)
    {
        patch = null;
        var seen = new HashSet<string>();
        foreach (var field in args.EnumerateObject())
        {
            if (!seen.Add(field.Name)) return false;
            if (field.Name == "expectedRevision") continue;
            if (field.Name is not ("world" or "id" or "operationId" or "name" or "summary" or "details")
                || field.Value.ValueKind != JsonValueKind.String) return false;
        }
        string? Text(string key) => args.TryGetProperty(key, out var field) ? field.GetString() : null;
        var id = Text("id");
        if (string.IsNullOrWhiteSpace(id) || !seen.Overlaps(["name", "summary", "details"]) ||
            !args.TryGetProperty("expectedRevision", out var number) || number.ValueKind != JsonValueKind.Number ||
            !number.TryGetInt32(out var revision) || revision <= 0) return false;
        patch = new(id, revision, Text("name"), Text("summary"), Text("details"));
        return true;
    }
}

// The unique Mongo _id is scoped by both actor IDs, command, world and operation UUID.
// Never replace a committed receipt, even if the target has since been deleted.
internal sealed record OperationReceipt(string Id, string Capability, string OperationId, string World,
    string Target, Credit Actor, string Fingerprint, int PreviousRevision, int Revision, string[] Fields);

public sealed partial class GenesisWorkspace
{
    internal static async Task<bool> CanEditSubject(IMongoDatabase database, string world, string id,
        QueryActor actor, CancellationToken ct)
    {
        var row = await database.GetCollection<Subject>("subjects").WithReadPreference(ReadPreference.Primary)
            .Find(x => x.WorldId == world && x.Id == id).Project(x => new { x.Created }).FirstOrDefaultAsync(ct);
        // Absent targets must reach the transactional receipt check. They can never be upserted.
        return row == null || (row.Created?.Principal == actor.PrincipalId.ToString("N") &&
            row.Created.Participant == actor.ParticipantId.ToString("N"));
    }

    internal async Task<object> UpdateSubject(string world, string key, string operationId, SubjectPatch patch,
        CancellationToken ct)
    {
        var caller = await access.GenesisContributor(world, ct) ?? throw new UnauthorizedAccessException();
        var principal = caller.PrincipalId.ToString("N");
        var participant = caller.ParticipantId.ToString("N");
        var hello = await db.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: ct);
        if (!hello.Contains("setName") || hello.GetValue("maxWireVersion", 0).AsInt32 < 7)
            return new ApplicationFailure("TransactionsRequired");

        var receipts = db.GetCollection<OperationReceipt>("operationReceipts");
        var fingerprint = Hash("subject-update-v1", patch.Id, patch.ExpectedRevision,
            patch.Name, patch.Summary, patch.Details);
        object Replay(OperationReceipt saved)
        {
            if (saved.Actor.Principal != principal || saved.Actor.Participant != participant ||
                saved.World != world || saved.Capability != "world-forge.update-subject")
                throw new UnauthorizedAccessException();
            if (saved.Target != patch.Id || saved.Fingerprint != fingerprint)
                return new ApplicationFailure("OperationConflict", true);
            return new { operationId = saved.OperationId, id = saved.Target, world, principal, participant,
                revision = saved.Revision };
        }

        async Task<object> Apply(IClientSessionHandle session, CancellationToken token)
        {
            var current = await subjects.Find(session, x => x.WorldId == world && x.Id == patch.Id)
                .Project<Subject>(Builders<Subject>.Projection.Exclude(x => x.Images)).FirstOrDefaultAsync(token);
            if (current != null && (current.Created?.Principal != principal || current.Created.Participant != participant))
                throw new UnauthorizedAccessException();

            // For a removed subject only an existing receipt bound to this author can authorize replay.
            var previous = await receipts.Find(session, x => x.Id == key).FirstOrDefaultAsync(token);
            if (previous != null) return Replay(previous);
            if (current == null || current.Deleted != null) return new ApplicationFailure("Unavailable");
            if (current.Revision != patch.ExpectedRevision) return new ApplicationFailure("RevisionConflict", true);

            string name, summary;
            try
            {
                (name, summary) = ValidateSubject(patch.Name ?? current.Name, patch.Summary ?? current.Summary, patch.Details);
            }
            catch (ArgumentException) { return new ApplicationFailure("InvalidInput"); }
            var actor = new Credit(principal, clock.GetUtcNow().UtcDateTime) { Participant = participant };
            var fields = new List<string>();
            var set = Builders<Subject>.Update;
            var changes = new List<UpdateDefinition<Subject>>();
            if (patch.Name != null && name != current.Name)
            {
                fields.Add("name");
                changes.Add(set.Set(x => x.Name, name));
            }
            if (patch.Summary != null && summary != current.Summary)
            {
                fields.Add("summary");
                changes.Add(set.Set(x => x.Summary, summary));
            }
            if (patch.Details != null && patch.Details != current.Details)
            {
                fields.Add("details");
                changes.Add(set.Set(x => x.Details, patch.Details));
            }
            var revision = current.Revision;
            if (changes.Count > 0)
            {
                if (revision == int.MaxValue) return new ApplicationFailure("RevisionConflict", true);
                changes.Add(set.Set(x => x.Updated, actor).Inc(x => x.Revision, 1));
                revision++;
            }
            else
                changes.Add(set.Set(x => x.Revision, revision)); // Conditional match without touching attribution.

            var result = await subjects.UpdateOneAsync(session,
                x => x.Id == patch.Id && x.WorldId == world && x.Deleted == null &&
                     x.Revision == patch.ExpectedRevision && x.Created.Principal == principal &&
                     x.Created.Participant == participant, set.Combine(changes), cancellationToken: token);
            if (result.MatchedCount != 1) return new ApplicationFailure("RevisionConflict", true);
            var writes = new WriteSet();
            if (revision != current.Revision) writes.Add(subjects, patch.Id);
            var receipt = new OperationReceipt(key, "world-forge.update-subject", operationId, world, patch.Id,
                actor, fingerprint, current.Revision, revision, fields.ToArray());
            await receipts.InsertOneAsync(session, receipt, cancellationToken: token);
            await revisions.Record(session, world, actor, Guid.ParseExact(key, "N"), writes, access, token);
            return Replay(receipt);
        }

        return await CommitOperation(key, Apply, Replay, ct);
    }

    async Task<object> CommitOperation(string key, Func<IClientSessionHandle, CancellationToken, Task<object>> Apply,
        Func<OperationReceipt, object> Replay, CancellationToken ct)
    {
        var receipts = db.GetCollection<OperationReceipt>("operationReceipts");
        using var session = await db.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(Apply,
                new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Parallel no-ops can race on the unique receipt even without a subject write conflict.
            var winner = await receipts.WithReadPreference(ReadPreference.Primary).WithReadConcern(ReadConcern.Majority)
                .Find(x => x.Id == key).FirstOrDefaultAsync(ct);
            if (winner == null) throw;
            return Replay(winner);
        }
    }
}
