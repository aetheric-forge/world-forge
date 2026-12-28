using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

public sealed record ReaderScope(bool All, string[] Worlds)
{
    public bool Any => All || Worlds.Length != 0;
}

public interface IWorldPermissions
{
    Task<ReaderScope> ContributorsAsync(Guid participant, CancellationToken ct);
    Task<ReaderScope> ReadersAsync(Guid participant, CancellationToken ct);
    Task<bool> AllowsAsync(Guid participant, string operation, string? world, CancellationToken ct);
}

// Browser callers are resolved anew per operation. A Campus caller is valid only
// for the invocation in which the host verified participation.
public sealed class WorldAccess(IWorldCatalogue catalogue, IWorldPermissions permissions,
    Func<CancellationToken, Task<QueryActor>> resolve, string? verifiedScheme = null)
{
    internal static WorldAccess ForInvocation(IWorldCatalogue catalogue, IWorldPermissions permissions,
        CapabilityRequest request)
    {
        if (request.Institution != "world-forge") throw new UnauthorizedAccessException();
        return new(catalogue, permissions, _ => Task.FromResult(request.Actor),
            request.Kind == OperationKind.Command && request.Capability == "world-forge.found-world"
                ? "CampusBearer" : null);
    }

    async Task<QueryActor> Caller(CancellationToken ct)
    {
        var actor = await resolve(ct);
        if (actor.PrincipalId == Guid.Empty || actor.ParticipantId == Guid.Empty ||
            string.IsNullOrWhiteSpace(actor.Issuer) || string.IsNullOrWhiteSpace(actor.Subject))
            throw new UnauthorizedAccessException();
        return actor;
    }

    internal async Task<ReaderScope> Scope(CancellationToken ct) =>
        await permissions.ReadersAsync((await Caller(ct)).ParticipantId, ct);

    public async Task<IReadOnlyList<World>> ListAsync(CancellationToken ct = default)
    {
        var scope = await Scope(ct);
        if (!scope.Any) throw new UnauthorizedAccessException();
        return await catalogue.ListAsync(scope.All ? null : scope.Worlds, ct);
    }

    async Task<(QueryActor Actor, World? World)> Target(string id, CancellationToken ct)
    {
        var actor = await Caller(ct);
        if (!WorldGrant.ValidWorld(id) || !await permissions.AllowsAsync(actor.ParticipantId, "Read", id, ct))
            return (actor, null);
        return (actor, await catalogue.FindAsync(id, ct));
    }

    public async Task<World?> FindAsync(string id, CancellationToken ct = default) =>
        (await Target(id, ct)).World;

    internal async Task<bool> CanContribute(string? target, CancellationToken ct)
    {
        if (target != null)
        {
            var (actor, world) = await Target(target, ct);
            return world?.Phase == WorldPhase.Genesis &&
                await permissions.AllowsAsync(actor.ParticipantId, "Contribute", target, ct);
        }

        var participant = (await Caller(ct)).ParticipantId;
        var writers = await permissions.ContributorsAsync(participant, ct);
        if (!writers.Any) return false;
        var readers = await permissions.ReadersAsync(participant, ct);
        var ids = writers.All ? (readers.All ? null : readers.Worlds)
            : readers.All ? writers.Worlds : writers.Worlds.Intersect(readers.Worlds).ToArray();
        return ids is not { Length: 0 } && await catalogue.HasGenesisAsync(ids, ct);
    }

    internal async Task<QueryActor?> GenesisContributor(string id, CancellationToken ct)
    {
        var (actor, world) = await Target(id, ct);
        if (world?.Phase != WorldPhase.Genesis) throw new UnauthorizedAccessException();
        return await permissions.AllowsAsync(actor.ParticipantId, "Contribute", id, ct)
            ? actor : null;
    }

    internal async Task<bool> CanFound(CancellationToken ct) =>
        await CanFound(await Caller(ct), ct);

    async Task<bool> CanFound(QueryActor actor, CancellationToken ct) =>
        !string.IsNullOrWhiteSpace(verifiedScheme) &&
        await permissions.AllowsAsync(actor.ParticipantId, "Read", null, ct) &&
        await permissions.AllowsAsync(actor.ParticipantId, "Create", null, ct);

    // Founding retains the original institution-wide Reader prerequisite.
    internal async Task<string> FoundAsync(string name, string premise, TimeProvider clock,
        CancellationToken ct = default, string? creationId = null)
    {
        var actor = await Caller(ct);
        if (!await CanFound(actor, ct)) throw new UnauthorizedAccessException();
        var world = World.Found(name, premise, actor.Subject, verifiedScheme!, clock.GetUtcNow()) with
        {
            FounderPrincipal = actor.PrincipalId.ToString("N"),
            FounderParticipant = actor.ParticipantId.ToString("N"),
            FounderIssuer = actor.Issuer
        };
        if (creationId != null) world = world with { Id = creationId };
        await catalogue.AddAsync(world, ct);
        return world.Id;
    }
}
