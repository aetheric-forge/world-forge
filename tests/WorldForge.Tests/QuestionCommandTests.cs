using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using Xunit;

public partial class GenesisTests
{
    static string TargetOf(object receipt) => JsonSerializer.SerializeToElement(receipt).GetProperty("id").GetString()!;

    [MongoFact]
    public async Task QuestionCommandsPreserveOneAttributedDecisionAcrossRacesAndRetries()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var ask = new { world, operationId = Guid.NewGuid(), text = "Why did it ring?", subjects = new[] { f.Id } };
        var receipt = await f.Run(ask, name: "ask-question");
        Assert.Equal(1, RevisionOf(receipt));
        var id = TargetOf(receipt);
        Assert.Equal(id, TargetOf(await f.Run(ask, name: "ask-question")));
        Error("OperationConflict", await f.Run(ask with { text = "Changed" }, name: "ask-question"));
        Error("Unavailable", await f.Run(ask with { operationId = Guid.NewGuid(), subjects = new[] { Genesis.Id() } }, name: "ask-question"));
        var decide = new { world, id, operationId = Guid.NewGuid(), expectedRevision = 1, state = "Resolved", answer = "Wind" };
        Error("InvalidInput", await f.Run(decide with { state = "Reserved", answer = "" }, name: "decide-question"));
        Error("InvalidInput", await f.Run(decide with { state = "Open", answer = "" }, name: "decide-question"));
        var other = f.Actor with { ParticipantId = Guid.NewGuid(), PrincipalId = Guid.NewGuid() };
        var race = await Task.WhenAll(f.Run(decide, name: "decide-question"), f.Run(decide, other, "decide-question"));
        Error("RevisionConflict", Assert.Single(race.OfType<ApplicationFailure>()));
        var winner = race[0] is ApplicationFailure ? other : f.Actor;
        Assert.Equal(2, RevisionOf(await f.Run(decide, winner, "decide-question")));
        var history = (await f.Read(id, "decisions", new { world, id, offset = 0 })).EnumerateArray().ToArray();
        Assert.Equal(2, history.Length);
        Assert.Equal("Wind", history[1].GetProperty("answer").GetString());
        var row = await f.Db.GetCollection<Question>("creativeQuestions").Find(x => x.Id == id).SingleAsync();
        Assert.Equal(winner.ParticipantId.ToString("N"), row.History.Last().Actor.Participant);
        f.Writer = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(decide, winner, "decide-question"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(ask, name: "ask-question"));
    }

    [MongoFact]
    public async Task QuestionCommandsRequireTransactions()
    {
        await using var f = new Editing(37028);
        await f.Seed();
        Error("TransactionsRequired", await f.Run(new { world = f.WorldId, operationId = Guid.NewGuid(),
            text = "Who?", subjects = Array.Empty<string>() }, name: "ask-question"));
    }
}
