namespace WorldForge.Web.Domain;

public enum WorldRole { Reader, Creator, Contributor }

// A reviewed decision has a stable ID across retries. A new decision needs a new ID.
public sealed record WorldGrant(Guid Id, Guid Participant, WorldRole Role, string? World,
    Guid Issuer, string Reason, string Source, DateTimeOffset EffectiveAt)
{
    public void Validate()
    {
        if (Id == Guid.Empty || Participant == Guid.Empty || Issuer == Guid.Empty ||
            string.IsNullOrWhiteSpace(Reason) || string.IsNullOrWhiteSpace(Source) ||
            EffectiveAt == default || !Enum.IsDefined(Role) ||
            (World != null && (Role == WorldRole.Creator || !ValidWorld(World))))
            throw new ArgumentException("Invalid World Forge assignment.");
    }

    public static bool ValidWorld(string world) =>
        Guid.TryParseExact(world, "N", out var id) && id != Guid.Empty && id.ToString("N") == world;
}
