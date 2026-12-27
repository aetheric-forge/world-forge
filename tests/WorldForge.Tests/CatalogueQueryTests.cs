using WorldForge.Web.Persistence;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WorldForge.Web.Domain;
using WorldForge.Web.Plugin;
using Xunit;

public class CatalogueQueryTests
{
    sealed class Catalogue : IWorldCatalogue
    {
        public Task<IReadOnlyList<World>> ListAsync(string[]? ids = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<World>>([World.Found("Istren", "Private", "founder", "scheme", DateTimeOffset.UtcNow)]);
        public Task<World?> FindAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(World world, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CatalogueExposesOnlyPublicMetadata()
    {
        var factory = new WorldForgeFactory();
        var query = Assert.Single(factory.Queries);
        Assert.Equal(Assert.Single(factory.Template.Capabilities), query.Contract.Definition);
        Assert.Equal("WorldForge.Read", query.Contract.Permission);
        var participant = Guid.NewGuid();
        var reader = true;
        using var services = new ServiceCollection().AddSingleton<IWorldCatalogue>(new Catalogue())
            .AddSingleton<IWorldPermissions>(new FixturePermissions(participant, () => new(reader, []), () => false))
            .BuildServiceProvider();
        var request = new CapabilityRequest(new(Guid.NewGuid(), participant, "issuer", "subject", null, Guid.NewGuid()),
            "world-forge", "world-forge.worlds", OperationKind.Query, query.Contract.Permission, null);
        Assert.True(await query.Contract.AuthorizeAsync(services, request, default));
        request = request with { Arguments = JsonSerializer.SerializeToElement(new { }) };
        Assert.True(await query.Contract.AuthorizeAsync(services, request, default));
        reader = false;
        Assert.False(await query.Contract.AuthorizeAsync(services, request, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => query.ReadAsync(services, request, default));
        reader = true;
        var result = await query.ReadAsync(services, request, default);
        var world = Assert.Single(JsonSerializer.SerializeToElement(result).EnumerateArray());
        Assert.Equal("Istren", world.GetProperty("name").GetString());
        Assert.Equal(new[] { "id", "name", "phase" }, world.EnumerateObject().Select(p => p.Name));
    }
}
