using System.Text.Json;
using System.Text.RegularExpressions;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Plugin;

internal static class GenesisQueries
{
    const int PageSize = 25;
    static ContractField Text(string name) => new(name, FieldType.String);
    static readonly ContractField WorldId = Text("world");
    static readonly ContractField Id = Text("id");
    static readonly ContractField Revision = new("revision", FieldType.Integer);
    static readonly ContractField Offset = new("offset", FieldType.Integer, false);

    internal static readonly InstitutionQuery[] All =
    [
        Query("world", "Read a Genesis world and its founding premise.", [WorldId],
            new("GenesisWorld", [Id, Text("name"), Text("premise")]),
            (db, w, args, _, ct) => Task.FromResult<object>(new { id = w.Id, name = w.Name, premise = w.Premise })),

        Query("subjects", "List subjects or search names and summaries by literal text.",
            [WorldId, new("search", FieldType.String, false), Offset],
            new("SubjectSummary", [Id, Text("name"), Text("summary"), Revision], Many: true),
            async (db, w, args, _, ct) =>
            {
                var f = Builders<Subject>.Filter;
                var filter = f.Where(x => x.WorldId == w.Id && x.Deleted == null);
                if (args.TryGetProperty("search", out var search))
                {
                    var term = search.GetString()!;
                    if (term.Length > 120 || term.Any(char.IsControl)) return new ApplicationFailure("InvalidSearch");
                    var pattern = new BsonRegularExpression(Regex.Escape(term), "i");
                    filter &= f.Regex(x => x.Name, pattern) | f.Regex(x => x.Summary, pattern);
                }
                return await db.GetCollection<Subject>("subjects").Find(filter)
                    .SortBy(x => x.Name).ThenBy(x => x.Id).Skip(Start(args)).Limit(PageSize)
                    .Project(x => new { id = x.Id, name = x.Name, summary = x.Summary, revision = x.Revision })
                    .ToListAsync(ct);
            }),

        Query("subject", "Read one subject with details and classification IDs.", [WorldId, Id],
            new("SubjectDetail", [Id, Text("name"), Text("summary"), Text("details"),
                new("classes", FieldType.Strings), Revision, new("createdByCaller", FieldType.Boolean)]),
            async (db, w, args, actor, ct) =>
            {
                var id = args.GetProperty("id").GetString();
                var subject = await db.GetCollection<Subject>("subjects")
                    .Find(x => x.WorldId == w.Id && x.Id == id && x.Deleted == null)
                    .Project<Subject>(Builders<Subject>.Projection.Exclude(x => x.Images)).FirstOrDefaultAsync(ct);
                if (subject == null) return new ApplicationFailure("Unavailable");
                return new { id = subject.Id, name = subject.Name, summary = subject.Summary,
                    details = subject.Details, classes = subject.Classes, revision = subject.Revision,
                    createdByCaller = subject.Created?.Principal == actor.PrincipalId.ToString("N") &&
                        subject.Created.Participant == actor.ParticipantId.ToString("N") };
            }),

        Query("classifications", "List subject classification names.", [WorldId, Offset],
            new("Classification", [Id, Text("name")], Many: true),
            async (db, w, args, _, ct) => await db.GetCollection<Classification>("classifications")
                .Find(x => x.WorldId == w.Id).SortBy(x => x.Id).Skip(Start(args)).Limit(PageSize)
                .Project(x => new { id = x.Id, name = x.Name }).ToListAsync(ct)),

        Query("relationship-types", "List relationship wording and symmetry.", [WorldId, Offset],
            new("RelationshipType", [Id, Text("forward"), Text("inverse"), new("symmetric", FieldType.Boolean)], Many: true),
            async (db, w, args, _, ct) => await db.GetCollection<Definition>("relationshipTypes")
                .Find(x => x.WorldId == w.Id).SortBy(x => x.Id).Skip(Start(args)).Limit(PageSize)
                .Project(x => new { id = x.Id, forward = x.Forward, inverse = x.Inverse, symmetric = x.Symmetric })
                .ToListAsync(ct)),

        Query("relationships", "List connections by subject and relationship type IDs.", [WorldId, Offset],
            new("Relationship", [Id, Text("from"), Text("to"), Text("definition")], Many: true),
            async (db, w, args, _, ct) => await db.GetCollection<Connection>("relationships")
                .Find(x => x.WorldId == w.Id).SortBy(x => x.Id).Skip(Start(args)).Limit(PageSize)
                .Project(x => new { id = x.Id, from = x.From, to = x.To, definition = x.DefinitionId })
                .ToListAsync(ct)),

        Query("questions", "List creative questions with state and subject IDs.", [WorldId, Offset],
            new("CreativeQuestion", [Id, Text("text"), Text("state"), new("subjects", FieldType.Strings), Revision], Many: true),
            async (db, w, args, _, ct) =>
            {
                var rows = await db.GetCollection<Question>("creativeQuestions")
                    .Find(x => x.WorldId == w.Id && x.Deleted == null).SortBy(x => x.Id).Skip(Start(args)).Limit(PageSize)
                    .Project<Question>(Builders<Question>.Projection.Exclude(x => x.History)).ToListAsync(ct);
                return rows.Select(x => new { id = x.Id, text = x.Text, state = x.State.ToString(),
                    subjects = x.Subjects, revision = x.Revision }).ToArray();
            }),

        Query("decisions", "Read decision history for a question ID, oldest first.", [WorldId, Id, Offset],
            new("Decision", [Text("state"), Text("answer"), Text("reason"), Text("at")], Many: true),
            async (db, w, args, _, ct) =>
            {
                var id = args.GetProperty("id").GetString();
                var question = await db.GetCollection<Question>("creativeQuestions")
                    .Find(x => x.WorldId == w.Id && x.Id == id && x.Deleted == null)
                    .Project<Question>(Builders<Question>.Projection.Slice(x => x.History, Start(args), PageSize))
                    .FirstOrDefaultAsync(ct);
                if (question == null) return new ApplicationFailure("Unavailable");
                return question.History.Select(x => new { state = x.State.ToString(), answer = x.Answer,
                    reason = x.Reason, at = x.Actor.At.ToUniversalTime().ToString("O") }).ToArray();
            })
    ];

