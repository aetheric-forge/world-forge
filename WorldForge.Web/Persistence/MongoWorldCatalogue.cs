using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

public sealed class MongoWorldCatalogue(IMongoDatabase database) : IWorldCatalogue
{
    private readonly IMongoCollection<World> worlds = database.GetCollection<World>("worlds");

    public async Task<IReadOnlyList<World>> ListAsync(string[]? ids = null, CancellationToken ct = default) =>
        await worlds.Find(ids == null ? FilterDefinition<World>.Empty : Builders<World>.Filter.In(w => w.Id, ids))
            .SortByDescending(world => world.FoundedAtUtc).ThenBy(world => world.Id).ToListAsync(ct);

    public Task<bool> HasGenesisAsync(string[]? ids, CancellationToken ct)
    {
        var filter = Builders<World>.Filter.Eq(w => w.Phase, WorldPhase.Genesis);
        if (ids != null) filter &= Builders<World>.Filter.In(w => w.Id, ids);
        return worlds.Find(filter).AnyAsync(ct);
    }

    public Task<World?> FindAsync(string id, CancellationToken ct = default) =>
        worlds.Find(world => world.Id == id).FirstOrDefaultAsync(ct)!;

    public async Task AddAsync(World world, CancellationToken ct = default)
    {
        try { await worlds.InsertOneAsync(world, cancellationToken: ct); }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var previous = await FindAsync(world.Id, ct);
            if (previous == null) throw;
            if (world.FounderParticipant == null || previous.FounderParticipant != world.FounderParticipant ||
                previous.FounderPrincipal != world.FounderPrincipal || previous.Name != world.Name ||
                previous.Premise != world.Premise)
                throw new SubmissionConflictException();
        }
    }
}
