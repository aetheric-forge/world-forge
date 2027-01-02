using WorldForge.Web.Workspaces;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;
using Xunit;

public partial class GenesisTests
{
    [MongoFact]
    public Task GloamfordPreparationRoundTripsBetweenCampusAndBlazor() => PrepareGloamford(false);

    [MongoFact]
    public Task GloamfordPreparationContinuesFromAnExistingBaseline() => PrepareGloamford(true);

    static async Task PrepareGloamford(bool track)
    {
        await using var f = new Editing(37027);
        await f.Seed(withSubject: false);
        var world = f.WorldId;
        async Task<string> Create(string name) => TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), name },
            name: "create-subject"));
        var town = await Create("Gloamford");
        var witness = await Create("Witness");
        var bell = await Create("Hollow Bell");
        GenesisBaseline? baseline = null;
        if (track)
        {
            baseline = await new GenesisBaselineStore(f.Db, TimeProvider.System).Capture(world, Guid.NewGuid(), "fixture");
            await new RevisionAuthoring(f.Db, TimeProvider.System).Activate(baseline);
        }
        var definition = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), forward = "lives in",
            inverse = "home of", symmetric = false }, name: "define-relationship"));
        await f.Run(new { world, operationId = Guid.NewGuid(), definition, from = witness, to = town, inverse = false },
            name: "connect-subjects");
        await f.Run(new { world, operationId = Guid.NewGuid(), id = witness, expectedRevision = 1, name = "Person" },
            name: "assign-classification");
        var id = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), text = "When did it ring?",
            subjects = new[] { town, bell } }, name: "ask-question"));
        var calendar = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), name = "Local calendar",
            description = "", definition = JsonSerializer.Serialize(Cycle) }, name: "create-calendar"));
        var date = new Day(1, 1, 2);
        var rule = new EventRule(date, null, "once", null, null, null, [witness]);
        TargetOf(await f.Run(new { world, calendar, operationId = Guid.NewGuid(), name = "Dusk interview",
            summary = "", details = "", rule = JsonSerializer.Serialize(rule) }, name: "create-calendar-event"));

        var result = Assert.Single((await f.Read("", "subjects", new { world, search = "Witness", offset = 0 })).EnumerateArray());
        Assert.Equal(witness, result.GetProperty("id").GetString());
        var label = Assert.Single((await f.Read("", "classifications", new { world, offset = 0 })).EnumerateArray());
        Assert.Equal(label.GetProperty("id").GetString(), Assert.Single((await f.Read(witness)).GetProperty("classes").EnumerateArray()).GetString());
        var edge = Assert.Single((await f.Read("", "relationships", new { world, offset = 0 })).EnumerateArray());
        Assert.Equal(town, edge.GetProperty("to").GetString());
        var day = JsonSerializer.Serialize(date);
        var entry = Assert.Single((await f.Read("", "calendar-events", new { world, calendar, from = day, to = day, offset = 0 })).EnumerateArray());
        Assert.Equal("Dusk interview", entry.GetProperty("name").GetString());

        var catalogue = new MongoWorldCatalogue(f.Db);
        var access = FixturePermissions.Access(catalogue, world, Guid.NewGuid(), () => true);
        var store = new GenesisWorkspace(f.Db, access, TimeProvider.System);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<ICreativeWorkspaceFactory>(store).BuildServiceProvider();
        await using var walk = new WorkspaceWalkthrough(services, services.GetRequiredService<ILoggerFactory>());
        await walk.Investigate(world);

        var decisions = await f.Read(id, "decisions", new { world, id, offset = 0 });
        Assert.Equal(2, decisions.GetArrayLength());
        Assert.Equal("Heard at dusk", decisions[1].GetProperty("answer").GetString());
        Assert.Equal("Witness interview", decisions[1].GetProperty("reason").GetString());
        var question = Assert.Single((await f.Read("", "questions", new { world, offset = 0 })).EnumerateArray());
        Assert.Equal("Resolved", question.GetProperty("state").GetString());
        Assert.Equal(3, RevisionOf(await f.Run(new { world, operationId = Guid.NewGuid(), id, expectedRevision = 2,
            state = "Open", reason = "Second account" }, name: "decide-question")));
        Assert.Equal(3, (await store.Read(world)).Questions.Single().History.Length);
        if (baseline != null)
        {
            var log = await Recorded(f, baseline);
            Assert.Equal(8, log.Count);
            Assert.NotEqual(log[^1].Participant, log[^2].Participant);
            await AssertProjection(f, baseline);
        }
    }
}
