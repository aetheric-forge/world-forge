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
    public async Task CommandsDeclareTypedInputsAndRejectDirectCallsWithoutGrants()
    {
        var actor = new QueryActor(Guid.NewGuid(), Guid.NewGuid(), "issuer", "subject", null, Guid.NewGuid());
        var factory = new WorldForgeFactory();
        using var services = new ServiceCollection().AddSingleton<IWorldCatalogue>(new Catalogue())
            .AddSingleton<IWorldPermissions>(new FixturePermissions(actor.ParticipantId, () => new(false, []), () => false))
            .BuildServiceProvider();
        foreach (var command in factory.Commands)
        {
            var contract = command.Contract;
            Assert.Contains(contract.Definition, factory.Template.Capabilities);
            Assert.Equal(OperationKind.Command, contract.Kind);
            Assert.All(contract.Input, f => Assert.Equal(f.Name switch { "expectedRevision" => FieldType.Integer, "subjects" => FieldType.Strings, "symmetric" => FieldType.Boolean, "inverse" when contract.Definition.Name == "connect-subjects" => FieldType.Boolean, _ => FieldType.String }, f.Type));
            var edit = contract.Definition.Name == "update-subject";
            if (edit)
            {
                Assert.Equal("WorldForge.Contribute", contract.Permission);
                Assert.Equal("World", contract.Scope);
                Assert.Equal(["name", "summary", "details"], contract.Input.Where(f => !f.Required).Select(f => f.Name).ToArray());
                Assert.Equal(["operationId", "id", "world", "principal", "participant", "revision"],
                    contract.Output.Fields.Select(f => f.Name).ToArray());
                Assert.Equal(FieldType.Integer, contract.Output.Fields.Last().Type);
            }
            var founding = contract.Definition.Name == "found-world";
            if (contract.Definition.Name.Contains("calendar"))
            {
                Assert.Contains(contract.Input, f => f.Required && f.Name == (contract.Definition.Name.EndsWith("-event") ? "rule" : "definition"));
                Assert.Equal("WorldForge.Contribute", contract.Permission);
            }
            else if (contract.Definition.Name is "ask-question" or "decide-question" or "define-relationship" or "connect-subjects" or "assign-classification")
            {
                Assert.Equal("WorldForge.Contribute", contract.Permission);
                Assert.Equal("World", contract.Scope);
                Assert.Equal("operationId", contract.Input.First().Name);
            }
            else Assert.Equal(edit ? new[] { "operationId", "world", "id", "expectedRevision" } : founding ? new[] { "operationId", "name", "premise" } : new[] { "operationId", "world", "name" },
                contract.Input.Where(f => f.Required).Select(f => f.Name));
            var request = new CapabilityRequest(actor, "world-forge", "world-forge." + contract.Definition.Name,
                OperationKind.Command, contract.Permission, null);
            Assert.False(await contract.AuthorizeAsync(services, request, default));
            var direct = request with { Arguments = JsonSerializer.SerializeToElement(new
                { operationId = Guid.NewGuid(), name = "Test", world = Genesis.Id(), premise = "Test" }) };
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => command.ExecuteAsync(services, direct, default));
        }
    }

    [Fact]
    public async Task GenesisDiscoveryRequiresCurrentReaderAndMatchingOperation()
    {
        var factory = new WorldForgeFactory();
        var participant = Guid.NewGuid();
        var scope = new ReaderScope(false, [Genesis.Id()]);
        using var services = new ServiceCollection().AddSingleton<IWorldCatalogue>(new Catalogue())
            .AddSingleton<IWorldPermissions>(new FixturePermissions(participant, () => scope, () => false))
            .BuildServiceProvider();
        Assert.Equal(12, factory.Commands.Count);
        Assert.Equal(13, factory.Queries.Count);
        foreach (var query in factory.Queries)
        {
            var contract = query.Contract;
            Assert.Contains(contract.Definition, factory.Template.Capabilities);
            var request = new CapabilityRequest(new(Guid.NewGuid(), participant, "issuer", "subject", null, Guid.NewGuid()),
                "world-forge", "world-forge." + contract.Definition.Name, OperationKind.Query, "WorldForge.Read", null);
            Assert.True(await contract.AuthorizeAsync(services, request, default));
            Assert.False(await contract.AuthorizeAsync(services, request with { Capability = "world-forge.unknown" }, default));
            Assert.False(await contract.AuthorizeAsync(services, request with { Kind = OperationKind.Command }, default));
            var granted = scope;
            scope = new(false, []);
            Assert.False(await contract.AuthorizeAsync(services, request, default));
            scope = granted;
        }
    }

    [Fact]
    public async Task CatalogueExposesOnlyPublicMetadata()
    {
        var factory = new WorldForgeFactory();
        var query = Assert.Single(factory.Queries, q => q.Contract.Definition.Name == "worlds");
        Assert.Contains(query.Contract.Definition, factory.Template.Capabilities);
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
