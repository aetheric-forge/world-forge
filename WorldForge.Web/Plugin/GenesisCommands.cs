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

    static InstitutionCommand Command(string name, string description, string permission, string scope,
        string constraints, ContractField[] fields)
    {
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
            if (!editing) return true;
            if (!args.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return false;
            var db = sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge");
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
                    await workspace.SaveSubject(world!, id, 0, title,
                        args.TryGetProperty("summary", out var summary) ? summary.GetString()! : "", []);
                }
                return new { operationId, id, world = world ?? id,
                    principal = actor.PrincipalId.ToString("N"), participant = actor.ParticipantId.ToString("N") };
            }
            catch (SubmissionConflictException) { return new ApplicationFailure("OperationConflict", true); }
            catch (ArgumentException) { return new ApplicationFailure("InvalidInput"); }
        }

        return new(new("world-forge", new(name, description), OperationKind.Command, fields,
            editing ? new("UpdateReceipt", [Text("operationId"), Text("id"), Text("world"), Text("principal"),
                Text("participant"), new("revision", FieldType.Integer)]) :
            new("CreationReceipt", [Text("operationId"), Text("id"), Text("world"), Text("principal"), Text("participant")]),
            "WorldForge." + permission, scope, constraints, Allowed), Execute);
    }
}
