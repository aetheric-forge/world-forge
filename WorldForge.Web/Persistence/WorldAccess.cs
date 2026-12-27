using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

public sealed record ReaderScope(bool All, string[] Worlds)
{
    public bool Any => All || Worlds.Length != 0;
}

public interface IWorldPermissions
{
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
        return new(catalogue, permissions, _ => Task.FromResult(request.Actor));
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

    internal async Task<Guid?> GenesisContributor(string id, CancellationToken ct)
    {
        var (actor, world) = await Target(id, ct);
        if (world?.Phase != WorldPhase.Genesis) throw new UnauthorizedAccessException();
        return await permissions.AllowsAsync(actor.ParticipantId, "Contribute", id, ct)
            ? actor.PrincipalId : null;
    }

    // Founding retains the original institution-wide Reader prerequisite.
    internal async Task<string> FoundAsync(string name, string premise, TimeProvider clock,
        CancellationToken ct = default)
    {
        var actor = await Caller(ct);
        if (string.IsNullOrWhiteSpace(verifiedScheme) ||
            !await permissions.AllowsAsync(actor.ParticipantId, "Read", null, ct) ||
            !await permissions.AllowsAsync(actor.ParticipantId, "Create", null, ct))
            throw new UnauthorizedAccessException();
        var world = World.Found(name, premise, actor.Subject, verifiedScheme, clock.GetUtcNow());
        await catalogue.AddAsync(world, ct);
        return world.Id;
    }
}
