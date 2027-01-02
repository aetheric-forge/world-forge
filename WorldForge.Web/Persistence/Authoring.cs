using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using static WorldForge.Web.Domain.Genesis;

namespace WorldForge.Web.Persistence;

internal abstract record AuthoringChange;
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
            return new { operationId = saved.OperationId, id = saved.Target, world, principal = actor.Principal,
                participant = actor.Participant, revision = saved.Revision };
        }

        async Task<object> Apply(IClientSessionHandle session, CancellationToken token)
        {
            var old = await receipts.Find(session, x => x.Id == key).FirstOrDefaultAsync(token);
            if (old != null) return Replay(old);
            string target = key;
            int previous = 0, revision = 1;
            switch (change)
            {
                case AskQuestion ask:
                    var ids = ask.Subjects.Distinct().ToArray();
                    if (ids.Length > 0 && await subjects.CountDocumentsAsync(session,
                        x => x.WorldId == world && x.Deleted == null && ids.Contains(x.Id), cancellationToken: token) != ids.Length)
                        return new ApplicationFailure("Unavailable");
                    var question = OpenQuestion(key, world, actor, Line(ask.Text, 500), ids);
                    await questions.InsertOneAsync(session, question, cancellationToken: token);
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
                    break;
                default: throw new ArgumentException("Unknown authoring change.");
            }
            var receipt = new OperationReceipt(key, command, operation.ToString("D"), world, target, actor,
                fingerprint, previous, revision, [command]);
            await receipts.InsertOneAsync(session, receipt, cancellationToken: token);
            return Replay(receipt);
        }
        return await CommitOperation(key, Apply, Replay, ct);
    }
}
