namespace WorldForge.Web.Domain;

/// <summary>World identity is independent of campaigns, games, and its founder.</summary>
public sealed record World
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Premise { get; init; }
    public required string FounderSubject { get; init; }
    public required string FounderScheme { get; init; }
    public required DateTime FoundedAtUtc { get; init; }
    public string? FounderPrincipal { get; init; }
    public string? FounderParticipant { get; init; }
    public string? FounderIssuer { get; init; }
    public WorldPhase Phase { get; init; } = WorldPhase.Genesis;

    public static World Found(string name, string premise, string subject, string scheme, DateTimeOffset now)
    {
        name = name.Trim();
        premise = premise.Trim();
        if (name.Length is < 1 or > 120)
            throw new ArgumentException("Give the world a name of 1–120 characters.");
        if (premise.Length is < 1 or > 4000)
            throw new ArgumentException("Describe the world's founding premise in 1–4000 characters.");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(scheme))
            throw new ArgumentException("A verified founder identity is required.");
        return new World
        {
            Id = Guid.NewGuid().ToString("N"), Name = name, Premise = premise,
            FounderSubject = subject, FounderScheme = scheme, FoundedAtUtc = now.UtcDateTime
        };
    }
}

public enum WorldPhase { Genesis, Incubation, Emergence, Continuity }

public interface IWorldCatalogue
{
    Task<IReadOnlyList<World>> ListAsync(string[]? ids = null, CancellationToken ct = default);
    async Task<bool> HasGenesisAsync(string[]? ids, CancellationToken ct) =>
        (await ListAsync(ids, ct)).Any(w => w.Phase == WorldPhase.Genesis);
    Task<World?> FindAsync(string id, CancellationToken ct = default);
    Task AddAsync(World world, CancellationToken ct = default);
}
