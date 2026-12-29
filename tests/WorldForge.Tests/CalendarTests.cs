using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorldForge.Web.Pages;
using WorldForge.Web.Persistence;
using System.Text.Json;
using WorldForge.Web.Domain;
using Xunit;

public partial class GenesisTests
{
    static readonly CalendarDefinition Cycle = new(["A","B","C","D","E"], [new("Long",4), new("Short",2)],
        "Landing", 1, 3, [new("Wet",2,2,1,2)]);

    [Fact]
    public void ContinuousWeekAndSignedYears()
    {
        Cycle.Validate();
        var eras = Cycle with { SkipYearZero = true };
        Assert.Equal(new Day(1,1,1), eras.Move(new(-1,2,1), 1));
        Assert.Equal(new Day(-1,2,1), eras.Move(new(1,1,1), -1));
        Assert.Equal(-1, eras.Ordinal(new(-1,2,2)));
        Assert.Throws<ArgumentException>(() => eras.Ordinal(new(0,1,1)));
        Assert.Equal(6, Cycle.YearLength());
        Assert.Equal(2, Cycle.Weekday(new(1,2,1)));
        Assert.Equal(4, Cycle.Weekday(new(2,1,1)));
        Assert.Equal(2, Cycle.Weekday(new(0,2,2)));
        Assert.Equal(new Day(0,2,1), Cycle.Move(new(1,1,1), -1));
        Assert.Equal(new Day(2,1,1), Cycle.Move(new(1,2,1), 1));
        Assert.Throws<ArgumentException>(() => Cycle.Ordinal(new(1,2,3)));
        Assert.Throws<ArgumentException>(() => (Cycle with { Weekdays = [] }).Validate());
        Assert.Throws<ArgumentException>(() => (Cycle with { Seasons = [new("Bad",1,1,2,3)] }).Validate());
        Assert.Throws<ArgumentException>(() => Cycle.Range(new(2,1,1), new(1,1,1)).ToArray());
    }

    [Fact]
    public void RecurrenceSkipsShortMonthsAndRespectsBounds()
    {
        var days = Cycle.Range(new(1,1,1), new(2,2,2)).ToArray();
        var once = new EventRule(days[1], null, "once", null, null, null, []);
        Day[] Expand(EventRule rule)
        {
            rule.Validate(Cycle);
            return days.Where(x => rule.Applies(Cycle, x)).ToArray();
        }
        Assert.Equal([days[1]], Expand(once));
        Assert.Equal(days[1..4], Expand(once with { End = days[3] }));
        Assert.Equal([days[5]], Expand(once with { Frequency = "weekly", Weekday = 3, End = days[9] }));
        Assert.Equal([days[3], days[9]], Expand(once with { Frequency = "monthly", Date = 4 }));
        Assert.Equal([days[4], days[10]], Expand(once with { Frequency = "annual", Month = 2, Date = 1 }));
        Assert.Throws<ArgumentException>(() => Expand(once with { Frequency = "annual", Month = 2, Date = 3 }));
        Assert.Throws<ArgumentException>(() => Expand(once with { Frequency = "weekly", Weekday = 6 }));
        Assert.Throws<ArgumentException>(() => Expand(once with { End = days[0] }));
    }

