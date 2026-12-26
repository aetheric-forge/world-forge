using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using System.Text.Json;
using WorldForge.Web.Domain;

namespace WorldForge.Web.Persistence;

// Root administrators may have no Campus binding or institutional assignment.
public sealed class WorldGrantAdministration(AuthenticationStateProvider authentication,
    IAuthorizationService authorization, WorldGrantStore store)
{
    private async Task<string> IssuerAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        if (user.Identities.ToArray() is not [{ IsAuthenticated: true } identity] ||
            !(await authorization.AuthorizeAsync(user, "WorldForge.Administer")).Succeeded ||
            identity.FindAll("forge:identity-scheme").ToArray() is not [{ Value: "OpenIdConnect" }] ||
            identity.FindAll("forge:issuer").ToArray() is not [var issuer] ||
            identity.FindAll("sub").ToArray() is not [var subject] ||
            string.IsNullOrWhiteSpace(issuer.Value) || string.IsNullOrWhiteSpace(subject.Value))
            throw new UnauthorizedAccessException();

        return "oidc:" + JsonSerializer.Serialize(new[] { issuer.Value, subject.Value });
    }

    public async Task<bool> RecordAsync(WorldGrant grant, CancellationToken ct = default) =>
        await store.RecordAsync(grant, await IssuerAsync(), ct);

    public async Task<bool> RevokeAsync(Guid id, string reason, CancellationToken ct = default) =>
        await store.RevokeAsync(id, await IssuerAsync(), reason, ct);
}
