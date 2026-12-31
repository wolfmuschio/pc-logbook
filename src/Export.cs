using System.Globalization;
using System.Text;

namespace PcLogbook;

enum ExportFormat { Markdown, Csv }

/// <summary>What to put in an export. Dates are local calendar days, both included.</summary>
sealed record ExportOptions(
    DateTime From,
    DateTime To,
    ExportFormat Format,
    bool Problems = true,
    bool Changes = true,
    bool Notes = true,
    bool PcDetails = true,
    bool Readings = false,
    bool Power = false);

/// <summary>
/// Writes a stretch of the timeline as Markdown (to read, or to paste into a forum post) or CSV
/// (for a spreadsheet). Pure: the same rows and options always give the same text, and the text
/// shown in the preview is the text that is saved.
///
/// What can't be in an export: serial numbers (the app never reads them) and hidden entries.
/// The PC's name and the user's name aren't stored either, but a driver path or a note you typed
/// could contain them, so every piece of text is passed through <see cref="Scrub"/> on the way out.
/// </summary>
static class Export
{
    public const string PcNamePlaceholder = "[PC name]";
    public const string UserNamePlaceholder = "[user name]";

    /// <summary>The names to keep out of an export on this PC.</summary>
    public static (string? PcName, string? UserName) NamesHere() => (Environment.MachineName, Environment.UserName);

    public static string Build(IReadOnlyList<Row> rows, IReadOnlyList<StateItem>? pc, ExportOptions options,
        TimeZoneInfo zone, DateTime nowUtc, (string? PcName, string? UserName) names, IReadOnlyDictionary<string, string>? readings = null)
    {
        // Names are taken out of each piece of text before it is formatted, because formatting
        // can change how a name is spelled (Markdown writes "a_b" as "a\_b"). The finished text
        // is then checked once more.
        string Clean(string s) => Scrub(s, names.PcName, names.UserName);
        var chosen = Select(rows, options, zone).Select(r => r with
        {
            Category = Clean(r.Category),
            Title = Clean(r.Title),
            Detail = r.Detail is null ? null : Clean(r.Detail),
            Attached = r.Attached is null ? null : Clean(r.Attached),
        }).ToList();
        // Readings copied from gamestats go out only if asked for. The caller has already left the game's name
        // out of this text unless the owner switched it on; here it is cleaned like everything else.
        var extra = options.Readings ? readings?.ToDictionary(r => r.Key, r => Clean(r.Value)) : null;
        var details = options.PcDetails ? pc?.Select(i => new StateItem(Clean(i.Group), Clean(i.Name), Clean(i.Value))).ToList() : null;
        var text = options.Format == ExportFormat.Csv
            ? Csv(chosen, zone, extra)
            : Markdown(chosen, details, options, zone, nowUtc, extra);
        return Clean(text);
    }

    /// <summary>The rows an export covers, oldest first, so it reads as a story.</summary>
    public static List<Row> Select(IReadOnlyList<Row> rows, ExportOptions options, TimeZoneInfo zone) =>
        rows.Where(r => !r.Hidden)
            // Starts and shutdowns go out only if asked for. Game sessions never do.
            .Where(r => r.IsPower ? options.Power : !r.IsSession && (r.IsNote ? options.Notes : r.Kind == EntryKind.Problem ? options.Problems : options.Changes))
            .Where(r => { var day = Timeline.Local(r.TimeUtc, zone).Date; return day >= options.From.Date && day <= options.To.Date; })
            .OrderBy(r => r.TimeUtc)
            .ToList();

