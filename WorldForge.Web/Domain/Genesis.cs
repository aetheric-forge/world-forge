namespace WorldForge.Web.Domain;

public record Credit(string Principal, DateTime At)
{
    public string? Participant { get; init; }
}
public abstract record Entry(string Id, string WorldId, Credit Created, string Request);
public record Subject(string Id, string WorldId, Credit Created, string Request, string Name,
    string Summary, string[] Classes, int Revision, Credit Updated) : Entry(Id, WorldId, Created, Request)
{
    public string Details { get => field ?? ""; init; }
    public SubjectImage[] Images { get => field ?? []; init; }
    [MongoDB.Bson.Serialization.Attributes.BsonIgnoreIfNull]
    public int? CalendarLinks { get; init; }
    public Credit? Deleted { get; init; }
}
public record SubjectImage(string Name, byte[] Bytes)
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxCount = 10;
    public string Format()
    {
        ReadOnlySpan<byte> data = Bytes;
        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "png";
        if (data.StartsWith(new byte[] { 255, 216, 255 })) return "jpeg";
        if (data.StartsWith("RIFF"u8) && data.Length >= 12 && data[8..12].SequenceEqual("WEBP"u8)) return "webp";
        throw new ArgumentException("Choose PNG, JPEG or WebP images.");
    }

    string? source;
    public string Source() => source ??= $"data:image/{Format()};base64,{Convert.ToBase64String(Bytes)}";
}
public record Classification(string Id, string WorldId, Credit Created, string Request, string Name)
    : Entry(Id, WorldId, Created, Request);
public record Definition(string Id, string WorldId, Credit Created, string Request,
    string Forward, string Inverse, bool Symmetric) : Entry(Id, WorldId, Created, Request)
{
    public Credit? Updated { get; init; }
    public string? WordingKey { get; init; }
    public (string From, string To) Orient(string from, string to, bool inverse)
    {
        if (Symmetric ? string.CompareOrdinal(from, to) > 0 : inverse) return (to, from);
        return (from, to);
    }
}
public record Connection(string Id, string WorldId, Credit Created, string Request,
    string From, string To, string DefinitionId) : Entry(Id, WorldId, Created, Request)
{
    public Credit? Updated { get; init; }
}
public enum QuestionState { Open, Deferred, Reserved, Resolved }
public record Decision(QuestionState State, string Answer, string Reason, Credit Actor);
public record Question(string Id, string WorldId, Credit Created, string Request, string Text,
    string[] Subjects, QuestionState State, Decision[] History, int Revision) : Entry(Id, WorldId, Created, Request)
{
    public Credit? Updated { get; init; }
    public Credit? Deleted { get; init; }

    public Question Decide(QuestionState next, string answer, string reason, Credit actor)
    {
        if (!Enum.IsDefined(next) || next == State) throw new ArgumentException("Choose a different state.");
        reason = Genesis.Line(reason, 500, State == QuestionState.Reserved || next == QuestionState.Reserved,
            "Explain why you are reserving or releasing this question.");
        answer = next == QuestionState.Resolved ? Genesis.Line(answer, 500, false) : "";
        return this with { State = next, Revision = Revision + 1,
            History = [.. History, new Decision(next, answer, reason, actor)] };
    }
}

public record Atlas(List<Subject> Subjects, List<Classification> Classes, List<Definition> Definitions,
    List<Connection> Links, List<Question> Questions, bool Editable);

public static class Genesis
{
    public static string Id() => Guid.NewGuid().ToString("N");
    public static string Line(string value, int limit = 120, bool required = true, string? message = null)
    {
        value = value.Trim();
        if (required && value.Length == 0) throw new ArgumentException(message ?? "Enter a value.");
        if (value.Length > limit || value.Any(char.IsControl) || value.IndexOfAny(['\u2028', '\u2029']) >= 0)
            throw new ArgumentException($"Use a single line of at most {limit} characters.");
        return value;
    }
}
