using System.Text.Json;
using System.Text.Json.Serialization;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

public sealed partial class GenesisWorkspace
{
    readonly IMongoCollection<WorldCalendar> calendars = db.GetCollection<WorldCalendar>("calendars");
    readonly IMongoCollection<CalendarEvent> events = db.GetCollection<CalendarEvent>("calendarEvents");
    internal static readonly JsonSerializerOptions CalendarJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal async Task<(Credit? Actor, List<WorldCalendar> Calendars, List<CalendarEvent> Events)> CalendarView(string world)
    {
        var actor = await Access(world);
        // Read events first. Once a series exists its calendar structure cannot change.
        var rows = await events.Find(x => x.WorldId == world).SortBy(x => x.Name).ToListAsync();
        return (actor, await calendars.Find(x => x.WorldId == world).SortBy(x => x.Name).ToListAsync(), rows);
    }

    internal static bool Owns(Credit? actor, Entry row) => actor != null &&
        row.Created.Principal == actor.Principal && row.Created.Participant == actor.Participant;

    internal sealed record CalendarReceipt(string operationId, string id, string world,
        string principal, string? participant, int revision);

    internal async Task<object> SaveCalendar(string world, string command, Guid operation, string? target,
        int expected, string name, string description, CalendarDefinition? definition,
        string? calendar, string details, EventRule? rule, CancellationToken ct)
    {
        var actor = await Write(world);
        if (transactions != true) return new ApplicationFailure("TransactionsRequired");
        await calendars.Indexes.CreateOneAsync(new CreateIndexModel<WorldCalendar>(
            Builders<WorldCalendar>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.Id)), cancellationToken: ct);
        await events.Indexes.CreateOneAsync(new CreateIndexModel<CalendarEvent>(
            Builders<CalendarEvent>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.Calendar).Ascending(x => x.Id)), cancellationToken: ct);
        var principal = actor.Principal;
        var participant = actor.Participant;
        var key = Hash(principal, participant!, command, world, operation.ToString("N")).ToLowerInvariant()[..32];
        var id = target ?? key;
        var fingerprint = Hash(id, expected, name, description, definition, calendar, details, rule);
        var receipts = db.GetCollection<OperationReceipt>("operationReceipts");
        object Replay(OperationReceipt saved)
        {
            if (saved.Actor.Principal != principal || saved.Actor.Participant != participant ||
                saved.World != world || saved.Capability != command) throw new UnauthorizedAccessException();
            if (saved.Fingerprint != fingerprint) return new ApplicationFailure("OperationConflict", true);
            return new CalendarReceipt(saved.OperationId, saved.Target, world, principal, participant, saved.Revision);
        }

        async Task<object> Apply(IClientSessionHandle session, CancellationToken token)
        {
            var old = await receipts.Find(session, x => x.Id == key).FirstOrDefaultAsync(token);
            if (old != null) return Replay(old);
            if (expected is < 0 or int.MaxValue || (target == null) != (expected == 0))
                return new ApplicationFailure("InvalidInput");
            var writes = new WriteSet();
            var revision = expected + 1;
            var title = Genesis.Line(name);
            if (definition != null)
            {
                definition.Validate();
                if (description.Length > 50000) throw new ArgumentException("Description too long.");
                var current = await calendars.Find(session, x => x.WorldId == world && x.Id == id).FirstOrDefaultAsync(token);
                if (current != null && !Owns(actor, current)) throw new UnauthorizedAccessException();
                if ((current?.Revision ?? 0) != expected) return new ApplicationFailure("RevisionConflict", true);
                if (current != null && current.EventVersion != 0)
                {
                    var before = current.Definition;
                    if (!before.Weekdays.SequenceEqual(definition.Weekdays) ||
                        !before.Months.SequenceEqual(definition.Months) || before.FirstYear != definition.FirstYear ||
                        before.SkipYearZero != definition.SkipYearZero || before.FirstWeekday != definition.FirstWeekday)
                        return new ApplicationFailure("MigrationRequired");
                }
                var row = new WorldCalendar(id, world, current?.Created ?? actor, current?.Request ?? fingerprint,
                    title, description, definition, revision, actor, current?.EventVersion ?? 0);
                if (current == null) await calendars.InsertOneAsync(session, row, cancellationToken: token);
                else if (current.Name == title && current.Description == description && Hash(current.Definition) == Hash(definition))
                    revision = expected;
                else await calendars.ReplaceOneAsync(session, x => x.Id == id && x.WorldId == world && x.Revision == expected,
                    row, cancellationToken: token);
            }
            else
            {
                var parent = await calendars.Find(session, x => x.WorldId == world && x.Id == calendar).FirstOrDefaultAsync(token);
                if (parent == null || rule == null) return new ApplicationFailure("Unavailable");
                var current = await events.Find(session, x => x.WorldId == world && x.Id == id && x.Calendar == calendar)
                    .FirstOrDefaultAsync(token);
                if (current != null && !Owns(actor, current)) throw new UnauthorizedAccessException();
                if ((current?.Revision ?? 0) != expected) return new ApplicationFailure("RevisionConflict", true);
                rule.Validate(parent.Definition);
                var (_, summary) = ValidateSubject(title, description, details);
                var row = new CalendarEvent(id, world, current?.Created ?? actor, current?.Request ?? fingerprint,
                    calendar!, title, summary, details, rule, revision, actor);
                if (current != null && current.Name == title && current.Summary == summary &&
                    current.Details == details && Hash(current.Rule) == Hash(rule)) revision = expected;
                else
                {
                    // Serialize with structural changes, even on concurrent first event creation.
                    await calendars.UpdateOneAsync(session, x => x.WorldId == world && x.Id == calendar,
                        Builders<WorldCalendar>.Update.Inc(x => x.EventVersion, 1), cancellationToken: token);
                    writes.Add(calendars, calendar!);
                    var prior = current?.Rule.Subjects ?? [];
                    foreach (var subject in prior.Union(rule.Subjects))
                    {
                        var delta = (rule.Subjects.Contains(subject) ? 1 : 0) - (prior.Contains(subject) ? 1 : 0);
                        if (delta == 0) continue;
                        var result = await subjects.UpdateOneAsync(session,
                            x => x.WorldId == world && x.Id == subject && x.Deleted == null,
                            Builders<Subject>.Update.Inc("CalendarLinks", delta), cancellationToken: token);
                        if (result.MatchedCount != 1) throw new ArgumentException("Unavailable subject.");
                        writes.Add(subjects, subject);
                    }
                    if (current == null) await events.InsertOneAsync(session, row, cancellationToken: token);
                    else await events.ReplaceOneAsync(session, x => x.WorldId == world && x.Id == id && x.Revision == expected,
                        row, cancellationToken: token);
                }
            }
            if (revision != expected)
            {
                if (definition == null) writes.Add(events, id);
                else writes.Add(calendars, id);
            }
            var receipt = new OperationReceipt(key, command, operation.ToString("D"), world, id, actor,
                fingerprint, expected, revision, revision == expected ? [] : definition == null ?
                    ["name", "summary", "details", "rule"] : ["name", "description", "definition"]);
            await receipts.InsertOneAsync(session, receipt, cancellationToken: token);
            await revisions.Record(session, world, actor, Guid.ParseExact(key, "N"), writes, access, token);
            return Replay(receipt);
        }
        return await CommitOperation(key, Apply, Replay, ct);
    }
}