    /// <summary>
    /// Replaces the PC's name and the user's name wherever they appear, whatever the letter case.
    /// Names shorter than three letters are left alone: replacing "pc" or "al" everywhere would
    /// wreck ordinary words and protect nobody.
    /// </summary>
    public static string Scrub(string text, string? pcName, string? userName)
    {
        text = Replace(text, pcName, PcNamePlaceholder);
        return Replace(text, userName, UserNamePlaceholder);

        static string Replace(string text, string? name, string with) =>
            string.IsNullOrWhiteSpace(name) || name.Trim().Length < 3 ? text : text.Replace(name.Trim(), with, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Markdown -----------------------------------------------------------------------------

    static string Markdown(List<Row> rows, IReadOnlyList<StateItem>? pc, ExportOptions options, TimeZoneInfo zone, DateTime nowUtc, Dictionary<string, string>? readings)
    {
        var text = new StringBuilder();
        var from = options.From.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var to = options.To.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        text.AppendLine(from == to ? $"# PC logbook: {from}" : $"# PC logbook: {from} to {to}").AppendLine();

        var problems = rows.Count(r => r.Kind == EntryKind.Problem);
        var notes = rows.Count(r => r.IsNote);
        var power = rows.Count(r => r.IsPower);
        var changes = rows.Count - problems - notes - power;
        text.AppendLine($"{Plural(problems, "problem")}, {Plural(changes, "change")} noticed by the app, {Plural(notes, "note")} written by hand" +
            (power > 0 ? $", {power} {(power == 1 ? "start or shutdown" : "starts and shutdowns")} of Windows" : "") + ". " +
            $"Oldest first; times are local ({Offset(zone, nowUtc)}). Exported {Timeline.Local(nowUtc, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
        text.AppendLine();
        text.AppendLine("This lists what was recorded, in order. It doesn't say what caused what.").AppendLine();

        if (pc is { Count: > 0 })
        {
            text.AppendLine("## The PC").AppendLine();
            foreach (var group in pc.GroupBy(i => i.Group))
                text.AppendLine($"- **{Md(group.Key)}:** " + string.Join("; ", group.Select(i => $"{Md(i.Name)} {Md(i.Value)}")));
            text.AppendLine();
        }

        text.AppendLine("## Timeline").AppendLine();
        if (rows.Count == 0) text.AppendLine("Nothing was recorded in this time.");
        foreach (var day in rows.GroupBy(r => Timeline.Local(r.TimeUtc, zone).Date))
        {
            text.AppendLine($"### {day.Key.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture)}").AppendLine();
            foreach (var row in day)
            {
                var time = Timeline.Local(row.TimeUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                var more = More(row, zone, readings);
                text.AppendLine($"- {time} **{row.KindWord}** ({Md(row.Category)}): {Md(What(row))}" + (more.Count > 0 ? " — " + Md(string.Join("; ", more)) : ""));
            }
            text.AppendLine();
        }
        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>Keeps recorded text from being read as Markdown: one line, with its special characters escaped.</summary>
    static string Md(string s)
    {
        var text = new StringBuilder(s.Length + 8);
        foreach (var c in s.ReplaceLineEndings(" "))
        {
            if (c is '\\' or '*' or '_' or '`' or '<' or '>' or '[' or ']' or '|' or '#') text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }

    // ---- CSV ----------------------------------------------------------------------------------

    static string Csv(List<Row> rows, TimeZoneInfo zone, Dictionary<string, string>? readings)
    {
        // Rows made together share a number, counted in the order the groups appear.
        var groups = rows.Where(r => r.GroupId is not null && r.GroupSize > 1).Select(r => r.GroupId!).Distinct().ToList();

        var text = new StringBuilder();
        text.Append(string.Join(",", ["Date", "Time", "Kind", "Category", "What", "More", "Times that day", "Made together (group)"])).Append("\r\n");
        foreach (var row in rows)
        {
            var local = Timeline.Local(row.TimeUtc, zone);
            var group = row.GroupId is not null ? groups.IndexOf(row.GroupId) + 1 : 0;
            string[] cells =
            [
                local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                local.ToString("HH:mm", CultureInfo.InvariantCulture),
                row.KindWord,
                row.Category,
                row.Title,
                string.Join("; ", More(row, zone, readings)),
                row.Count.ToString(CultureInfo.InvariantCulture),
                group > 0 ? group.ToString(CultureInfo.InvariantCulture) : "",
            ];
            text.Append(string.Join(",", cells.Select(Cell))).Append("\r\n");
        }
        return text.ToString();
    }

    /// <summary>
    /// One CSV cell: on one line, quoted when it needs to be. Text that a spreadsheet would run
    /// as a formula (starting with = + - or @) gets a leading apostrophe, so opening the file
    /// can't run anything a driver name or a note happened to contain.
    /// </summary>
    static string Cell(string s)
    {
        s = s.ReplaceLineEndings(" ");
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t') s = "'" + s;
        return s.Contains(',') || s.Contains('"') || s.StartsWith(' ') || s.EndsWith(' ') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    // ---- Shared -------------------------------------------------------------------------------

    static string What(Row row) => row.Title + (row.Count > 1 ? $" (x{row.Count})" : "");

    static List<string> More(Row row, TimeZoneInfo zone, Dictionary<string, string>? readings)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Detail)) parts.Add(row.Detail.ReplaceLineEndings(" ").Trim());
        if (row.NotBeforeUtc is { } after)
            parts.Add($"noticed at this time; it happened some time after {Timeline.Local(after, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");
        if (row.GroupSize > 1) parts.Add($"one of {row.GroupSize} changes made together");
        if (!string.IsNullOrWhiteSpace(row.Attached)) parts.Add("note: " + row.Attached.ReplaceLineEndings(" ").Trim());
        if (readings is not null && row.Kind == EntryKind.Problem && !row.IsNote && row.Ids.Select(id => readings.GetValueOrDefault(id)).FirstOrDefault(t => t is not null) is { } text) parts.Add(text);
        return parts;
    }

    static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    static string Offset(TimeZoneInfo zone, DateTime nowUtc)
    {
        var offset = zone.GetUtcOffset(nowUtc);
        return offset == TimeSpan.Zero ? "UTC" : $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}";
    }

    /// <summary>Saves an export. CSV gets the mark that makes spreadsheets read it as UTF-8.</summary>
    public static void Save(string path, string text, ExportFormat format) =>
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == ExportFormat.Csv));
}
