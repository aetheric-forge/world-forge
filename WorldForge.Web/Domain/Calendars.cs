namespace WorldForge.Web.Domain;

public record Month(string Name, int Days);
public record Day(int Year, int Month, int Date)
{
    public int Compare(Day other) => (Year, Month, Date).CompareTo((other.Year, other.Month, other.Date));
}
public record Season(string Name, int FromMonth, int FromDay, int ToMonth, int ToDay);
public record CalendarDefinition(string[] Weekdays, Month[] Months, string Epoch, int FirstYear,
    int FirstWeekday, Season[] Seasons, bool SkipYearZero = false)
{
    public int YearLength() => Months.Sum(m => m.Days);
    public void Validate()
    {
        if ((SkipYearZero && FirstYear == 0) || Weekdays is not { Length: > 0 and <= 128 } || Months is not { Length: > 0 and <= 512 } ||
            Seasons is not { Length: <= 512 } || FirstWeekday < 1 || FirstWeekday > Weekdays.Length ||
            Months.Any(m => m == null || m.Days is < 1 or > 4096) || Seasons.Any(s => s == null))
            throw new ArgumentException("Check weekday, month and season definitions.");
        foreach (var label in Weekdays.Concat(Months.Select(m => m.Name)).Concat(Seasons.Select(s => s.Name)).Append(Epoch))
            Genesis.Line(label ?? "");
        foreach (var s in Seasons)
        {
            Ordinal(new(FirstYear, s.FromMonth, s.FromDay));
            Ordinal(new(FirstYear, s.ToMonth, s.ToDay));
        }
    }

    long YearIndex(int year) => SkipYearZero && year > 0 ? (long)year - 1 : year;

    public long Ordinal(Day d)
    {
        if (d == null || (SkipYearZero && d.Year == 0) || d.Month < 1 || d.Month > Months.Length || d.Date < 1 || d.Date > Months[d.Month - 1].Days)
            throw new ArgumentException("Date outside this calendar.");
        return (YearIndex(d.Year) - YearIndex(FirstYear)) * YearLength() + Months.Take(d.Month - 1).Sum(m => m.Days) + d.Date - 1;
    }

    public int Weekday(Day d) => (int)(((Ordinal(d) + FirstWeekday - 1) % Weekdays.Length +
        Weekdays.Length) % Weekdays.Length) + 1;

    public Day Move(Day d, int months)
    {
        var index = (long)d.Month - 1 + months;
        int slot = (int)((index % Months.Length + Months.Length) % Months.Length);
        var year = YearIndex(d.Year) + (index - slot) / Months.Length;
        if (SkipYearZero && year >= 0) year++;
        return new(checked((int)year), slot + 1, 1);
    }

    public IEnumerable<Day> Range(Day from, Day to)
    {
        var span = Ordinal(to) - Ordinal(from);
        if (span is < 0 or >= 4096) throw new ArgumentException("Choose 1–4096 days.");
        for (var d = from; ; d = d.Date == Months[d.Month - 1].Days ? Move(d, 1) : d with { Date = d.Date + 1 })
        {
            yield return d;
            if (d == to) yield break;
        }
    }
}

public record EventRule(Day Start, Day? End, string Frequency, int? Weekday, int? Month, int? Date, string[] Subjects)
{
    public void Validate(CalendarDefinition c)
    {
        var first = c.Ordinal(Start);
        if ((End != null && c.Ordinal(End) < first) || Subjects is not { Length: <= 100 } ||
            Subjects.Any(string.IsNullOrWhiteSpace) || Subjects.Distinct().Count() != Subjects.Length)
            throw new ArgumentException("Check end date and subject IDs.");
        bool valid = (Frequency, Weekday, Month, Date) switch
        {
            ("once", null, null, null) => true,
            ("weekly", > 0, null, null) => Weekday <= c.Weekdays.Length,
            ("monthly", null, null, > 0) => Date <= c.Months.Max(m => m.Days),
            ("annual", null, > 0, > 0) => Month <= c.Months.Length && Date <= c.Months[Month.Value - 1].Days,
            _ => false
        };
        if (!valid) throw new ArgumentException("Invalid recurrence.");
    }

    public bool Applies(CalendarDefinition c, Day day)
    {
        if (day.Compare(Start) < 0 || (End != null && day.Compare(End) > 0)) return false;
        return Frequency switch
        {
            "once" => End != null || day == Start,
            "weekly" => c.Weekday(day) == Weekday,
            "monthly" => day.Date == Date,
            "annual" => day.Month == Month && day.Date == Date,
            _ => false
        };
    }
}

public record WorldCalendar(string Id, string WorldId, Credit Created, string Request, string Name,
    string Description, CalendarDefinition Definition, int Revision, Credit Updated, long EventVersion = 0)
    : Entry(Id, WorldId, Created, Request);
public record CalendarEvent(string Id, string WorldId, Credit Created, string Request, string Calendar,
    string Name, string Summary, string Details, EventRule Rule, int Revision, Credit Updated)
    : Entry(Id, WorldId, Created, Request);
