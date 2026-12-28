using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;

internal sealed class FixturePermissions(Guid participant, Func<ReaderScope> readers, Func<bool> edit)
    : IWorldPermissions
{
    public Task<ReaderScope> ContributorsAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(new ReaderScope(id == participant && edit(), []));

    public Task<ReaderScope> ReadersAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(id == participant ? readers() : new ReaderScope(false, []));

    public async Task<bool> AllowsAsync(Guid id, string operation, string? world, CancellationToken ct)
    {
        var scope = await ReadersAsync(id, ct);
        return id == participant && (operation switch
        {
            "Read" => scope.All || scope.Worlds.Contains(world),
            "Contribute" => edit(),
            _ => false
        });
    }

    public static WorldAccess Access(IWorldCatalogue catalogue, string world, Guid principal, Func<bool> edit)
    {
        var id = Guid.NewGuid();
        return new(catalogue, new FixturePermissions(id, () => new(false, [world]), edit),
            _ => Task.FromResult(new QueryActor(principal, id, "issuer", "subject", null, Guid.NewGuid())));
    }
}
