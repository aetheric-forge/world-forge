using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;

namespace WorldForge.Web.Plugin;

internal static class GenesisCommands
{
    static ContractField Text(string name) => new(name, FieldType.String);

    internal static readonly InstitutionCommand[] All =
    [
        Command("assign-classification", "Add a classification to a Genesis subject you authored.", "Contribute", "World",
            "Original principal and participant only. Provide the current subject revision and a single classification name. Existing memberships are preserved.",
            [Text("operationId"), Text("world"), Text("id"), new("expectedRevision", FieldType.Integer), Text("name")],
            a => new AssignClassification(a.GetProperty("id").GetString()!, a.GetProperty("expectedRevision").GetInt32(),
                a.GetProperty("name").GetString()!)),
        Command("define-relationship", "Define or reuse relationship wording in Genesis.", "Contribute", "World",
            "Provide forward and inverse wording. For symmetric types use identical wording.",
            [Text("operationId"), Text("world"), Text("forward"), Text("inverse"), new("symmetric", FieldType.Boolean)],
            a => new DefineRelationship(a.GetProperty("forward").GetString()!, a.GetProperty("inverse").GetString()!,
                a.GetProperty("symmetric").GetBoolean())),
        Command("connect-subjects", "Connect two existing Genesis subjects.", "Contribute", "World",
            "Use IDs from subjects and relationship-types. Set inverse true to read the inverse wording from the first subject.",
            [Text("operationId"), Text("world"), Text("from"), Text("to"), Text("definition"), new("inverse", FieldType.Boolean)],
            a => new ConnectSubjects(a.GetProperty("from").GetString()!, a.GetProperty("to").GetString()!,
                a.GetProperty("definition").GetString()!, a.GetProperty("inverse").GetBoolean())),
        Command("ask-question", "Open a creative question in Genesis.", "Contribute", "World",
            "Contributor. One line up to 500 characters. Supply an array of active subject IDs, possibly empty.",
            [Text("operationId"), Text("world"), Text("text"), new("subjects", FieldType.Strings)],
            a => new AskQuestion(a.GetProperty("text").GetString()!, a.GetProperty("subjects").Deserialize<string[]>()!)),
        Command("decide-question", "Record a creative question transition.", "Contribute", "World",
            "Contributor. Use Open, Deferred, Reserved or Resolved. Give a reason entering or leaving Reserved. Answer only when resolving.",
            [Text("operationId"), Text("world"), Text("id"), new("expectedRevision", FieldType.Integer),
             Text("state"), new("answer", FieldType.String, false), new("reason", FieldType.String, false)],
            a => new DecideQuestion(a.GetProperty("id").GetString()!, a.GetProperty("expectedRevision").GetInt32(),
                a.GetProperty("state").GetString()!, Optional(a, "answer"), Optional(a, "reason"))),
        CalendarCommand("create-calendar", "Create Calendar.", false, false),
        CalendarCommand("update-calendar", "Update Calendar.", true, false),
        CalendarCommand("create-calendar-event", "Create Calendar Event.", false, true),
        CalendarCommand("update-calendar-event", "Update Calendar Event.", true, true),
        Command("update-subject", "Edit an existing Genesis subject with revision validation.", "Contribute", "World",
            "Reader and Contributor on the Genesis world, original principal and participant only. " +
            "Use canonical world and subject IDs, positive expectedRevision and at least one field. " +
            "Single-line name 1–120, summary up to 250 characters/3 lines, Markdown details up to 50000. " +
            "Omit to preserve, empty summary/details to clear. No nulls or extra fields. " +
            "Only changes advance revision. Retry identical input with the same hyphenated UUID for the original receipt. " +
            "After RevisionConflict read again and reconcile with a fresh UUID. Requires MongoDB transactions.",
            [Text("operationId"), Text("world"), Text("id"), new("expectedRevision", FieldType.Integer),
             new("name", FieldType.String, false), new("summary", FieldType.String, false),
             new("details", FieldType.String, false)]),
        Command("found-world", "Found a Genesis world.", "Create", "Institution",
            "Institution-wide Reader and Creator. Retry with the same operationId (hyphenated UUID) and input.",
            [Text("operationId"), Text("name"), Text("premise")]),
        Command("create-subject", "Create a subject in a Genesis world.", "Contribute", "World",
            "Reader and Contributor on the Genesis world. Retry with the same operationId (hyphenated UUID) and input.",
            [Text("operationId"), Text("world"), Text("name"), new("summary", FieldType.String, false)])
    ];