    static int Start(JsonElement args) => args.TryGetProperty("offset", out var value) ? value.GetInt32() : 0;

    static InstitutionQuery Query(string name, string description, ContractField[] input, ResultContract output,
        Func<IMongoDatabase, World, JsonElement, QueryActor, CancellationToken, Task<object>> read)
    {
        async Task<World?> Target(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
        {
            var id = request.Arguments!.Value.GetProperty("world").GetString()!;
            var world = await WorldForgeFactory.Invocation(sp, request).FindAsync(id, ct);
            return world?.Phase == WorldPhase.Genesis && world.Id == id ? world : null;
        }

        return new(new("world-forge", new(name, description), OperationKind.Query, input, output,
            "WorldForge.Read", "World", output.Many
                ? "Genesis Reader. Up to 25 rows per page, optional zero-based offset."
                : "Genesis Reader on the requested world.",
            async (sp, request, ct) =>
            {
                if (request.Permission != "WorldForge.Read" || request.Institution != "world-forge" ||
                    request.Capability != "world-forge." + name || request.Kind != OperationKind.Query) return false;
                if (request.Arguments != null) return await Target(sp, request, ct) != null;
                return await WorldForgeFactory.HasReaderAsync(sp, request, ct);
            }),
            async (sp, request, ct) =>
            {
                var world = await Target(sp, request, ct) ?? throw new UnauthorizedAccessException();
                var args = request.Arguments!.Value;
                if (args.TryGetProperty("offset", out var offset) && (!offset.TryGetInt32(out var n) || n < 0))
                    return new ApplicationFailure("InvalidOffset");
                return await read(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge"), world, args, request.Actor, ct);
            });
    }
}
