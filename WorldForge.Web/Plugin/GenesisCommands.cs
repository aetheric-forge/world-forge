using System.Security.Cryptography;
using System.Text;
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
        bool founding = name == "found-world";
        async Task<bool> Allowed(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
        {
            if (request.Institution != "world-forge" || request.Capability != "world-forge." + name ||
                request.Kind != OperationKind.Command || request.Permission != "WorldForge." + permission)
                return false;
            var access = WorldForgeFactory.Invocation(sp, request);
            if (founding) return await access.CanFound(ct);
            return await access.CanContribute(request.Arguments?.GetProperty("world").GetString(), ct);
        }

        async Task<object> Execute(IServiceProvider sp, CapabilityRequest request, CancellationToken ct)
        {
            if (request.Arguments is not { } args || !await Allowed(sp, request, ct))
                throw new UnauthorizedAccessException();
            var operationId = args.GetProperty("operationId").GetString();
            if (!Guid.TryParseExact(operationId, "D", out var operation) || operation == Guid.Empty)
                return new ApplicationFailure("InvalidOperationId");
            var actor = request.Actor;
            var world = founding ? null : args.GetProperty("world").GetString();
            // Mongo's unique _id is the atomic replay boundary. Transport correlation changes on retries.
            var key = $"{actor.PrincipalId:N}/{actor.ParticipantId:N}/{name}/{world}/{operation:N}";
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            var access = WorldForgeFactory.Invocation(sp, request);
            var clock = sp.GetRequiredService<TimeProvider>();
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
            new("CreationReceipt", [Text("operationId"), Text("id"), Text("world"), Text("principal"), Text("participant")]),
            "WorldForge." + permission, scope, constraints, Allowed), Execute);
    }
}