    [MongoFact]
    public async Task CalendarPanelRendersGridAndProtectsLinkedSubjects()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var create = new { world, operationId = Guid.NewGuid(), name = "Cycle", description = "", definition = JsonSerializer.Serialize(Cycle) };
        var calendar = JsonSerializer.SerializeToElement(await f.Run(create, name:"create-calendar")).GetProperty("id").GetString();
        var rule = new EventRule(new(1,1,1), null, "once", null, null, null, [f.Id]);
        var add = new { world, calendar, operationId = Guid.NewGuid(), name = "Gathering", summary = "", details = "", rule = JsonSerializer.Serialize(rule) };
        var id = JsonSerializer.SerializeToElement(await f.Run(add, name:"create-calendar-event")).GetProperty("id").GetString();
        var access = new WorldAccess(new MongoWorldCatalogue(f.Db),
            new FixturePermissions(f.Actor.ParticipantId, () => new(true, []), () => f.Writer), _ => Task.FromResult(f.Actor));
        var store = new GenesisWorkspace(f.Db, access, TimeProvider.System);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store).BuildServiceProvider();
        async Task<string> Panel()
        {
            await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<CalendarPanel>(ParameterView.FromDictionary(
                    new Dictionary<string,object?> { ["World"] = world }))).ToHtmlString());
        }
        var html = await Panel();
        Assert.Contains("repeat(5,", html);
        Assert.Contains("Gathering", html);
        Assert.Contains("Edit calendar", html);
        f.Writer = false;
        Assert.DoesNotContain("New event", await Panel());
        f.Writer = true;
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteSubject(world, f.Id, 1));
        var remove = new { world, calendar, id, operationId = Guid.NewGuid(), expectedRevision = 1,
            add.name, add.summary, add.details, rule = JsonSerializer.Serialize(rule with { Subjects = [] }) };
        Assert.Equal(2, RevisionOf(await f.Run(remove, name:"update-calendar-event")));
        await store.DeleteSubject(world, f.Id, 1);
        Assert.NotNull((await f.Current()).Deleted);
    }

    [MongoFact]
    public async Task CalendarCommandsProtectSeriesAndReceipts()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        string Json(object value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        string Id(object receipt) => JsonSerializer.SerializeToElement(receipt).GetProperty("id").GetString()!;
        var create = new { world, operationId = Guid.NewGuid(), name = "Cycle", description = "", definition = Json(Cycle) };
        var calendar = Id(await f.Run(create, name:"create-calendar"));
        Assert.Equal(calendar, Id(await f.Run(create, name:"create-calendar")));
        var rule = new EventRule(new(1,1,1), null, "monthly", null, null, 4, [f.Id]);
        var add = new { world, calendar, operationId = Guid.NewGuid(), name = "Market", summary = "", details = "", rule = Json(rule) };
        var retries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => f.Run(add, name:"create-calendar-event")));
        var id = Assert.Single(retries.Select(Id).Distinct());
        var edit = new { world, calendar, id, operationId = Guid.NewGuid(), expectedRevision = 1,
            name = "Fair", summary = "", details = "**Fair**", rule = Json(rule) };
        Assert.Equal(2, RevisionOf(await f.Run(edit, name:"update-calendar-event")));
        Assert.Equal(2, RevisionOf(await f.Run(edit, name:"update-calendar-event")));
        Error("OperationConflict", await f.Run(edit with { name = "Other" }, name:"update-calendar-event"));
        Error("RevisionConflict", await f.Run(edit with { operationId = Guid.NewGuid() }, name:"update-calendar-event"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(edit, f.Actor with { ParticipantId = Guid.NewGuid() }, "update-calendar-event"));
        var change = new { world, id = calendar, operationId = Guid.NewGuid(), expectedRevision = 1,
            create.name, create.description, definition = Json(Cycle with { Months = [new("Long",3),new("Short",2)] }) };
        Error("MigrationRequired", await f.Run(change, name:"update-calendar"));
        Assert.Equal(2, RevisionOf(await f.Run(change with { definition = create.definition, name = "New" }, name:"update-calendar")));
        var input = new { world, calendar, from = Json(rule.Start), to = Json(new Day(2,2,2)) };
        var rows = await f.Read(id,"calendar-events",input);
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(Json(new Day(2,1,4)),rows[1].GetProperty("occurrence").GetString());
        Assert.Equal("Fair", (await f.Read(id,"calendar-event")).GetProperty("name").GetString());
        Assert.Equal(6, (await f.Read(calendar,"calendar")).GetProperty("daysPerYear").GetInt32());
        var other = World.Found("Other","Test","actor","fixture",DateTimeOffset.UtcNow);
        await new WorldForge.Web.Persistence.MongoWorldCatalogue(f.Db).AddAsync(other);
        Error("Unavailable", await f.Run(add with { world = other.Id }, name:"create-calendar-event"));
        var foreign = (await f.Current()) with { Id = Genesis.Id(), WorldId = other.Id };
        await f.Subjects.InsertOneAsync(foreign);
        Error("InvalidInput", await f.Run(add with { operationId = Guid.NewGuid(),
            rule = Json(rule with { Subjects = [foreign.Id] }) }, name:"create-calendar-event"));
        Assert.Equal(1, (await f.Current()).CalendarLinks);
        f.Writer = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(create, name:"create-calendar"));
        f.Reader = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Read(calendar,"calendar"));
    }
}
