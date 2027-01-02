using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using static WorldForge.Web.Domain.Genesis;

namespace WorldForge.Web.Persistence;

public sealed class SubmissionConflictException() : ArgumentException("The earlier submission differs. Refresh before starting another.");

public sealed class SubjectConflictException() : ArgumentException("Subject changed or unavailable. Refresh.");

public sealed partial class GenesisWorkspace([FromKeyedServices("WorldForge")] IMongoDatabase db,
    WorldAccess access, TimeProvider clock)
{
    readonly IMongoCollection<Subject> subjects = db.GetCollection<Subject>("subjects");
    readonly IMongoCollection<Classification> classes = db.GetCollection<Classification>("classifications");
    readonly IMongoCollection<Definition> definitions = db.GetCollection<Definition>("relationshipTypes");
    readonly IMongoCollection<Connection> links = db.GetCollection<Connection>("relationships");
    readonly IMongoCollection<Question> questions = db.GetCollection<Question>("creativeQuestions");
    bool? transactions;

    async Task<Credit?> Access(string world)
    {
        var actor = await access.GenesisContributor(world, CancellationToken.None);
        return actor == null ? null : new(actor.PrincipalId.ToString("N"), clock.GetUtcNow().UtcDateTime)
            { Participant = actor.ParticipantId.ToString("N") };
    }

    async Task<Credit> Write(string world)
    {
        var actor = await Access(world) ?? throw new UnauthorizedAccessException();
        if (transactions != null) return actor;
        var hello = await db.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1));
        await subjects.Indexes.CreateOneAsync(new CreateIndexModel<Subject>(Builders<Subject>.IndexKeys.Ascending(x => x.WorldId).Ascending(x => x.Name)));
        await definitions.Indexes.CreateOneAsync(new CreateIndexModel<Definition>(
            Builders<Definition>.IndexKeys.Ascending(x => x.WordingKey),
            new CreateIndexOptions<Definition> { Unique = true,
                PartialFilterExpression = Builders<Definition>.Filter.Type(x => x.WordingKey, BsonType.String) }));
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
        var prompts = await questions.Find(x => x.WorldId == world && x.Deleted == null).ToListAsync();
        var referenced = edges.Select(e => e.From).Concat(edges.Select(e => e.To))
            .Concat(prompts.SelectMany(q => q.Subjects)).ToHashSet();
        var entries = await subjects.Find(x => x.WorldId == world).SortBy(x => x.Name)
            .Project<Subject>(Builders<Subject>.Projection.Exclude(x => x.Images)).ToListAsync();
        entries.RemoveAll(s => s.Deleted != null && !referenced.Contains(s.Id));
        return new(entries,
            await classes.Find(x => x.WorldId == world).SortBy(x => x.Name).ToListAsync(),
            await definitions.Find(x => x.WorldId == world).SortBy(x => x.Forward).ToListAsync(),
            edges, prompts, actor != null);
    }

    public Task DeleteSubject(string world, string id, int revision) => Edit(world, async (session, actor, writes) =>
    {
        if (await events.Find(session, x => x.WorldId == world && x.Rule.Subjects.Contains(id)).AnyAsync())
            throw new ArgumentException("Remove calendar event references before deleting this subject.");
        if (await links.Find(session, x => x.WorldId == world && (x.From == id || x.To == id)).AnyAsync()
            || await questions.Find(session, x => x.WorldId == world && x.Deleted == null && x.Subjects.Contains(id)).AnyAsync())
            throw new ArgumentException("This subject is used in a connection or question and cannot be deleted.");

        var result = await subjects.UpdateOneAsync(session, x => x.WorldId == world && x.Id == id
            && x.Revision == revision && x.Deleted == null && (x.CalendarLinks == null || x.CalendarLinks == 0),
            Builders<Subject>.Update.Set(x => x.Deleted, actor).Inc(x => x.Revision, 1));
        if (result.MatchedCount != 1) throw new ArgumentException("Subject changed or unavailable. Refresh.");
        writes.Add(subjects, id);
    });

    static string Hash(params object?[] data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    static async Task<bool> Exists<T>(IClientSessionHandle session, IMongoCollection<T> collection, T entry) where T : Entry
    {
        var old = await collection.Find(session, x => x.WorldId == entry.WorldId && x.Id == entry.Id).FirstOrDefaultAsync();
        if (old == null) return false;
        if (old.Created.Principal != entry.Created.Principal || old.Request != entry.Request)
            throw new SubmissionConflictException();
        return true;
    }

    static async Task Insert<T>(IClientSessionHandle session, WriteSet writes, IMongoCollection<T> collection, T entry) where T : Entry
    {
        if (session.IsInTransaction && await Exists(session, collection, entry)) return;
        try
        {
            await collection.InsertOneAsync(session, entry);
            writes.Add(collection, entry.Id);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            if (session.IsInTransaction || !await Exists(session, collection, entry)) throw new ArgumentException("This connection already exists.");
        }
    }

    static async Task Replace<T>(IClientSessionHandle session, WriteSet writes, IMongoCollection<T> collection, T item, int revision) where T : Entry
    {
        var filter = Builders<T>.Filter;
        var match = filter.Eq(x => x.WorldId, item.WorldId) & filter.Eq(x => x.Id, item.Id) & filter.Eq("Revision", revision);
        if (item is Subject subject) match &= filter.Eq<int?>("CalendarLinks", subject.CalendarLinks);
        var result = await collection.ReplaceOneAsync(session, match, item);
        if (result.ModifiedCount > 0) writes.Add(collection, item.Id);
        if (result.MatchedCount != 1 && item is Subject) throw new SubjectConflictException();
        if (result.MatchedCount != 1) throw new ArgumentException("Another contributor made a change. Copy your draft and refresh.");
    }

    public async Task<SubjectImage[]> Images(string world, Subject subject)
    {
        await Access(world);
        var current = await subjects.Find(x => x.WorldId == world && x.Id == subject.Id &&
            x.Revision == subject.Revision).FirstOrDefaultAsync();
        return current?.Images ?? throw new ArgumentException("Subject changed. Refresh to load images.");
    }

    internal async Task<Subject?> ReadSubject(string world, string id, CancellationToken ct)
    {
        await access.GenesisContributor(world, ct);
        return await subjects.Find(x => x.WorldId == world && x.Id == id && x.Deleted == null)
            .Project<Subject>(Builders<Subject>.Projection.Exclude(x => x.Images)).FirstOrDefaultAsync(ct);
    }

    static (string Name, string Summary) ValidateSubject(string name, string summary, string? details)
    {
        name = Line(name);
        summary = summary.ReplaceLineEndings("\n").Trim();
        if (summary.Length > 250 || summary.Count(c => c == '\n') > 2 || summary.Any(c => char.IsControl(c) && c != '\n'))
            throw new ArgumentException("Use up to three lines and 250 characters for the summary.");
        if (details?.Length > 50000) throw new ArgumentException("Use at most 50,000 characters for details.");
        return (name, summary);
    }

    static string ClassificationId(string world, string name) => Hash(world, name.ToUpperInvariant());

    static UpdateDefinition<Classification> NewClassification(string id, string name, Credit actor) =>
        Builders<Classification>.Update.SetOnInsert(x => x.Name, name)
            .SetOnInsert(x => x.Created, actor).SetOnInsert(x => x.Request, id);

    public Task SaveSubject(string world, string id, int revision, string name, string summary, string[] labels,
        string? details = null, SubjectImage[]? images = null) => Edit(world, async (session, actor, writes) =>
    {
        (name, summary) = ValidateSubject(name, summary, details);
        if (images != null)
        {
            if (images.Length > SubjectImage.MaxCount || images.Sum(i => i.Bytes.LongLength) > SubjectImage.MaxBytes)
                throw new ArgumentException("Use up to 10 images totaling 10 MiB.");
            foreach (var image in images) image.Format();
        }
        var names = labels.Select(n => Line(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ids = names.Select(n => ClassificationId(world, n)).ToArray();
        var previous = revision == 0 ? null : await subjects.Find(session, x => x.WorldId == world && x.Id == id
            && x.Deleted == null && x.Revision == revision).FirstOrDefaultAsync() ?? throw new SubjectConflictException();
        for (int i = 0; i < names.Length; i++)
        {
            var key = ids[i];
            var added = await classes.UpdateOneAsync(session, x => x.Id == key && x.WorldId == world,
                NewClassification(key, names[i], actor), new UpdateOptions { IsUpsert = true });
            if (added.UpsertedId != null) writes.Add(classes, key);
        }
        if (previous == null)
            await Insert(session, writes, subjects, new(id, world, actor, Hash(name, summary, ids, details ?? "", images ?? []), name, summary, ids, 1, actor)
                { Details = details ?? "", Images = images ?? [] });
        else await Replace(session, writes, subjects, previous with { Name = name, Summary = summary, Classes = ids,
            Details = details ?? previous.Details, Images = images ?? previous.Images,
            Updated = actor, Revision = revision + 1 }, revision);
    });

    static (string Forward, string Inverse, string Key) Wording(string world, string forward, string inverse, bool symmetric)
    {
        forward = Line(forward);
        inverse = symmetric ? forward : Line(inverse);
        return (forward, inverse, Hash(world, forward.ToUpperInvariant(), inverse.ToUpperInvariant(), symmetric));
    }

    public Task Define(string world, string forward, string inverse, bool symmetric, Definition? original = null) => Edit(world, async (session, actor, writes) =>
    {
        string key;
        (forward, inverse, key) = Wording(world, forward, inverse, symmetric);
        // Legacy IDs were derived from wording. Keep them stable for all existing links.
        var match = await definitions.Find(session, x => x.WorldId == world &&
            (x.WordingKey == key || (x.WordingKey == null && x.Id == key))).FirstOrDefaultAsync();
        if (match != null && match.Id != original?.Id)
        {
            if (original == null) return;
            throw new ArgumentException("That relationship already exists.");
        }
        try
        {
            if (original == null)
            {
                var id = Id();
                await definitions.InsertOneAsync(session, new Definition(id, world, actor, key, forward, inverse, symmetric)
                    { WordingKey = key });
                writes.Add(definitions, id);
                return;
            }
            if (original.Symmetric != symmetric) throw new ArgumentException("Choose a different relationship to change symmetry.");
            var result = await definitions.UpdateOneAsync(session, x => x.WorldId == world && x.Id == original.Id &&
                x.Forward == original.Forward && x.Inverse == original.Inverse && x.Symmetric == symmetric,
                Builders<Definition>.Update.Set(x => x.Forward, forward).Set(x => x.Inverse, inverse)
                    .Set(x => x.WordingKey, key).Set(x => x.Updated, actor));
            if (result.MatchedCount == 0) throw new ArgumentException("Relationship changed. Refresh.");
            if (result.ModifiedCount > 0) writes.Add(definitions, original.Id);
        }
        catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new ArgumentException("That relationship already exists. Refresh.");
        }
    });

    static FilterDefinition<Connection> Unchanged(string world, Connection edge) =>
        Builders<Connection>.Filter.Where(x => x.WorldId == world && x.Id == edge.Id &&
            x.From == edge.From && x.To == edge.To && x.DefinitionId == edge.DefinitionId);

    public Task Disconnect(string world, Connection edge) => Edit(world, async (session, actor, writes) =>
    {
        if ((await links.DeleteOneAsync(session, Unchanged(world, edge))).DeletedCount == 0)
            throw new ArgumentException("Connection changed. Refresh.");
        writes.Add(links, edge.Id, removed: true);
    });

    public Task EditConnection(string world, Connection edge, string from, string target, string definition, bool inverse) => Edit(world, async (session, actor, writes) =>
    {
        if (from == target || (edge.From != from && edge.To != from)) throw new ArgumentException("Choose another subject.");
        await CheckSubjects(session, world, [from, target]);
        var kind = await definitions.Find(session, x => x.WorldId == world && x.Id == definition).FirstOrDefaultAsync()
            ?? throw new ArgumentException("Choose a relationship.");
        var (a, b) = kind.Orient(from, target, inverse);
        try
        {
            var result = await links.UpdateOneAsync(session, Unchanged(world, edge), Builders<Connection>.Update
                .Set(x => x.From, a).Set(x => x.To, b).Set(x => x.DefinitionId, definition).Set(x => x.Updated, actor));
            if (result.MatchedCount == 0) throw new ArgumentException("Connection changed. Refresh.");
            if (result.ModifiedCount > 0) writes.Add(links, edge.Id);
        }
        catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new ArgumentException("This connection already exists.");
        }
    });

    async Task CheckSubjects(IClientSessionHandle session, string world, string[] ids)
    {
        if (await subjects.CountDocumentsAsync(session, x => x.WorldId == world && x.Deleted == null && ids.Contains(x.Id)) != ids.Distinct().Count())
            throw new ArgumentException("Choose subjects belonging to this world.");
    }

    public Task Connect(string world, string operation, string from, string definition, bool inverse,
        string target, string? newName) => Edit(world, async (session, actor, writes) =>
    {
        var kind = await definitions.Find(session, x => x.WorldId == world && x.Id == definition).FirstOrDefaultAsync()
            ?? throw new ArgumentException("Choose a relationship.");
        await CheckSubjects(session, world, newName == null ? [from, target] : [from]);
        if (newName != null)
        {
            newName = Line(newName);
            target = operation;
        }
        var (a, b) = kind.Orient(from, target, inverse);
        var request = Hash(a, b, definition, newName ?? "");
        var edge = new Connection(Hash("connection", operation), world, actor, request, a, b, definition);
        if (newName == null) { await Insert(session, writes, links, edge); return; }
        if (await Exists(session, links, edge)) return;
        var subject = new Subject(operation, world, actor, request, newName, "", [], 1, actor);
        if (!session.IsInTransaction && transactions == true && !await Exists(session, subjects, subject))
        {
            await session.WithTransactionAsync(async (s, ct) =>
            {
                await subjects.InsertOneAsync(s, subject, cancellationToken: ct);
                await links.InsertOneAsync(s, edge, cancellationToken: ct);
                return true;
            });
            return;
        }
        // Standalone or resumed operation. Never replace a subject edited since the first attempt.
        await Insert(session, writes, subjects, subject);
        await Insert(session, writes, links, edge);
    });

    public Task Ask(string world, string operation, string text, string[] ids) => Edit(world, async (session, actor, writes) =>
    {
        text = Line(text, 500);
        ids = ids.Distinct().ToArray();
        if (ids.Length > 0) await CheckSubjects(session, world, ids);
        await Insert(session, writes, questions, OpenQuestion(operation, world, actor, text, ids));
    });

    static Question OpenQuestion(string id, string world, Credit actor, string text, string[] ids) =>
        new(id, world, actor, Hash(text, ids), text, ids, QuestionState.Open,
            [new(QuestionState.Open, "", "", actor)], 1);

    public Task EditQuestion(string world, string id, int revision, string text, string[] ids) => Edit(world, async (session, actor, writes) =>
    {
        text = Line(text, 500);
        ids = ids.Distinct().ToArray();
        if (ids.Length > 0) await CheckSubjects(session, world, ids);
        await UpdateQuestion(session, writes, world, id, revision, Builders<Question>.Update
            .Set(x => x.Text, text).Set(x => x.Subjects, ids).Set(x => x.Updated, actor));
    });

    public Task DeleteQuestion(string world, string id, int revision) => Edit(world, async (session, actor, writes) =>
    {
        await UpdateQuestion(session, writes, world, id, revision, Builders<Question>.Update.Set(x => x.Deleted, actor));
    });

    async Task UpdateQuestion(IClientSessionHandle session, WriteSet writes, string world, string id, int revision, UpdateDefinition<Question> update)
    {
        var result = await questions.UpdateOneAsync(session, x => x.WorldId == world && x.Id == id
            && x.Revision == revision && x.Deleted == null, update.Inc(x => x.Revision, 1));
        if (result.MatchedCount != 1) throw new ArgumentException("Question changed or unavailable. Refresh.");
        writes.Add(questions, id);
    }

    public Task Decide(string world, string id, int revision, QuestionState state, string answer, string reason) => Edit(world, async (session, actor, writes) =>
    {
        var item = await questions.Find(session, x => x.WorldId == world && x.Deleted == null && x.Id == id).FirstOrDefaultAsync()
            ?? throw new ArgumentException("Question unavailable.");
        await Replace(session, writes, questions, item.Decide(state, answer, reason, actor), revision);
    });
}
