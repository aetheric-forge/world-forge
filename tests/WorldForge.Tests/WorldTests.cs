using WorldForge.Web.Domain;
using WorldForge.Web.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public class WorldTests
{
    [Fact]
    public void FoundingProducesIndependentIdentityAndProvenance()
    {
        var now = DateTimeOffset.Parse("2026-12-22T13:00:00Z");
        var world = World.Found("  Aster  ", "  An ocean of stars.  ", "founder", "Keycloak", now);
        var other = World.Found(world.Name, world.Premise, "founder", "Keycloak", now);
        Assert.Equal("Aster", world.Name);
        Assert.Equal("An ocean of stars.", world.Premise);
        Assert.Equal("founder", world.FounderSubject);
        Assert.Equal("Keycloak", world.FounderScheme);
        Assert.Equal(now.UtcDateTime, world.FoundedAtUtc);
        Assert.Equal(WorldPhase.Genesis, world.Phase);
        Assert.NotEqual(world.Id, other.Id);
        Assert.True(Guid.TryParseExact(world.Id, "N", out _));
    }

    [Theory]
    [InlineData("", "premise", "founder", "Keycloak")]
    [InlineData("name", "", "founder", "Keycloak")]
    [InlineData("name", "premise", "", "Keycloak")]
    [InlineData("name", "premise", "founder", "")]
    public void FoundingRejectsMissingRequiredFields(string name, string premise, string subject, string scheme) =>
        Assert.Throws<ArgumentException>(() => World.Found(name, premise, subject, scheme, DateTimeOffset.UtcNow));

    [Fact]
    public void FoundingRejectsExcessiveInput()
    {
        Assert.Throws<ArgumentException>(() => World.Found(new string('a', 121), "premise", "founder", "Keycloak", DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => World.Found("name", new string('x', 4001), "founder", "Keycloak", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void WorldForgeRefusesToInheritPlatformCredentials()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["WorldForge:MongoDb:Host"] = "localhost", ["WorldForge:MongoDb:DatabaseName"] = "worlds",
            ["MongoDb:Username"] = "root", ["MongoDb:Password"] = "test-secret"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => new WorldForgeFactory().ConfigureWebServices(new ServiceCollection(), config, _ => null));
    }
}
