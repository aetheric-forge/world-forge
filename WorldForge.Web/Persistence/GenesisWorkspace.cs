using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using static WorldForge.Web.Domain.Genesis;

namespace WorldForge.Web.Persistence;

public sealed class GenesisWorkspace([FromKeyedServices("WorldForge")] IMongoDatabase db,
    IWorldCatalogue worlds, AuthenticationStateProvider auth, TimeProvider clock,
    ILogger<GenesisWorkspace> log,
    [FromKeyedServices("WorldForge.Contribute")] Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>? grant = null)
{
    readonly IMongoCollection<Subject> subjects = db.GetCollection<Subject>("subjects");
    readonly IMongoCollection<Classification> classes = db.GetCollection<Classification>("classifications");
    readonly IMongoCollection<Definition> definitions = db.GetCollection<Definition>("relationshipTypes");
    readonly IMongoCollection<Connection> links = db.GetCollection<Connection>("relationships");
    readonly IMongoCollection<Question> questions = db.GetCollection<Question>("creativeQuestions");
    bool? transactions;

    async Task<Credit?> Access(string world)
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (user.Identity?.IsAuthenticated != true || await worlds.FindAsync(world) is not { Phase: WorldPhase.Genesis })
            throw new UnauthorizedAccessException();
        if (grant == null) return null;
        try
        {
            var actor = await grant(user, world, CancellationToken.None);
            return actor is Guid id && id != Guid.Empty ? new(id.ToString("N"), clock.GetUtcNow().UtcDateTime) : null;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Genesis contribution grant unavailable");
            return null;
        }
    }

    async Task<Credit> Write(string world)
    {
        var actor = await Access(world) ?? throw new UnauthorizedAccessException();
        if (transactions != null) return actor;
        var hello = await db.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1));
        await subjects.Indexes.CreateOneAsync(new CreateIndexModel<Subject>(Builders<Subject>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.Name)));
        await links.Indexes.CreateManyAsync([
            new(Builders<Connection>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.From)
                .Ascending(x => x.To).Ascending(x => x.DefinitionId), new() { Unique = true }),
            new(Builders<Connection>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.To))]);
        await questions.Indexes.CreateManyAsync([
            new(Builders<Question>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.Subjects)),
            new(Builders<Question>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.State))]);
        transactions = hello.Contains("setName") && hello.GetValue("maxWireVersion", 0).AsInt32 >= 7;
        return actor;
    }

    public async Task<Atlas> Read(string world)
    {
        var actor = await Access(world);
        // Keep targets visible if a concurrent reference raced a soft deletion.
        var edges = await links.Find(x => x.WorldId == world).ToListAsync();
        var prompts = await questions.Find(x => x.WorldId == world).ToListAsync();
        var referenced = edges.Select(e => e.From).Concat(edges.Select(e => e.To))
            .Concat(prompts.SelectMany(q => q.Subjects)).ToHashSet();
        var entries = await subjects.Find(x => x.WorldId == world).SortBy(x => x.Name).ToListAsync();
        entries.RemoveAll(s => s.Deleted != null && !referenced.Contains(s.Id));
        return new(entries,
            await classes.Find(x => x.WorldId == world).SortBy(x => x.Name).ToListAsync(),
            await definitions.Find(x => x.WorldId == world).SortBy(x => x.Forward).ToListAsync(),
            edges, prompts, actor != null);
    }

    public async Task DeleteSubject(string world, string id, int revision)
    {
        var actor = await Write(world);
        if (await links.Find(x => x.WorldId == world && (x.From == id || x.To == id)).AnyAsync()
            || await questions.Find(x => x.WorldId == world && x.Subjects.Contains(id)).AnyAsync())
            throw new ArgumentException("This subject is used in a connection or question and cannot be deleted.");

        var result = await subjects.UpdateOneAsync(x => x.WorldId == world && x.Id == id
            && x.Revision == revision && x.Deleted == null,
            Builders<Subject>.Update.Set(x => x.Deleted, actor).Inc(x => x.Revision, 1));
        if (result.MatchedCount != 1) throw new ArgumentException("Subject changed or unavailable. Refresh.");
    }

    static string Hash(params object[] data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    static async Task<bool> Exists<T>(IMongoCollection<T> collection, T entry) where T : Entry
    {
        var old = await collection.Find(x => x.WorldId == entry.WorldId && x.Id == entry.Id).FirstOrDefaultAsync();
        if (old == null) return false;
        if (old.Created.Principal != entry.Created.Principal || old.Request != entry.Request)
            throw new ArgumentException("The earlier submission differs. Refresh before starting another.");
        return true;
    }

    static async Task Insert<T>(IMongoCollection<T> collection, T entry) where T : Entry
    {
        try { await collection.InsertOneAsync(entry); }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            if (!await Exists(collection, entry)) throw new ArgumentException("This connection already exists.");
        }
    }

    static async Task Replace<T>(IMongoCollection<T> collection, T item, int revision) where T : Entry
    {
        var filter = Builders<T>.Filter;
        var result = await collection.ReplaceOneAsync(filter.Eq(x => x.WorldId, item.WorldId)
            & filter.Eq(x => x.Id, item.Id) & filter.Eq("Revision", revision), item);
        if (result.MatchedCount != 1) throw new ArgumentException("Another contributor made a change. Copy your draft and refresh.");
    }

    public async Task SaveSubject(string world, string id, int revision, string name, string summary, string[] labels)
    {
        var actor = await Write(world);
        name = Line(name);
        summary = Line(summary, 250, false);
        var names = labels.Select(n => Line(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ids = names.Select(n => Hash(world, n.ToUpperInvariant())).ToArray();
        var previous = revision == 0 ? null : await subjects.Find(x => x.WorldId == world && x.Id == id
            && x.Deleted == null && x.Revision == revision).FirstOrDefaultAsync() ?? throw new ArgumentException("Subject changed or unavailable. Refresh.");
        for (int i = 0; i < names.Length; i++)
        {
            var key = ids[i];
            await classes.UpdateOneAsync(x => x.Id == key && x.WorldId == world,
                Builders<Classification>.Update.SetOnInsert(x => x.Name, names[i])
                .SetOnInsert(x => x.Created, actor).SetOnInsert(x => x.Request, key), new UpdateOptions { IsUpsert = true });
        }
        if (previous == null)
            await Insert(subjects, new(id, world, actor, Hash(name, summary, ids), name, summary, ids, 1, actor));
        else await Replace(subjects, previous with { Name = name, Summary = summary, Classes = ids,
            Updated = actor, Revision = revision + 1 }, revision);
    }

    public async Task Define(string world, string forward, string inverse, bool symmetric)
    {
        var actor = await Write(world);
        forward = Line(forward);
        inverse = symmetric ? forward : Line(inverse);
        var id = Hash(world, forward.ToUpperInvariant(), inverse.ToUpperInvariant(), symmetric);
        if (await definitions.Find(x => x.WorldId == world && x.Id == id).AnyAsync()) return;
        await Insert(definitions, new(id, world, actor, id, forward, inverse, symmetric));
    }

    async Task CheckSubjects(string world, string[] ids)
    {
        if (await subjects.CountDocumentsAsync(x => x.WorldId == world && x.Deleted == null && ids.Contains(x.Id)) != ids.Distinct().Count())
            throw new ArgumentException("Choose subjects belonging to this world.");
    }

    public async Task Connect(string world, string operation, string from, string definition, bool inverse,
        string target, string? newName)
    {
        var actor = await Write(world);
        var kind = await definitions.Find(x => x.WorldId == world && x.Id == definition).FirstOrDefaultAsync()
            ?? throw new ArgumentException("Choose a relationship.");
        await CheckSubjects(world, newName == null ? [from, target] : [from]);
        if (newName != null)
        {
            newName = Line(newName);
            target = operation;
        }
        var (a, b) = kind.Orient(from, target, inverse);
        var request = Hash(a, b, definition, newName ?? "");
        var edge = new Connection(Hash("connection", operation), world, actor, request, a, b, definition);
        if (newName == null) { await Insert(links, edge); return; }
        if (await Exists(links, edge)) return;
        var subject = new Subject(operation, world, actor, request, newName, "", [], 1, actor);
        if (transactions == true && !await Exists(subjects, subject))
        {
            using var session = await db.Client.StartSessionAsync();
            await session.WithTransactionAsync(async (s, ct) =>
            {
                await subjects.InsertOneAsync(s, subject, cancellationToken: ct);
                await links.InsertOneAsync(s, edge, cancellationToken: ct);
                return true;
            });
            return;
        }
        // Standalone or resumed operation. Never replace a subject edited since the first attempt.
        await Insert(subjects, subject);
        await Insert(links, edge);
    }

    public async Task Ask(string world, string operation, string text, string[] ids)
    {
        var actor = await Write(world);
        text = Line(text, 500);
        ids = ids.Distinct().ToArray();
        if (ids.Length > 0) await CheckSubjects(world, ids);
        await Insert(questions, new(operation, world, actor, Hash(text, ids), text, ids,
            QuestionState.Open, [new(QuestionState.Open, "", "", actor)], 1));
    }

    public async Task Decide(string world, string id, int revision, QuestionState state, string answer, string reason)
    {
        var actor = await Write(world);
        var item = await questions.Find(x => x.WorldId == world && x.Id == id).FirstOrDefaultAsync()
            ?? throw new ArgumentException("Question unavailable.");
        await Replace(questions, item.Decide(state, answer, reason, actor), revision);
    }
}
