using System.Globalization;

namespace PcLogbook;

/// <summary>Which side of a change a problem fell on.</summary>
enum Side { Before, Unknown, After }

/// <summary>One bar of a weekly chart. <paramref name="Problems"/> is null for a week the logbook doesn't cover.</summary>
sealed record WeekBar(string Label, int? Problems, bool HasChange, bool HasNote);

sealed record AfterResult(
    Row Change,
    int Weeks,
    int BeforeCount, double BeforeDays,
    int AfterCount, double AfterDays,
    int UnknownCount,
    int OtherChanges,
    List<WeekBar> Bars,
    int BarsBefore,
    List<(Row Problem, Side Side)> Problems);

sealed record KindStatus(string Category, int Recorded, DateTime LastUtc, double DaysSince);

sealed record StabilityResult(double? DaysSinceLastProblem, double DaysCovered, List<KindStatus> Kinds, List<WeekBar> Bars);

/// <summary>
/// The sums behind "What happened after this?" and Stability. Pure, like the rest of the
/// reasoning, so the self-test can run it with a made-up "now".
///
/// Throughout, a burst of identical problems on one day is one row and counts once, and hidden
/// rows take no part: the same rules as "What changed before this?".
/// </summary>
static class Analysis
{
    /// <summary>
    /// Counts the problems in the weeks before a change and the weeks after it.
    ///
    /// A change found by comparing snapshots has no exact time, only an earliest and a latest.
    /// "Before" then ends at the earliest and "after" starts at the latest; problems in between
    /// are counted separately as not known which side.
    ///
    /// Neither side reaches past what the logbook covers: before stops at its oldest entry, and
    /// after stops at now.
    /// </summary>
    public static AfterResult After(IReadOnlyList<Row> rows, Row change, DateTime nowUtc, int weeks)
    {
        var visible = rows.Where(r => !r.Hidden).ToList();
        var logStart = visible.Count > 0 ? visible.Min(r => r.TimeUtc) : change.TimeUtc;
        var beforeEdge = change.NotBeforeUtc ?? change.TimeUtc;
        var afterEdge = change.TimeUtc;
        var exact = change.NotBeforeUtc is null;
        var span = TimeSpan.FromDays(weeks * 7);

        var beforeFrom = beforeEdge - span < logStart ? (logStart < beforeEdge ? logStart : beforeEdge) : beforeEdge - span;
        var afterTo = afterEdge + span > nowUtc ? (nowUtc > afterEdge ? nowUtc : afterEdge) : afterEdge + span;

        Side? SideOf(DateTime t) =>
            t < beforeEdge ? (t >= beforeFrom ? Side.Before : null)
            : exact || t > afterEdge ? (t <= afterTo ? Side.After : null)
            : Side.Unknown;

        var problems = visible.Where(r => r.Kind == EntryKind.Problem)
            .Select(r => (Problem: r, Side: SideOf(r.TimeUtc)))
            .Where(x => x.Side is not null)
            .Select(x => (x.Problem, x.Side!.Value))
            .OrderByDescending(x => x.Problem.TimeUtc).ToList();

        // Other changes made in the "after" time, apart from this one and any made together with it.
        bool Own(Row r) => ReferenceEquals(r, change) || r.Ids[0] == change.Ids[0] || (change.GroupId is not null && r.GroupId == change.GroupId);
        var others = visible.Where(r => r.Kind == EntryKind.Change && !Own(r)).ToList();

        // One bar a week: the weeks before (oldest first), then the weeks after.
        var bars = new List<WeekBar>();
        WeekBar Bar(string label, DateTime from, DateTime to, bool covered) => new(label,
            covered ? visible.Count(r => r.Kind == EntryKind.Problem && r.TimeUtc >= from && r.TimeUtc < to) : null,
            others.Any(r => !r.IsNote && r.TimeUtc >= from && r.TimeUtc < to),
            others.Any(r => r.IsNote && r.TimeUtc >= from && r.TimeUtc < to));
        for (var k = weeks; k >= 1; k--)
        {
            var from = beforeEdge - TimeSpan.FromDays(k * 7);
            var to = from + TimeSpan.FromDays(7);
            bars.Add(Bar($"-{k}", from, to, covered: to > logStart));
        }
        for (var k = 0; k < weeks; k++)
        {
            var from = afterEdge + TimeSpan.FromDays(k * 7);
            bars.Add(Bar($"+{k + 1}", from, from + TimeSpan.FromDays(7), covered: from < nowUtc));
        }

        return new AfterResult(change, weeks,
            problems.Count(p => p.Item2 == Side.Before), (beforeEdge - beforeFrom).TotalDays,
            problems.Count(p => p.Item2 == Side.After), (afterTo - afterEdge).TotalDays,
            problems.Count(p => p.Item2 == Side.Unknown),
            others.Count(r => r.TimeUtc > afterEdge && r.TimeUtc <= afterTo),
            bars, weeks, problems);
    }

    /// <summary>
    /// How long it has been quiet, per kind of problem and overall, and the problems of each
    /// week with the weeks in which something changed marked. At most the last 52 weeks are
    /// charted. Weeks run Monday to Sunday in local time.
    /// </summary>
    public static StabilityResult Stability(IReadOnlyList<Row> rows, DateTime nowUtc, TimeZoneInfo zone)
    {
        var visible = rows.Where(r => !r.Hidden && r.TimeUtc <= nowUtc).ToList();
        var problems = visible.Where(r => r.Kind == EntryKind.Problem).ToList();

        var kinds = problems.GroupBy(r => r.Category)
            .Select(g => new KindStatus(g.Key, g.Sum(r => r.Count), g.Max(r => r.TimeUtc), (nowUtc - g.Max(r => r.TimeUtc)).TotalDays))
            .OrderBy(k => k.DaysSince).ToList();

        var bars = new List<WeekBar>();
        if (visible.Count > 0)
        {
            DateTime Monday(DateTime utc)
            {
                var local = Timeline.Local(utc, zone).Date;
                return local.AddDays(-(((int)local.DayOfWeek + 6) % 7));
            }
            var last = Monday(nowUtc);
            var first = Monday(visible.Min(r => r.TimeUtc));
            if ((last - first).TotalDays > 51 * 7) first = last.AddDays(-51 * 7);
            for (var week = first; week <= last; week = week.AddDays(7))
            {
                var inWeek = visible.Where(r => Monday(r.TimeUtc) == week).ToList();
                bars.Add(new WeekBar(week.ToString("d MMM", CultureInfo.InvariantCulture),
                    inWeek.Count(r => r.Kind == EntryKind.Problem),
                    inWeek.Any(r => r.Kind == EntryKind.Change && !r.IsNote),
                    inWeek.Any(r => r.IsNote)));
            }
        }

        return new StabilityResult(
            problems.Count > 0 ? (nowUtc - problems.Max(r => r.TimeUtc)).TotalDays : null,
            visible.Count > 0 ? (nowUtc - visible.Min(r => r.TimeUtc)).TotalDays : 0,
            kinds, bars);
    }
}
