using MongoDB.Driver;
using WorldForge.Web.Domain;
using Xunit;

public partial class GenesisTests
{
    [MongoFact]
    public async Task ClassificationAssignmentIsAdditiveAuthorOnlyAndRevisionChecked()
    {
        await using var f = new Editing(37027);
        await f.Seed();
        var world = f.WorldId;
        var before = await f.Current();
        var input = new { world, id = f.Id, operationId = Guid.NewGuid(), expectedRevision = 1, name = "Location" };
        const string command = "assign-classification";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(input, f.Actor with { ParticipantId = Guid.NewGuid() }, command));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(input, f.Actor with { PrincipalId = Guid.NewGuid() }, command));
        Assert.Equal(2, RevisionOf(await f.Run(input, name: command)));
        Assert.Equal(2, RevisionOf(await f.Run(input, name: command)));
        Error("OperationConflict", await f.Run(input with { name = "Landmark" }, name: command));
        Error("RevisionConflict", await f.Run(input with { operationId = Guid.NewGuid(), name = "Landmark" }, name: command));
        Assert.Equal(2, RevisionOf(await f.Run(input with { operationId = Guid.NewGuid(), expectedRevision = 2,
            name = " location " }, name: command)));
        var row = await f.Current();
        Assert.Equal(before.Details, row.Details);
        Assert.Equal(before.Images[0].Bytes, row.Images[0].Bytes);
        Assert.Equal(before.Created, row.Created);
        var label = await f.Db.GetCollection<Classification>("classifications").Find(x => x.WorldId == world).SingleAsync();
        Assert.Equal("Location", label.Name);
        Assert.Equal(before.Classes.Append(label.Id), row.Classes);
    }
}
