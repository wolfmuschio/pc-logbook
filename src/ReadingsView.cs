using System.Globalization;

namespace PcLogbook;

/// <summary>The session and the readings that go with one problem.</summary>
sealed record ProblemReadings(ImportedSession Session, ImportedWindow Window);

/// <summary>
/// How imported readings are put into words, for the window and for exports. Like the rest of
/// the app it gives order only: what was running and what the readings were before a problem,
/// never that the one caused the other. And it always says the readings are gamestats', because
/// the logbook didn't measure them.
/// </summary>
static class ReadingsView
{
    /// <summary>The fields worth a sentence, most telling first.</summary>
    static readonly string[] Spoken = ["vram", "ram", "temp", "pw", "gpu", "cpu", "fps"];
    /// <summary>The fields worth a line on the chart, most telling first.</summary>
    public static readonly string[] Charted = ["vram", "ram", "temp", "pw", "fps", "gpu", "cpu"];

    public const string SessionCategory = "Game session";

    /// <summary>
    /// The imported game sessions as rows for the timeline, at the time each started. They are for
    /// showing only: they are added beside the logbook's own rows, never into them, so nothing
    /// that counts or compares changes and problems sees them.
    /// </summary>
    public static List<Row> SessionRows(IEnumerable<ImportedSession> sessions, TimeZoneInfo zone) => sessions
        .OrderByDescending(s => s.StartUtc)
        .Select(s => new Row(["session:" + s.Id], s.StartUtc, EntryKind.Change, SessionCategory,
            (s.Name is null ? "A game" : $"\"{s.Name}\"") + $" ran for {Length(s.Seconds)}",
            SessionSummary(s, zone), null, false, null, 1, false, null, 1) { IsSession = true })
        .ToList();

    /// <summary>A session's averages and highest readings on one line.</summary>
    static string SessionSummary(ImportedSession session, TimeZoneInfo zone)
    {
        string Each(double?[] values) => string.Join("; ", Charted.Select(ReadingField.Index)
            .Where(i => i < values.Length && values[i] is not null)
            .Select(i => $"{ReadingField.All[i].Label.ToLowerInvariant()} {Number(values[i]!.Value)} {ReadingField.All[i].Unit}"));
        var parts = new List<string> { $"Recorded by gamestats, until {Timeline.Local(session.EndUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture)}" };
        if (Each(session.Average) is { Length: > 0 } average) parts.Add("On average: " + average);
        if (Each(session.Maximum) is { Length: > 0 } highest) parts.Add("Highest: " + highest);
        return string.Join(". ", parts) + ".";
    }

    /// <summary>The rows the timeline shows: the logbook's own, with the game sessions slotted in by time.</summary>
    public static List<Row> WithSessions(IEnumerable<Row> rows, IEnumerable<Row> sessionRows) =>
        rows.Concat(sessionRows).OrderByDescending(r => r.TimeUtc).ToList();
    static readonly string[] Peaks = ["vram", "ram", "temp", "pw"];

    /// <summary>For each problem that has readings: the session whose end is nearest to it.</summary>
    public static Dictionary<string, ProblemReadings> ByProblem(IReadOnlyList<ImportedSession> sessions, IReadOnlyList<ImportedWindow> windows)
    {
        var byId = new Dictionary<string, ImportedSession>();
        foreach (var s in sessions) byId[s.Id] = s;
        var found = new Dictionary<string, ProblemReadings>();
        foreach (var w in windows)
        {
            if (!byId.TryGetValue(w.SessionId, out var session)) continue;
            if (found.TryGetValue(w.ProblemId, out var other) &&
                (other.Session.EndUtc - w.ProblemUtc).Duration() <= (session.EndUtc - w.ProblemUtc).Duration()) continue;
            found[w.ProblemId] = new ProblemReadings(session, w);
        }
        return found;
    }

    public static ProblemReadings? For(Row row, IReadOnlyDictionary<string, ProblemReadings> byProblem)
    {
        if (row.Kind != EntryKind.Problem || row.IsNote) return null;
        foreach (var id in row.Ids)
            if (byProblem.TryGetValue(id, out var found)) return found;
        return null;
    }

    /// <summary>What was running, in a sentence. The name is given only if it was imported and <paramref name="withName"/> allows it.</summary>
    public static string Running(ImportedSession session, TimeZoneInfo zone, bool withName)
    {
        var who = withName && session.Name is not null ? $"\"{session.Name}\"" : "A game";
        return $"{who} was running, from {Timeline.Local(session.StartUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture)} for {Length(session.Seconds)}.";
    }

