using System.Globalization;
using System.Text.RegularExpressions;

namespace PcLogbook;

/// <summary>
/// One row of the timeline as shown: an automatic entry (or several identical ones on one day),
/// or a note. <paramref name="Ids"/> are the stored entries behind it, so hiding the row or
/// attaching a note applies to all of them.
/// </summary>
sealed record Row(
    IReadOnlyList<string> Ids,
    DateTime TimeUtc,
    EntryKind Kind,
    string Category,
    string Title,
    string? Detail,
    DateTime? NotBeforeUtc,
    bool IsNote,
    string? GroupId,
    int GroupSize,
    bool Hidden,
    string? Attached,
    int Count)
{
    /// <summary>A game session copied from gamestats. Shown on the timeline only: it is neither a change nor a problem, and no count or comparison includes it.</summary>
    public bool IsSession { get; init; }

    /// <summary>A start, shutdown or restart, if the owner turned those on. Shown on the timeline only, like a game session.</summary>
    public bool IsPower { get; init; }

    public string KindWord => IsSession ? "Game" : IsPower ? PowerView.KindWord : IsNote ? "Note" : Kind == EntryKind.Problem ? "Problem" : "Change";
}

/// <summary>When a change was made, relative to the problems it is being weighed against.</summary>
enum Timing
{
    /// <summary>In the problem-free time before the problems started. These are the ones to look at first.</summary>
    WhileQuiet,
    /// <summary>After the problems had already started, so it can't be what started them.</summary>
    AfterStart,
    /// <summary>Before an earlier problem; the PC went quiet again after it.</summary>
    BeforeEarlierProblem,
    /// <summary>Found by comparing snapshots, and the two possible times fall on different sides.</summary>
    Uncertain,
}

sealed record BeforeResult(
    Row Problem,
    DateTime RunStartUtc,
    int RunCount,
    double? QuietDays,
    DateTime WindowStartUtc,
    List<(Row Change, Timing Timing)> Changes);

