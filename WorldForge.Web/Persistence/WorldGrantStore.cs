using MongoDB.Driver;
using WorldForge.Web.Domain;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldForge.Tests")]

namespace WorldForge.Web.Persistence;

// The host supplies a freshly resolved World Forge participant. This store never
// admits participants and exposes no browser or MCP administration endpoint.
public sealed class WorldGrantStore(IMongoDatabase database, TimeProvider clock) : IWorldPermissions
{
    private sealed record Revocation(string Issuer, string Reason, long At);
    private sealed record Assignment(string Id, string Participant, string Role, string Scope,
        string Issuer, string Reason, string Source, long EffectiveAt, Revocation? Revoked);

    private const string Institution = "*";
    private readonly IMongoCollection<Assignment> grants = database.GetCollection<Assignment>("worldGrants");

    internal Task<bool> RecordAsync(WorldGrant grant, Guid issuer, CancellationToken ct = default) =>
        RecordAsync(grant, ParticipantIssuer(issuer), ct);

    private static string ParticipantIssuer(Guid id) => id != Guid.Empty ? id.ToString("N")
        : throw new ArgumentException("A verified issuer is required.");

    internal async Task<bool> RecordAsync(WorldGrant grant, string issuer, CancellationToken ct)
    {
        grant.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        var entry = new Assignment(grant.Id.ToString("N"), grant.Participant.ToString("N"),
            grant.Role.ToString(), grant.World ?? Institution, issuer,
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

    internal Task<bool> RevokeAsync(Guid id, Guid issuer, string reason, CancellationToken ct = default) =>
        RevokeAsync(id, ParticipantIssuer(issuer), reason, ct);

    internal async Task<bool> RevokeAsync(Guid id, string issuer, string reason, CancellationToken ct)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Revocation requires an assignment, issuer and reason.");
        var key = id.ToString("N");
        var revocation = new Revocation(issuer, reason, clock.GetUtcNow().UtcTicks);
        var result = await grants.UpdateOneAsync(g => g.Id == key && g.Revoked == null,
            Builders<Assignment>.Update.Set(g => g.Revoked, revocation), cancellationToken: ct);
        return result.ModifiedCount == 1;
    }

    IFindFluent<Assignment, Assignment> Effective(Guid participant, WorldRole role)
    {
        var subject = participant.ToString("N");
        var name = role.ToString();
        var now = clock.GetUtcNow().UtcTicks;
        return grants.Find(g => g.Participant == subject && g.Role == name && g.Revoked == null &&
            g.EffectiveAt > 0 && g.EffectiveAt <= now);
    }

    public Task<ReaderScope> ReadersAsync(Guid participant, CancellationToken ct) =>
        ScopeAsync(participant, WorldRole.Reader, ct);

    public Task<ReaderScope> ContributorsAsync(Guid participant, CancellationToken ct) =>
        ScopeAsync(participant, WorldRole.Contributor, ct);

    async Task<ReaderScope> ScopeAsync(Guid participant, WorldRole role, CancellationToken ct)
    {
        if (participant == Guid.Empty) return new(false, []);
        var scopes = await Effective(participant, role)
            .Project(g => g.Scope).ToListAsync(ct);
        return scopes.Contains(Institution) ? new(true, [])
            : new(false, scopes.Where(WorldGrant.ValidWorld).Distinct().ToArray());
    }

    public Task<bool> AllowsAsync(Guid participant, string operation, string? world, CancellationToken ct)
    {
        if (operation == "Browse" && world == null) return CanBrowse();
        async Task<bool> CanBrowse() => (await ReadersAsync(participant, ct)).Any;

        WorldRole? role = operation switch
        {
            "Read" => WorldRole.Reader,
            "Create" when world == null => WorldRole.Creator,
            "Contribute" when world != null => WorldRole.Contributor,
            _ => null
        };
        if (participant == Guid.Empty || role == null || (world != null && !WorldGrant.ValidWorld(world)))
            return Task.FromResult(false);

        var effective = Effective(participant, role.Value);
        var scope = world ?? Institution;
        effective.Filter &= Builders<Assignment>.Filter.Where(g => g.Scope == Institution || g.Scope == scope);
        return effective.AnyAsync(ct);
    }
}
