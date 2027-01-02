using WorldForge.Web.Domain;
using Xunit;

public partial class GenesisTests
{
    [MongoFact]
    public async Task RelationshipCommandsRespectOrientationUniquenessAndReplay()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var second = TargetOf(await f.Run(new { world, operationId = Guid.NewGuid(), name = "Visitor" }, name: "create-subject"));
        var define = new { world, operationId = Guid.NewGuid(), forward = "visits", inverse = "visited by", symmetric = false };
        var definition = TargetOf(await f.Run(define, name: "define-relationship"));
        Assert.Equal(definition, TargetOf(await f.Run(define with { operationId = Guid.NewGuid() }, name: "define-relationship")));
        var link = new { world, operationId = Guid.NewGuid(), from = f.Id, to = second, definition, inverse = true };
        var id = TargetOf(await f.Run(link, name: "connect-subjects"));
        Assert.Equal(id, TargetOf(await f.Run(link, name: "connect-subjects")));
        Error("OperationConflict", await f.Run(link with { inverse = false }, name: "connect-subjects"));
        Error("AlreadyConnected", await f.Run(link with { operationId = Guid.NewGuid(), from = second, to = f.Id, inverse = false }, name: "connect-subjects"));
        Error("Unavailable", await f.Run(link with { operationId = Guid.NewGuid(), to = Genesis.Id() }, name: "connect-subjects"));
        Error("InvalidInput", await f.Run(link with { operationId = Guid.NewGuid(), to = f.Id }, name: "connect-subjects"));
        var row = Assert.Single((await f.Read("", "relationships", new { world, offset = 0 })).EnumerateArray());
        Assert.Equal(second, row.GetProperty("from").GetString());
        var symmetric = TargetOf(await f.Run(define with { operationId = Guid.NewGuid(), forward = "near",
            inverse = "near", symmetric = true }, name: "define-relationship"));
        TargetOf(await f.Run(link with { operationId = Guid.NewGuid(), definition = symmetric }, name: "connect-subjects"));
        Error("AlreadyConnected", await f.Run(link with { operationId = Guid.NewGuid(), definition = symmetric,
            from = second, to = f.Id }, name: "connect-subjects"));
    }
}