/// <summary>Builds what the window shows from what is stored. Pure, so the self-test can run it.</summary>
static partial class Timeline
{
    public static List<Row> Build(
        IEnumerable<(string Id, Entry Entry)> entries,
        IEnumerable<Note> notes,
        IReadOnlyDictionary<string, Mark> marks,
        bool includeHidden,
        TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var auto = entries.Select(x => (Ids: new List<string> { x.Id }, x.Entry)).ToList();

        // A driver update that arrives through Windows Update is logged twice, seconds apart: once
        // as the update, once as the driver change. The driver change says more (from, to), so
        // the update is folded into it.
        foreach (var driver in auto.Where(x => x.Entry.Category == Parsers.Driver).ToList())
        {
            var version = NewVersion().Match(driver.Entry.Title);
            if (!version.Success) continue;
            var same = auto.FirstOrDefault(x => x.Entry.Category == Parsers.WindowsUpdate
                && (x.Entry.TimeUtc - driver.Entry.TimeUtc).Duration() <= TimeSpan.FromMinutes(2)
                && x.Entry.Title.Contains(version.Groups[1].Value, StringComparison.Ordinal));
            if (same.Entry is null) continue;
            auto.Remove(same);
            var i = auto.IndexOf(driver);
            driver.Ids.AddRange(same.Ids);
            var detail = driver.Entry.Detail is null ? "arrived through Windows Update" : driver.Entry.Detail + "; arrived through Windows Update";
            auto[i] = (driver.Ids, driver.Entry with { Detail = detail });
        }

        var rows = new List<Row>();

        // Identical entries on one day (a burst of corrected errors, say) are one row with a count.
        foreach (var same in auto.GroupBy(x => (Day: Local(x.Entry.TimeUtc, zone).Date, x.Entry.Kind, x.Entry.Category, x.Entry.Title, x.Entry.Detail, x.Entry.NotBeforeUtc)))
        {
            var first = same.MinBy(x => x.Entry.TimeUtc);
            var ids = same.SelectMany(x => x.Ids).ToList();
            var mine = ids.Select(id => marks.TryGetValue(id, out var m) ? m : null).OfType<Mark>().ToList();
            rows.Add(new Row(ids, first.Entry.TimeUtc, first.Entry.Kind, first.Entry.Category, first.Entry.Title, first.Entry.Detail,
                first.Entry.NotBeforeUtc, IsNote: false, GroupId: null, GroupSize: 1,
                Hidden: mine.Any(m => m.Hidden), Attached: mine.Select(m => m.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
                Count: same.Sum(x => x.Entry.Count)));
        }

        var noteList = notes.ToList();
        foreach (var n in noteList)
        {
            var groupSize = n.GroupId is null ? 1 : noteList.Count(o => o.GroupId == n.GroupId);
            rows.Add(new Row([n.Id], n.TimeUtc, EntryKind.Change, n.Kind, n.Title, string.IsNullOrWhiteSpace(n.Text) ? null : n.Text,
                null, IsNote: true, GroupId: groupSize > 1 ? n.GroupId : null, GroupSize: groupSize, Hidden: false, Attached: null, Count: 1));
        }

        return rows.Where(r => includeHidden || !r.Hidden)
                   .OrderByDescending(r => r.TimeUtc).ThenBy(r => r.GroupId, StringComparer.Ordinal).ThenBy(r => r.Title, StringComparer.Ordinal)
                   .ToList();
    }

    /// <summary>
    /// The rows the timeline lists, given which kinds are ticked. A note is the owner's own, and
    /// goes by its own tick-box although it counts as a change everywhere else.
    /// </summary>
    public static List<Row> Ticked(IEnumerable<Row> rows, IEnumerable<Row> sessionRows, IEnumerable<Row> powerRows,
        bool problems, bool changes, bool notes, bool sessions, bool power)
    {
        var kept = rows.Where(r => r.IsNote ? notes : r.Kind == EntryKind.Problem ? problems : changes);
        // Sessions and starts and shutdowns are slotted in by time. A stable sort, so the logbook's own rows keep their order.
        if (sessions) kept = kept.Concat(sessionRows);
        if (power) kept = kept.Concat(powerRows);
        return sessions || power ? kept.OrderByDescending(r => r.TimeUtc).ToList() : kept.ToList();
    }

    /// <summary>The version a driver entry says the driver changed to: "... from 1.0 to 2.0 (3 devices)" gives 2.0.</summary>
    [GeneratedRegex(@" to (\d[\w.]*)(?: \(\d+ devices\))?$")]
    private static partial Regex NewVersion();

    public static DateTime Local(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    /// <summary>
    /// Answers "what changed before this?" for one problem.
    ///
    /// Problems often come in runs. What matters is what changed before the run started, so the
    /// run is found first: going back from the chosen problem, each earlier problem belongs to
    /// the same run if it is less than <paramref name="quietDays"/> before the next. The changes
    /// listed are those from <paramref name="lookBackDays"/> before the run started, up to the
    /// chosen problem, closest first, each marked with when it was made relative to the run.
    /// Hidden rows take no part. It shows order, never cause.
    /// </summary>
    public static BeforeResult Before(IReadOnlyList<Row> rows, Row problem, int lookBackDays, int quietDays)
    {
        var problems = rows.Where(r => r.Kind == EntryKind.Problem && !r.Hidden && r.TimeUtc < problem.TimeUtc)
                           .OrderByDescending(r => r.TimeUtc).ToList();

        // A burst of identical problems on one day is one row, and counts once: forty corrected
        // errors in an afternoon are one thing that happened, not forty.
        var runStart = problem.TimeUtc;
        var runCount = 1;
        Row? earlier = null;                 // the last problem before the run
        foreach (var p in problems)
        {
            if (runStart - p.TimeUtc >= TimeSpan.FromDays(quietDays)) { earlier = p; break; }
            runStart = p.TimeUtc;
            runCount++;
        }

        // The run may carry on after the chosen problem; those count towards its size too.
        var runEnd = problem.TimeUtc;
        foreach (var p in rows.Where(r => r.Kind == EntryKind.Problem && !r.Hidden && r.TimeUtc > problem.TimeUtc).OrderBy(r => r.TimeUtc))
        {
            if (p.TimeUtc - runEnd >= TimeSpan.FromDays(quietDays)) break;
            runEnd = p.TimeUtc;
            runCount++;
        }

        var windowStart = runStart - TimeSpan.FromDays(lookBackDays);
        Timing At(DateTime t) => t >= runStart ? Timing.AfterStart
            : earlier is not null && t < earlier.TimeUtc ? Timing.BeforeEarlierProblem
            : Timing.WhileQuiet;

        var changes = new List<(Row, Timing)>();
        foreach (var r in rows.Where(r => r.Kind == EntryKind.Change && !r.Hidden))
        {
            if (r.NotBeforeUtc is { } notBefore)
            {
                // Found by comparing snapshots: it happened somewhere between the two times.
                if (notBefore >= problem.TimeUtc || r.TimeUtc < windowStart) continue;
                var early = At(notBefore < windowStart ? windowStart : notBefore);
                var late = r.TimeUtc > problem.TimeUtc ? (Timing?)null : At(r.TimeUtc);
                changes.Add((r, late == early ? early : Timing.Uncertain));
            }
            else if (r.TimeUtc >= windowStart && r.TimeUtc < problem.TimeUtc)
            {
                changes.Add((r, At(r.TimeUtc)));
            }
        }

        return new BeforeResult(problem, runStart, runCount,
            earlier is null ? null : (runStart - earlier.TimeUtc).TotalDays,
            windowStart, changes.OrderByDescending(c => c.Item1.TimeUtc).ToList());
    }
}

/// <summary>
/// The sentences the app uses about order and timing. Kept in one place so the self-test can
/// check them: the app says what happened in what order, and never says what caused what.
/// </summary>
static class Wording
{
    public static string TimingText(Timing timing, int runCount) => timing switch
    {
        Timing.WhileQuiet => runCount > 1 ? "In the quiet time before these problems started" : "In the quiet time before this problem",
        Timing.AfterStart => "After these problems had already started",
        Timing.BeforeEarlierProblem => "Before an earlier problem",
        _ => "Not known exactly when; it may have been before or after",
    };

    public static string MadeTogether(int count) =>
        $"One of {count} changes made together, so any one of them could be responsible.";

    public static string Run(BeforeResult r, TimeZoneInfo zone)
    {
        var started = Timeline.Local(r.RunStartUtc, zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var text = r.RunCount > 1
            ? $"This is one of a run of {r.RunCount} problems that started on {started}."
            : "This problem stands on its own; there was no other shortly before it.";
        text += r.QuietDays is { } days
            ? $" Before {(r.RunCount > 1 ? "the run" : "it")}, the PC had gone {Days(days)} without a problem."
            : " The logbook has no earlier problem.";
        return text;
    }

    public static string Summary(BeforeResult r, int lookBackDays)
    {
        var quiet = r.Changes.Count(c => c.Timing == Timing.WhileQuiet);
        var since = r.RunCount > 1 ? $"the {lookBackDays} days before the run started, and since" : $"the {lookBackDays} days before it";
        var text = r.Changes.Count switch
        {
            0 => $"No changes are recorded in {since}.",
            1 => $"1 change is recorded in {since}.",
            _ => $"{r.Changes.Count} changes are recorded in {since}.",
        };
        if (r.Changes.Count > 0)
            text += quiet switch
            {
                0 => " None was made in the quiet time before.",
                1 => " 1 was made in the quiet time before; it is listed first to look at.",
                _ => $" {quiet} were made in the quiet time before; they are the first to look at.",
            };
        return text + " This shows the order things happened in. What it means is for you to judge.";
    }

    // ---- What happened after this? ------------------------------------------------------------

    /// <summary>
    /// The sentences for "What happened after this?", one per line. What they say is what was
    /// recorded on each side of the change, and in which order; never that the change did it.
    /// </summary>
    public static List<string> After(AfterResult r)
    {
        var grouped = r.Change.GroupSize > 1;
        var thisChange = grouped ? $"these {r.Change.GroupSize} changes" : "this change";
        var lines = new List<string>();

        if (r.BeforeDays < 1)
            lines.Add($"The logbook has nothing from before {thisChange} to compare with. In the {Span(r.AfterDays)} since: {Count(r.AfterCount, r.AfterDays)}.");
        else
            lines.Add($"In the {Span(r.BeforeDays)} before: {Count(r.BeforeCount, r.BeforeDays)}. In the {Span(r.AfterDays)} since: {Count(r.AfterCount, r.AfterDays)}.");

        if (r.AfterDays < 7 && r.AfterCount == 0)
            lines.Add($"It has been only {Days(r.AfterDays)}; too soon to say whether anything is different.");
        else if (r.BeforeCount > 0 && r.AfterCount == 0)
            lines.Add(grouped
                ? $"The problems stopped after these {r.Change.GroupSize} changes, made together, so any one of them could be the fix."
                : "The problems stopped after this change.");
        else if (r.BeforeCount == 0 && r.AfterCount > 0 && r.BeforeDays >= 7)
            lines.Add(grouped
                ? $"The problems started after these {r.Change.GroupSize} changes, made together, so any one of them could be responsible."
                : "The problems started after this change.");
        else if (r.BeforeCount > 0 && r.AfterCount > 0)
            lines.Add($"Problems were recorded both before and after {thisChange}.");
        else if (r.BeforeCount == 0 && r.AfterCount == 0)
            lines.Add("No problems were recorded on either side.");

        if (r.UnknownCount > 0)
            lines.Add($"{Plural(r.UnknownCount, "problem")} fell in the time when this change was made, so it isn't known which side {(r.UnknownCount == 1 ? "it belongs" : "they belong")} on.");
        if (r.OtherChanges > 0)
            lines.Add($"{Plural(r.OtherChanges, "other change")} {(r.OtherChanges == 1 ? "was" : "were")} recorded in the {Span(r.AfterDays)} since, so {(grouped ? "these are" : "this is")} not the only thing that differs.");
        lines.Add("This shows what was recorded, in order. What it means is for you to judge.");
        return lines;
    }

    /// <summary>"6 problems (0.8 a week)", "1 problem", "none".</summary>
    static string Count(int count, double days)
    {
        if (count == 0) return "none";
        var text = Plural(count, "problem");
        return days >= 14 ? $"{text} ({(count / (days / 7)).ToString("0.#", CultureInfo.InvariantCulture)} a week)" : text;
    }

    static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>A length of time in whole days up to two weeks, then in whole weeks.</summary>
    public static string Span(double days) =>
        days < 14 ? Days(days) : $"{Math.Round(days / 7):0} weeks";

    // ---- Stability ----------------------------------------------------------------------------

    public static string Stability(StabilityResult r) => r.DaysSinceLastProblem switch
    {
        null when r.DaysCovered < 1 => "The logbook is empty so far.",
        null => $"No problem has been recorded in the {Span(r.DaysCovered)} the logbook covers.",
        { } days => $"{Capital(Days(days))} since the last problem. The logbook covers {Span(r.DaysCovered)}.",
    };

    static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    public static string Days(double days) =>
        days < 1 ? "less than a day" : Math.Floor(days) == 1 ? "1 day" : $"{Math.Floor(days):0} days";

    /// <summary>"3 days before", "5 hours before", for a change relative to a problem.</summary>
    public static string HowLongBefore(DateTime changeUtc, DateTime problemUtc)
    {
        var gap = problemUtc - changeUtc;
        if (gap < TimeSpan.Zero) return "noticed afterwards";
        if (gap.TotalHours < 1) return $"{Math.Max(1, Math.Round(gap.TotalMinutes)):0} min before";
        if (gap.TotalHours < 48) return $"{Math.Round(gap.TotalHours):0} hours before";
        return $"{Math.Floor(gap.TotalDays):0} days before";
    }
}
