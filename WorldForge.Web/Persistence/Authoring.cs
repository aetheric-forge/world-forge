using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using static WorldForge.Web.Domain.Genesis;

namespace WorldForge.Web.Persistence;

internal abstract record AuthoringChange;
internal sealed record AssignClassification(string Id, int ExpectedRevision, string Name) : AuthoringChange;
internal sealed record DefineRelationship(string Forward, string Inverse, bool Symmetric) : AuthoringChange;
internal sealed record ConnectSubjects(string From, string To, string Definition, bool Inverse) : AuthoringChange;
internal sealed record AskQuestion(string Text, string[] Subjects) : AuthoringChange;
internal sealed record DecideQuestion(string Id, int ExpectedRevision, string State, string Answer, string Reason) : AuthoringChange;

public sealed partial class GenesisWorkspace
{
    internal async Task<object> ApplyChange(string world, string command, Guid operation, AuthoringChange change, CancellationToken ct)
    {
        var actor = await Write(world);
        if (transactions != true) return new ApplicationFailure("TransactionsRequired");
        var key = Hash(actor.Principal, actor.Participant, command, world, operation.ToString("N")).ToLowerInvariant()[..32];
        var fingerprint = Hash(change);
        var receipts = db.GetCollection<OperationReceipt>("operationReceipts");
        object Replay(OperationReceipt saved)
        {
            if (saved.World != world || saved.Capability != command || saved.Actor.Principal != actor.Principal ||
                saved.Actor.Participant != actor.Participant) throw new UnauthorizedAccessException();
            if (saved.Fingerprint != fingerprint) return new ApplicationFailure("OperationConflict", true);
            if (change is DefineRelationship or ConnectSubjects)
                return new { operationId = saved.OperationId, id = saved.Target, world, principal = actor.Principal,
                    participant = actor.Participant };
            return new { operationId = saved.OperationId, id = saved.Target, world, principal = actor.Principal,
                participant = actor.Participant, revision = saved.Revision };
        }

        async Task<object> Apply(IClientSessionHandle session, CancellationToken token)
        {
            var old = await receipts.Find(session, x => x.Id == key).FirstOrDefaultAsync(token);
            if (old != null) return Replay(old);
            string target = key;
            int previous = 0, revision = 1;
            var writes = new WriteSet();
            switch (change)
            {
                case AssignClassification assignment:
                    target = assignment.Id;
                    var subject = await subjects.Find(session, x => x.Id == target && x.WorldId == world && x.Deleted == null)
                        .Project<Subject>(Builders<Subject>.Projection.Exclude(x => x.Images)).FirstOrDefaultAsync(token);
                    if (subject == null) return new ApplicationFailure("Unavailable");
                    if (!Owns(actor, subject)) throw new UnauthorizedAccessException();
                    previous = subject.Revision;
                    if (previous != assignment.ExpectedRevision) return new ApplicationFailure("RevisionConflict", true);
                    var label = Line(assignment.Name);
                    if (label.Contains(',')) return new ApplicationFailure("InvalidInput");
                    var classId = ClassificationId(world, label);
                    revision = previous;
                    if (!subject.Classes.Contains(classId))
                    {
                        var added = await classes.UpdateOneAsync(session, x => x.Id == classId && x.WorldId == world,
                            NewClassification(classId, label, actor), new UpdateOptions { IsUpsert = true }, token);
                        await subjects.UpdateOneAsync(session, x => x.Id == target && x.WorldId == world &&
                            x.Revision == previous && x.Deleted == null, Builders<Subject>.Update
                            .AddToSet(x => x.Classes, classId).Set(x => x.Updated, actor).Inc(x => x.Revision, 1),
                            cancellationToken: token);
                        if (added.UpsertedId != null) writes.Add(classes, classId);
                        writes.Add(subjects, target);
                        revision++;
                    }
                    break;
                case DefineRelationship define:
                    var (forward, inverse, wording) = Wording(world, define.Forward, define.Inverse, define.Symmetric);
                    if (define.Symmetric && Line(define.Inverse) != forward) return new ApplicationFailure("InvalidInput");
                    var existing = await definitions.Find(session, x => x.WorldId == world &&
                        (x.WordingKey == wording || (x.WordingKey == null && x.Id == wording))).FirstOrDefaultAsync(token);
                    if (existing != null) target = existing.Id;
                    else await definitions.InsertOneAsync(session,
                        new Definition(key, world, actor, wording, forward, inverse, define.Symmetric) { WordingKey = wording },
                        cancellationToken: token);
                    if (existing == null) writes.Add(definitions, key);
                    break;
                case ConnectSubjects link:
                    if (link.From == link.To) return new ApplicationFailure("InvalidInput");
                    var kind = await definitions.Find(session, x => x.WorldId == world && x.Id == link.Definition)
                        .FirstOrDefaultAsync(token);
                    if (kind == null || await subjects.CountDocumentsAsync(session, x => x.WorldId == world &&
                        x.Deleted == null && (x.Id == link.From || x.Id == link.To), cancellationToken: token) != 2)
                        return new ApplicationFailure("Unavailable");
                    var (from, to) = kind.Orient(link.From, link.To, link.Inverse);
                    if (await links.Find(session, x => x.WorldId == world && x.From == from && x.To == to &&
                        x.DefinitionId == kind.Id).AnyAsync(token)) return new ApplicationFailure("AlreadyConnected");
                    await links.InsertOneAsync(session, new Connection(key, world, actor, Hash(from, to, kind.Id, ""),
                        from, to, kind.Id), cancellationToken: token);
                    writes.Add(links, key);
                    break;
                case AskQuestion ask:
                    var ids = ask.Subjects.Distinct().ToArray();
                    if (ids.Length > 0 && await subjects.CountDocumentsAsync(session,
                        x => x.WorldId == world && x.Deleted == null && ids.Contains(x.Id), cancellationToken: token) != ids.Length)
                        return new ApplicationFailure("Unavailable");
                    var question = OpenQuestion(key, world, actor, Line(ask.Text, 500), ids);
                    await questions.InsertOneAsync(session, question, cancellationToken: token);
                    writes.Add(questions, key);
                    break;
                case DecideQuestion decision:
                    if (!Enum.TryParse<QuestionState>(decision.State, out var state) || state.ToString() != decision.State ||
                        (state != QuestionState.Resolved && decision.Answer != ""))
                        return new ApplicationFailure("InvalidInput");
                    target = decision.Id;
                    var current = await questions.Find(session, x => x.Id == target && x.WorldId == world && x.Deleted == null)
                        .FirstOrDefaultAsync(token);
                    if (current == null) return new ApplicationFailure("Unavailable");
                    if (current.Revision != decision.ExpectedRevision) return new ApplicationFailure("RevisionConflict", true);
                    var next = current.Decide(state, decision.Answer, decision.Reason, actor);
                    previous = current.Revision;
                    revision = next.Revision;
                    await questions.ReplaceOneAsync(session, x => x.Id == target && x.WorldId == world &&
                        x.Revision == previous && x.Deleted == null, next, cancellationToken: token);
                    writes.Add(questions, target);
                    break;
                default: throw new ArgumentException("Unknown authoring change.");
            }
            var receipt = new OperationReceipt(key, command, operation.ToString("D"), world, target, actor,
                fingerprint, previous, revision, [command]);
            await receipts.InsertOneAsync(session, receipt, cancellationToken: token);
            await revisions.Record(session, world, actor, Guid.ParseExact(key, "N"), writes, access, token);
            return Replay(receipt);
        }
        try { return await CommitOperation(key, Apply, Replay, ct); }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey &&
            change is DefineRelationship or ConnectSubjects or AssignClassification)
        {
            // Another operation inserted the same vocabulary or connection. Re-read it in a fresh snapshot.
            return await CommitOperation(key, Apply, Replay, ct);
        }
    }
}
