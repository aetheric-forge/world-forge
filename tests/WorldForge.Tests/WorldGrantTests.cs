using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WorldForge.Web.Plugin;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using Xunit;

public class WorldGrantTests
{
    static readonly Guid Member = Guid.NewGuid();
    static readonly Guid Issuer = Guid.NewGuid();
    static readonly string World = Guid.NewGuid().ToString("N");
    static WorldGrant Grant(WorldRole role, string? world = null) =>
        new(Guid.NewGuid(), Member, role, world, Issuer, "Reviewed", "migration", DateTimeOffset.UtcNow);

    [Fact]
    public void RejectsAmbiguousAssignments()
    {
        var grant = Grant(WorldRole.Reader);
        foreach (var invalid in new[] { grant with { Id = Guid.Empty }, grant with { Participant = Guid.Empty },
            grant with { Reason = " " }, grant with { Source = "" }, grant with { Issuer = Guid.Empty },
            grant with { Role = (WorldRole)99 }, grant with { World = "*" }, grant with { World = "" },
            grant with { World = Guid.Empty.ToString("N") }, Grant(WorldRole.Creator, World) })
            Assert.Throws<ArgumentException>(invalid.Validate);
    }

    sealed class MongoFact : FactAttribute
    {
        public MongoFact()
        {
            if (Environment.GetEnvironmentVariable("WORLD_GRANTS_TEST_MONGO") != "1")
                Skip = "Requires disposable MongoDB on loopback port 37029.";
        }
    }

    [MongoFact]
    public async Task GrantsAreIndependentScopedAndReplaySafe()
    {
        using var client = new MongoClient("mongodb://127.0.0.1:37029/?directConnection=true&serverSelectionTimeoutMS=5000");
        var database = client.GetDatabase("test_grants_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection().AddSingleton(TimeProvider.System);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["WorldForge:MongoDb:Host"] = "localhost", ["WorldForge:MongoDb:DatabaseName"] = "fixture",
                ["WorldForge:MongoDb:Username"] = "fixture", ["WorldForge:MongoDb:Password"] = "fixture"
            }).Build();
            new WorldForgeFactory().ConfigureWebServices(services, config, _ => null);
            services.AddKeyedSingleton<IMongoDatabase>("WorldForge", database);
            using var provider = services.BuildServiceProvider();
            var store = provider.GetRequiredService<WorldGrantStore>();
            var allows = provider.GetRequiredKeyedService<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
                "WorldForge.Allows");
            Task<bool> Can(string action, string? world = null) => allows(Member, action, world, default);
            Assert.False(await Can("Read"));
            var scoped = Grant(WorldRole.Contributor, World);
            Assert.True(await store.RecordAsync(scoped));
            Assert.False(await store.RecordAsync(scoped));
            Assert.True(await Can("Contribute", World));
            Assert.False(await Can("Contribute", Guid.NewGuid().ToString("N")));
            Assert.False(await Can("Read", World));
            Assert.False(await Can("Create"));
            Assert.False(await store.AllowsAsync(Guid.NewGuid(), "Contribute", World, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(scoped with { World = null }));
            Assert.True(await store.RevokeAsync(scoped.Id, Issuer, "Withdrawn"));
            Assert.False(await store.RevokeAsync(scoped.Id, Issuer, "Retry"));
            Assert.False(await store.RecordAsync(scoped));
            Assert.False(await Can("Contribute", World));
            await store.RecordAsync(Grant(WorldRole.Reader, World));
            Assert.True(await Can("Read", World));
            Assert.False(await Can("Read"));
            await store.RecordAsync(Grant(WorldRole.Creator) with { EffectiveAt = DateTimeOffset.UtcNow.AddDays(1) });
            Assert.False(await Can("Create"));
            await store.RecordAsync(Grant(WorldRole.Creator));
            Assert.True(await Can("Create"));
            Assert.False(await Can("Read"));
            Assert.False(await Can("Contribute", World));
            await store.RecordAsync(Grant(WorldRole.Reader));
            await store.RecordAsync(Grant(WorldRole.Contributor));
            Assert.True(await Can("Read"));
            Assert.True(await Can("Contribute", Guid.NewGuid().ToString("N")));
            Assert.False(await Can("Contribute"));
            Assert.False(await Can("Contribute", "*"));
            Assert.False(await Can("Create", World));
            Assert.False(await Can("GM", World));
        }
        finally { await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName); }
    }
}
