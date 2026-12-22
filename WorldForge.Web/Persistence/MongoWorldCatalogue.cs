using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

public sealed class MongoWorldCatalogue(IMongoDatabase database) : IWorldCatalogue
{
    private readonly IMongoCollection<World> worlds = database.GetCollection<World>("worlds");

    public async Task<IReadOnlyList<World>> ListAsync(CancellationToken ct = default) =>
        await worlds.Find(FilterDefinition<World>.Empty)
            .SortByDescending(world => world.FoundedAtUtc).ThenBy(world => world.Id).ToListAsync(ct);

    public Task<World?> FindAsync(string id, CancellationToken ct = default) =>
        worlds.Find(world => world.Id == id).FirstOrDefaultAsync(ct)!;

    public Task AddAsync(World world, CancellationToken ct = default) =>
        worlds.InsertOneAsync(world, cancellationToken: ct);
}
