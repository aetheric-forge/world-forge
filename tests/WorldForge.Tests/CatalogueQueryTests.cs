using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WorldForge.Web.Domain;
using WorldForge.Web.Plugin;
using Xunit;

public class CatalogueQueryTests
{
    sealed class Catalogue : IWorldCatalogue
    {
        public Task<IReadOnlyList<World>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<World>>([World.Found("Istren", "Private", "founder", "scheme", DateTimeOffset.UtcNow)]);
        public Task<World?> FindAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(World world, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CatalogueExposesOnlyPublicMetadata()
    {
        var factory = new WorldForgeFactory();
        var query = Assert.Single(factory.Queries);
        Assert.Equal(Assert.Single(factory.Template.Capabilities), query.Definition);
        Assert.Equal("campus:world:read", query.Permission);
        using var services = new ServiceCollection().AddSingleton<IWorldCatalogue>(new Catalogue()).BuildServiceProvider();
        var result = await query.ReadAsync(services, new(Guid.NewGuid(), Guid.NewGuid(), "issuer", "subject", null, Guid.NewGuid()), default);
        var world = Assert.Single(JsonSerializer.SerializeToElement(result).EnumerateArray());
        Assert.Equal("Istren", world.GetProperty("name").GetString());
        Assert.Equal(new[] { "id", "name", "phase" }, world.EnumerateObject().Select(p => p.Name));
    }
}