    static InstitutionCommand CalendarCommand(string name, string description, bool edit, bool isEvent)
    {
        List<ContractField> fields = [Text("operationId"), Text("world"), Text("name")];
        if (edit) fields.AddRange([Text("id"), new("expectedRevision", FieldType.Integer)]);
        if (isEvent) fields.AddRange([Text("calendar"), Text("summary"), Text("details"), Text("rule")]);
        else fields.AddRange([Text("description"), Text("definition")]);
        return Command(name, description, "Contribute", "World",
            "Genesis Reader + Contributor. Full replacement, author only for updates. Retry identical UUID and fields. " +
            "One-based indexes. " + (isEvent ?
            """rule JSON string {start:{year,month,date},end:null or same shape,frequency:once|weekly|monthly|annual,weekday:null,month:null,date:null,subjects:[IDs]}. Set weekday for weekly, date for monthly, month and date for annual. End inclusive.""" :
            """definition JSON string {weekdays:[names],months:[{name,days}],epoch:string,firstYear:int,firstWeekday:int,seasons:[{name,fromMonth,fromDay,toMonth,toDay}]}. Use [] for no seasons. Optional skipYearZero boolean defaults false."""), fields.ToArray());
    }

    static string Optional(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) ? value.GetString()! : "";

    static bool ValidFields(JsonElement args, ContractField[] fields)
    {
        var seen = new HashSet<string>();
        foreach (var property in args.EnumerateObject())
        {
            if (!seen.Add(property.Name)) return false;
            var value = property.Value;
            var valid = fields.FirstOrDefault(f => f.Name == property.Name)?.Type switch
            {
                FieldType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n is > 0 and < int.MaxValue,
                FieldType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                FieldType.String => value.ValueKind == JsonValueKind.String,
                FieldType.Strings => value.ValueKind == JsonValueKind.Array &&
                    value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String),
                _ => false
            };
            if (!valid) return false;
        }
        return fields.All(f => !f.Required || seen.Contains(f.Name));
    }

    static InstitutionCommand Command(string name, string description, string permission, string scope,
        string constraints, ContractField[] fields, Func<JsonElement, AuthoringChange>? parse = null)
    {
        bool calendar = name.Contains("calendar");
        bool isEvent = name.EndsWith("-event");
        bool updating = name.StartsWith("update-");
        bool editing = name == "update-subject";
        bool founding = name == "found-world";
        async Task<bool> Allowed(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
        {
            if (request.Institution != "world-forge" || request.Capability != "world-forge." + name ||
                request.Kind != OperationKind.Command || request.Permission != "WorldForge." + permission)
                return false;
            var access = WorldForgeFactory.Invocation(sp, request);
            if (founding) return await access.CanFound(ct);
            if (request.Arguments is not { } args) return await access.CanContribute(null, ct);
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("world", out var target) ||
                target.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(target.GetString()) ||
                !await access.CanContribute(target.GetString(), ct)) return false;
            if (!updating && name != "assign-classification") return true;
            if (!args.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return false;
            var db = sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge");
            if (calendar)
            {
                var world = target.GetString();
                var key = id.GetString();
                Entry? row = isEvent
                    ? await db.GetCollection<CalendarEvent>("calendarEvents").Find(x => x.Id == key && x.WorldId == world).FirstOrDefaultAsync(ct)
                    : await db.GetCollection<WorldCalendar>("calendars").Find(x => x.Id == key && x.WorldId == world).FirstOrDefaultAsync(ct);
                return row != null && row.Created.Principal == request.Actor.PrincipalId.ToString("N") &&
                    row.Created.Participant == request.Actor.ParticipantId.ToString("N");
            }
            return await GenesisWorkspace.CanEditSubject(db, target.GetString()!, id.GetString()!, request.Actor, ct);
        }

        async Task<object> Execute(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
        {
            if (request.Arguments is not { } args || !await Allowed(sp, request, ct))
                throw new UnauthorizedAccessException();
            if (!args.TryGetProperty("operationId", out var token) || token.ValueKind != JsonValueKind.String)
                return new ApplicationFailure("InvalidOperationId");
            var operationId = token.GetString();
            if (!Guid.TryParseExact(operationId, "D", out var operation) || operation == Guid.Empty)
                return new ApplicationFailure("InvalidOperationId");
            var actor = request.Actor;
            var world = founding ? null : args.GetProperty("world").GetString();
            // Mongo's unique _id is the atomic replay boundary. Transport correlation changes on retries.
            var key = $"{actor.PrincipalId:N}/{actor.ParticipantId:N}/{name}/{world}/{operation:N}";
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            var access = WorldForgeFactory.Invocation(sp, request);
            var clock = sp.GetRequiredService<TimeProvider>();
            if (parse != null)
            {
                if (!ValidFields(args, fields)) return new ApplicationFailure("InvalidInput");
                var workspace = new GenesisWorkspace(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge"), access, clock);
                try { return await workspace.ApplyChange(world!, request.Capability, operation, parse(args), ct); }
                catch (ArgumentException) { return new ApplicationFailure("InvalidInput"); }
            }
            if (calendar)
            {
                var seen = new HashSet<string>();
                foreach (var property in args.EnumerateObject())
                    if (!seen.Add(property.Name) || !fields.Any(f => f.Name == property.Name) ||
                        property.Value.ValueKind != (property.Name == "expectedRevision" ? JsonValueKind.Number : JsonValueKind.String))
                        return new ApplicationFailure("InvalidInput");
                int expected = 0;
                if (seen.Count != fields.Length || (updating && (!args.GetProperty("expectedRevision").TryGetInt32(out expected) || expected <= 0)))
                    return new ApplicationFailure("InvalidInput");
                string Value(string field) => args.GetProperty(field).GetString()!;
                var store = new GenesisWorkspace(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge"), access, clock);
                try
                {
                    return await store.SaveCalendar(world!, request.Capability, operation, updating ? Value("id") : null,
                        expected, Value("name"), Value(isEvent ? "summary" : "description"),
                        isEvent ? null : JsonSerializer.Deserialize<CalendarDefinition>(Value("definition"), GenesisWorkspace.CalendarJson)
                            ?? throw new JsonException(),
                        isEvent ? Value("calendar") : null, isEvent ? Value("details") : "",
                        isEvent ? JsonSerializer.Deserialize<EventRule>(Value("rule"), GenesisWorkspace.CalendarJson)
                            ?? throw new JsonException() : null, ct);
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException) { return new ApplicationFailure("InvalidInput"); }
            }
            if (editing)
            {
                if (!SubjectPatch.TryParse(args, out var patch)) return new ApplicationFailure("InvalidInput");
                var db = sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge");
                var editor = new GenesisWorkspace(db, access, clock);
                return await editor.UpdateSubject(world!, id, operationId!, patch!, ct);
            }
            var title = args.GetProperty("name").GetString()!;
            try
            {
                if (founding)
                    await access.FoundAsync(title, args.GetProperty("premise").GetString()!, clock, ct, id);
                else
                {
                    var workspace = new GenesisWorkspace(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge"), access, clock);
                    await workspace.ForGenesis(world!).SaveSubject(id, 0, title,
                        args.TryGetProperty("summary", out var summary) ? summary.GetString()! : "", []);
                }
                return new { operationId, id, world = world ?? id,
                    principal = actor.PrincipalId.ToString("N"), participant = actor.ParticipantId.ToString("N") };
            }
            catch (SubmissionConflictException) { return new ApplicationFailure("OperationConflict", true); }
            catch (ArgumentException) { return new ApplicationFailure("InvalidInput"); }
        }

        return new(new("world-forge", new(name, description), OperationKind.Command, fields,
            editing || calendar || name is "ask-question" or "decide-question" or "assign-classification" ? new("UpdateReceipt", [Text("operationId"), Text("id"), Text("world"), Text("principal"),
                Text("participant"), new("revision", FieldType.Integer)]) :
            new("CreationReceipt", [Text("operationId"), Text("id"), Text("world"), Text("principal"), Text("participant")]),
            "WorldForge." + permission, scope, constraints, Allowed), Execute);
    }
}
