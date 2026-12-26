using MongoDB.Driver;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

// The host supplies a freshly resolved World Forge participant. This store never
// admits participants and exposes no browser or MCP administration endpoint.
public sealed class WorldGrantStore(IMongoDatabase database, TimeProvider clock)
{
    private sealed record Revocation(string Issuer, string Reason, long At);
    private sealed record Assignment(string Id, string Participant, string Role, string Scope,
        string Issuer, string Reason, string Source, long EffectiveAt, Revocation? Revoked);

    private const string Institution = "*";
    private readonly IMongoCollection<Assignment> grants = database.GetCollection<Assignment>("worldGrants");

    public async Task<bool> RecordAsync(WorldGrant grant, CancellationToken ct = default)
    {
        grant.Validate();
        var entry = new Assignment(grant.Id.ToString("N"), grant.Participant.ToString("N"),
            grant.Role.ToString(), grant.World ?? Institution, grant.Issuer.ToString("N"),
            grant.Reason, grant.Source, grant.EffectiveAt.UtcTicks, null);
        var keys = Builders<Assignment>.IndexKeys.Ascending(g => g.Participant)
            .Ascending(g => g.Role).Ascending(g => g.Scope);
        await grants.Indexes.CreateOneAsync(new CreateIndexModel<Assignment>(keys), cancellationToken: ct);
        try
        {
            await grants.InsertOneAsync(entry, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await grants.Find(g => g.Id == entry.Id).SingleAsync(ct);
            if ((existing with { Revoked = null }) != entry)
                throw new InvalidOperationException("Assignment ID already used for another decision.");
            return false;
        }
    }

    public async Task<bool> RevokeAsync(Guid id, Guid issuer, string reason, CancellationToken ct = default)
    {
        if (id == Guid.Empty || issuer == Guid.Empty || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Revocation requires an assignment, issuer and reason.");
        var key = id.ToString("N");
        var revocation = new Revocation(issuer.ToString("N"), reason, clock.GetUtcNow().UtcTicks);
        var result = await grants.UpdateOneAsync(g => g.Id == key && g.Revoked == null,
            Builders<Assignment>.Update.Set(g => g.Revoked, revocation), cancellationToken: ct);
        return result.ModifiedCount == 1;
    }

    public Task<bool> AllowsAsync(Guid participant, string operation, string? world, CancellationToken ct)
    {
        WorldRole? role = operation switch
        {
            "Read" => WorldRole.Reader,
            "Create" when world == null => WorldRole.Creator,
            "Contribute" when world != null => WorldRole.Contributor,
            _ => null
        };
        if (participant == Guid.Empty || role == null || (world != null && !WorldGrant.ValidWorld(world)))
            return Task.FromResult(false);

        var subject = participant.ToString("N");
        var name = role.Value.ToString();
        var scope = world ?? Institution;
        var now = clock.GetUtcNow().UtcTicks;
        return grants.Find(g => g.Participant == subject && g.Role == name &&
            (g.Scope == Institution || g.Scope == scope) && g.Revoked == null &&
            g.EffectiveAt > 0 && g.EffectiveAt <= now).AnyAsync(ct);
    }
}
