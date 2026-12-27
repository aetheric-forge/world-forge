using System.Security.Claims;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;

namespace WorldForge.Web.Plugin;

internal static class BrowserAccess
{
    public static WorldAccess Create(IServiceProvider services)
    {
        var auth = services.GetRequiredService<AuthenticationStateProvider>();
        var caller = services.GetRequiredKeyedService<Func<ClaimsPrincipal, CancellationToken, Task<QueryActor>>>(
            "WorldForge.Caller");
        // HumanOnboarding.Session validates the OpenIdConnect scheme before
        // WorldForge.Caller resolves the external subject and participation.
        return new(services.GetRequiredService<IWorldCatalogue>(), services.GetRequiredService<IWorldPermissions>(),
            async ct => await caller((await auth.GetAuthenticationStateAsync()).User, ct), "OpenIdConnect");
    }
}