    /// <summary>The readings before a problem, as sentences for its detail.</summary>
    public static List<string> Lines(ProblemReadings found, DateTime problemUtc, TimeZoneInfo zone, bool withName)
    {
        var lines = new List<string>
        {
            "Readings recorded by gamestats, a separate program. The logbook copied them; it didn't measure them.",
            Running(found.Session, zone, withName),
        };
        var readings = found.Window.Readings;
        if (readings.Count == 0)
        {
            lines.Add("It recorded no readings in the ten minutes before this.");
            return lines;
        }
        var last = readings[^1];
        lines.Add(Gap(last.TimeUtc, problemUtc));
        if (Values(last, Spoken) is { Length: > 0 } now) lines.Add("Last readings: " + now + ".");
        var peaks = string.Join("; ", Peaks.Select(key => (Field: ReadingField.All[ReadingField.Index(key)], Max: Highest(readings, key)))
            .Where(p => p.Max is not null).Select(p => $"{p.Field.Label.ToLowerInvariant()} {Number(p.Max!.Value)} {p.Field.Unit}"));
        if (peaks.Length > 0) lines.Add($"Highest in the {Length((last.TimeUtc - readings[0].TimeUtc).TotalSeconds)} before that: {peaks}.");
        return lines;
    }

    /// <summary>The same, on one line, for an export.</summary>
    public static string OneLine(ProblemReadings found, DateTime problemUtc, TimeZoneInfo zone, bool withName)
    {
        var parts = new List<string> { "readings recorded by gamestats (a separate program): " + Lower(Running(found.Session, zone, withName)).TrimEnd('.') };
        var readings = found.Window.Readings;
        if (readings.Count == 0) parts.Add("no readings in the ten minutes before this");
        else
        {
            parts.Add(Lower(Gap(readings[^1].TimeUtc, problemUtc)).TrimEnd('.'));
            if (Values(readings[^1], Spoken) is { Length: > 0 } now) parts.Add(now);
        }
        return string.Join("; ", parts);

        // A quoted name keeps its capital; "A game" and "The last" don't need theirs mid-sentence.
        static string Lower(string s) => s.Length > 0 && s[0] != '"' ? char.ToLowerInvariant(s[0]) + s[1..] : s;
    }

    /// <summary>
    /// How far the last reading is from the problem's time. It can fall after it: Windows' own
    /// time for "the PC stopped" is approximate.
    /// </summary>
    static string Gap(DateTime lastUtc, DateTime problemUtc)
    {
        var gap = problemUtc - lastUtc;
        return gap >= TimeSpan.Zero
            ? $"The last reading is {Length(gap.TotalSeconds)} before this entry's time."
            : $"The last reading is {Length(-gap.TotalSeconds)} after this entry's time; Windows' own time for it is approximate.";
    }

    static string Values(Reading reading, string[] keys) => string.Join("; ", keys
        .Select(key => (Field: ReadingField.All[ReadingField.Index(key)], Value: reading[ReadingField.Index(key)]))
        .Where(p => p.Value is not null)
        .Select(p => $"{p.Field.Label.ToLowerInvariant()} {Number(p.Value!.Value)} {p.Field.Unit}"));

    public static double? Highest(IReadOnlyList<Reading> readings, string key)
    {
        var index = ReadingField.Index(key);
        double? max = null;
        foreach (var r in readings)
            if (r[index] is { } v && (max is null || v > max)) max = v;
        return max;
    }

    public static string Number(double value) => Math.Round(value).ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A length of time in the two largest units that matter: "45 s", "12 min", "1 h 12 min".</summary>
    public static string Length(double seconds)
    {
        var s = (long)Math.Round(Math.Max(0, seconds));
        if (s < 90) return $"{s} s";
        var minutes = (long)Math.Round(s / 60.0);
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>
    /// Since the first imported session: how many problems fell during or at the end of a game
    /// session, and how many didn't. Null if there are no sessions, or no problems since.
    /// </summary>
    public static (int During, int Outside, DateTime SinceUtc)? DuringGames(IReadOnlyList<Row> rows, IReadOnlyList<ImportedSession> sessions)
    {
        if (sessions.Count == 0) return null;
        var since = sessions.Min(s => s.StartUtc);
        int during = 0, outside = 0;
        foreach (var row in rows)
        {
            if (row.Kind != EntryKind.Problem || row.IsNote || row.Hidden || row.TimeUtc < since) continue;
            var problem = new Entry(row.TimeUtc, EntryKind.Problem, row.Category, row.Title);
            if (sessions.Any(s => ReadingsImport.Matches(problem, s.StartUtc, s.EndUtc))) during++; else outside++;
        }
        return during + outside == 0 ? null : (during, outside, since);
    }

    public static string? StabilityLine(IReadOnlyList<Row> rows, IReadOnlyList<ImportedSession> sessions, TimeZoneInfo zone)
    {
        if (DuringGames(rows, sessions) is not { } counts) return null;
        var total = counts.During + counts.Outside;
        var since = Timeline.Local(counts.SinceUtc, zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        return $"Since {since}, the first game session copied from gamestats: {counts.During} of {total} problem{(total == 1 ? "" : "s")} " +
            $"happened during or at the end of a game session, {counts.Outside} outside one. That is when they happened, not why.";
    }
}

static class ReadingsExport
{
    /// <summary>
    /// The one-line text an export may carry for each problem that has readings, by entry id.
    /// The game's name is in it only if the owner has switched on "include the name in exports".
    /// </summary>
    public static Dictionary<string, string> Texts(IReadOnlyDictionary<string, ProblemReadings> byProblem, TimeZoneInfo zone, bool withNames) =>
        byProblem.ToDictionary(p => p.Key, p => ReadingsView.OneLine(p.Value, p.Value.Window.ProblemUtc, zone, withNames));
}
