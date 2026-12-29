using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcLogbook;

/// <summary>The owner's choices about readings. Everything is off until they turn it on.</summary>
sealed class ReadingsSettings
{
    /// <summary>Read sessions from <see cref="Folder"/> at each snapshot.</summary>
    [JsonPropertyName("on")] public bool On { get; set; }
    [JsonPropertyName("folder")] public string? Folder { get; set; }
    /// <summary>
    /// The folder the owner last looked at and confirmed in the window. Nothing is imported from
    /// any other folder. This catches a folder changed by mistake or by half an edit; it is not a
    /// defence against a program that can write this file, which can set both. Such a program
    /// already runs as the owner. Whatever the folder, it must still pass the folder check.
    /// </summary>
    [JsonPropertyName("confirmedFolder")] public string? ConfirmedFolder { get; set; }
    [JsonPropertyName("importNames")] public bool ImportNames { get; set; }
    [JsonPropertyName("exportNames")] public bool ExportNames { get; set; }

    public bool FolderIsConfirmed => !string.IsNullOrWhiteSpace(Folder) &&
        string.Equals(Folder.TrimEnd('\\'), ConfirmedFolder?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>A game session as the logbook keeps it: a summary, and never the file it came from.</summary>
sealed record ImportedSession(string Id, DateTime StartUtc, DateTime EndUtc, double Seconds, int Readings,
    double?[] Average, double?[] Maximum, string? Name, string Sha256, long Bytes, DateTime ImportedUtc);

/// <summary>The readings from the ten minutes before one problem. Empty if the session had none then.</summary>
sealed record ImportedWindow(string SessionId, string ProblemId, DateTime ProblemUtc, List<Reading> Readings);

/// <summary>
/// The logbook's own copy of imported readings, in its data folder:
///   settings.json             the owner's choices
///   readings-sessions.jsonl   one summary per imported session
///   readings-windows.jsonl    the ten minutes of readings before a problem, one line per problem
///   readings-report.json      what the last import found and skipped
/// Unlike the timeline's files these can be rewritten and deleted, because the owner can ask
/// for imported data, or just the game names in it, to be removed.
/// </summary>
sealed class ReadingsStore(Store store)
{
    public const string Source = "gamestats";

    string SettingsPath => Path.Combine(store.Folder, "settings.json");
    string SessionsPath => Path.Combine(store.Folder, "readings-sessions.jsonl");
    string WindowsPath => Path.Combine(store.Folder, "readings-windows.jsonl");
    string ReportPath => Path.Combine(store.Folder, "readings-report.json");

    static readonly JsonSerializerOptions LineFormat = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    static readonly JsonSerializerOptions PageFormat = new(LineFormat) { WriteIndented = true };

    sealed class SettingsFile
    {
        [JsonPropertyName("readings")] public ReadingsSettings? Readings { get; set; }
    }

    sealed class StoredSession
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("start")] public string? Start { get; set; }
        [JsonPropertyName("end")] public string? End { get; set; }
        [JsonPropertyName("seconds")] public double Seconds { get; set; }
        [JsonPropertyName("readings")] public int Readings { get; set; }
        [JsonPropertyName("average")] public Dictionary<string, double>? Average { get; set; }
        [JsonPropertyName("maximum")] public Dictionary<string, double>? Maximum { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("bytes")] public long Bytes { get; set; }
        [JsonPropertyName("imported")] public string? Imported { get; set; }
    }

    sealed class StoredWindow
    {
        [JsonPropertyName("session")] public string? Session { get; set; }
        [JsonPropertyName("problem")] public string? Problem { get; set; }
        [JsonPropertyName("problemTime")] public string? ProblemTime { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("readings")] public List<Dictionary<string, JsonElement>>? Readings { get; set; }
    }

    sealed class StoredReport
    {
        [JsonPropertyName("at")] public string? At { get; set; }
        [JsonPropertyName("lines")] public List<string>? Lines { get; set; }
    }

    // ---- Settings -----------------------------------------------------------------------------

    public ReadingsSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath) && new FileInfo(SettingsPath).Length < 64 * 1024)
                return JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(SettingsPath, Encoding.UTF8), PageFormat)?.Readings ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new(); // unreadable settings mean "off", never "on"
    }

    public void SaveSettings(ReadingsSettings settings) =>
        store.WriteSafely(SettingsPath, JsonSerializer.Serialize(new SettingsFile { Readings = settings }, PageFormat) + "\n");

    // ---- Sessions and windows -----------------------------------------------------------------

    /// <summary>What makes a session the same session: the moment it started.</summary>
    public static string SessionId(DateTime startUtc) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("session|" + startUtc.Ticks)), 0, 8).ToLowerInvariant();

    public List<ImportedSession> LoadSessions()
    {
        var all = new List<ImportedSession>();
        foreach (var line in ReadOwnLines(SessionsPath))
        {
            try
            {
                var s = JsonSerializer.Deserialize<StoredSession>(line, LineFormat);
                if (s?.Id is null || ParseTime(s.Start) is not { } start || ParseTime(s.End) is not { } end) continue;
                all.Add(new ImportedSession(s.Id, start, end, s.Seconds, s.Readings, FromMap(s.Average), FromMap(s.Maximum),
                    SessionReader.CleanName(s.Name), s.Sha256 ?? "", s.Bytes, ParseTime(s.Imported) ?? start));
            }
            catch (JsonException) { }
        }
        return all.OrderBy(s => s.StartUtc).ToList();
    }

    public void SaveSessions(IEnumerable<ImportedSession> sessions)
    {
        var text = new StringBuilder();
        foreach (var s in sessions.OrderBy(s => s.StartUtc))
            text.Append(JsonSerializer.Serialize(new StoredSession
            {
                Id = s.Id, Source = Source, Start = Iso(s.StartUtc), End = Iso(s.EndUtc), Seconds = Math.Round(s.Seconds), Readings = s.Readings,
                Average = ToMap(s.Average), Maximum = ToMap(s.Maximum), Name = s.Name, Sha256 = s.Sha256, Bytes = s.Bytes, Imported = Iso(s.ImportedUtc),
            }, LineFormat)).Append('\n');
        store.WriteSafely(SessionsPath, text.ToString());
    }

    public List<ImportedWindow> LoadWindows()
    {
        var all = new List<ImportedWindow>();
        foreach (var line in ReadOwnLines(WindowsPath))
        {
            try
            {
                var w = JsonSerializer.Deserialize<StoredWindow>(line, LineFormat);
                if (w?.Session is null || w.Problem is null || ParseTime(w.ProblemTime) is not { } at) continue;
                var readings = new List<Reading>();
                foreach (var stored in w.Readings ?? [])
                {
                    if (!stored.TryGetValue("t", out var t) || t.ValueKind != JsonValueKind.String || ParseTime(t.GetString()) is not { } time) continue;
                    var values = new double?[ReadingField.All.Length];
                    for (var i = 0; i < values.Length; i++)
                        if (stored.TryGetValue(ReadingField.All[i].Key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var number) && double.IsFinite(number))
                            values[i] = number;
                    readings.Add(new Reading(time, values));
                }
                all.Add(new ImportedWindow(w.Session, w.Problem, at, readings));
            }
            catch (JsonException) { }
        }
        return all;
    }

    public void AddWindows(IReadOnlyCollection<ImportedWindow> windows)
    {
        if (windows.Count == 0) return;
        var text = new StringBuilder(File.Exists(WindowsPath) ? File.ReadAllText(WindowsPath, Encoding.UTF8) : "");
        if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
        foreach (var w in windows)
        {
            var readings = w.Readings.Select(r =>
            {
                var map = new Dictionary<string, object> { ["t"] = Iso(r.TimeUtc) };
                for (var i = 0; i < r.Values.Length; i++)
                    if (r.Values[i] is { } v) map[ReadingField.All[i].Key] = v;
                return map;
            }).ToList();
            text.Append(JsonSerializer.Serialize(new { session = w.SessionId, problem = w.ProblemId, problemTime = Iso(w.ProblemUtc), source = Source, readings }, LineFormat)).Append('\n');
        }
        store.WriteSafely(WindowsPath, text.ToString());
    }

    /// <summary>Removes every imported summary and reading. The owner's choices in settings stay.</summary>
    public void RemoveAll()
    {
        // A save that was cut short leaves a ".tmp" copy beside the file; that goes too.
        foreach (var path in new[] { SessionsPath, WindowsPath, ReportPath })
            foreach (var file in new[] { path, path + ".tmp" })
                if (File.Exists(file)) File.Delete(file);
    }

    /// <summary>Removes the game names already stored, and leaves the summaries and readings. Returns how many.</summary>
    public int RemoveNames()
    {
        // A save that was cut short may have left a copy with names in it.
        if (File.Exists(SessionsPath + ".tmp")) File.Delete(SessionsPath + ".tmp");
        var sessions = LoadSessions();
        var named = sessions.Count(s => s.Name is not null);
        if (named > 0) SaveSessions(sessions.Select(s => s with { Name = null }));
        return named;
    }

    // ---- The last import's report -------------------------------------------------------------

    public void SaveReport(ImportReport report) =>
        store.WriteSafely(ReportPath, JsonSerializer.Serialize(new StoredReport { At = Iso(report.AtUtc), Lines = report.Lines() }, PageFormat) + "\n");

    public (DateTime AtUtc, List<string> Lines)? LoadReport()
    {
        try
        {
            if (!File.Exists(ReportPath) || new FileInfo(ReportPath).Length > 256 * 1024) return null;
            var r = JsonSerializer.Deserialize<StoredReport>(File.ReadAllText(ReportPath, Encoding.UTF8), PageFormat);
            return r?.Lines is null || ParseTime(r.At) is not { } at ? null : (at, r.Lines);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- Helpers ------------------------------------------------------------------------------

    static IEnumerable<string> ReadOwnLines(string path) =>
        File.Exists(path) ? File.ReadLines(path, Encoding.UTF8).Where(l => l.Length > 0) : [];

    static Dictionary<string, double>? ToMap(double?[] values)
    {
        var map = new Dictionary<string, double>();
        for (var i = 0; i < values.Length; i++)
            if (values[i] is { } v) map[ReadingField.All[i].Key] = v;
        return map.Count == 0 ? null : map;
    }

    static double?[] FromMap(Dictionary<string, double>? map)
    {
        var values = new double?[ReadingField.All.Length];
        if (map is null) return values;
        for (var i = 0; i < values.Length; i++)
            if (map.TryGetValue(ReadingField.All[i].Key, out var v) && double.IsFinite(v)) values[i] = v;
        return values;
    }

    static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    static DateTime? ParseTime(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
}

/// <summary>What one look at, or import from, the folder found. Nothing is skipped without being counted here.</summary>
sealed class ImportReport
{
    public DateTime AtUtc;
    /// <summary>Set when the folder couldn't be read at all: the whole message.</summary>
    public string? Problem;
    /// <summary>True if results were stored; false for a look.</summary>
    public bool Stored;
    public int Added, Already, WindowsAdded, NamesFilled;
    public DateTime? FirstUtc, LastUtc;
    public SortedDictionary<string, int> FilesSkipped = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> LinesSkipped = new(StringComparer.Ordinal);
    public string? StoppedEarly;

    /// <summary>Sessions that could be read, whether new or imported before.</summary>
    public int Readable => Added + Already;

    public void SkipFile(string why) => FilesSkipped[why] = FilesSkipped.GetValueOrDefault(why) + 1;

    public List<string> Lines()
    {
        if (Problem is not null) return [Problem];
        var lines = new List<string>();
        static string Day(DateTime? utc) => utc?.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) ?? "";
        if (Readable == 0)
            lines.Add("This doesn't look like a gamestats data folder this logbook can use: no session file in it could be read.");
        else
        {
            lines.Add($"{Readable} session(s) recorded by gamestats could be read, from {Day(FirstUtc)} to {Day(LastUtc)}.");
            lines.Add(Stored
                ? $"{Added} added. {Already} had been imported before."
                : $"{Added} would be added; {Already} have been imported before. Nothing was stored.");
            if (WindowsAdded > 0) lines.Add($"The ten minutes of readings before {WindowsAdded} problem(s) {(Stored ? "were" : "would be")} copied.");
            if (NamesFilled > 0) lines.Add($"The game's name {(Stored ? "was" : "would be")} filled in for {NamesFilled} earlier session(s).");
        }
        foreach (var (why, count) in FilesSkipped) lines.Add($"{count} file(s) not read: {why}.");
        foreach (var (why, count) in LinesSkipped) lines.Add($"{count} line(s) skipped: {why}.");
        if (StoppedEarly is not null) lines.Add(StoppedEarly);
        return lines;
    }
}

/// <summary>Looks at a gamestats data folder and, if asked, copies what the logbook keeps from it.</summary>
static class ReadingsImport
{
    /// <summary>A whole day of readings is about 10 MB.</summary>
    public const long MaxFileBytes = 32 * 1024 * 1024;
    public const int MaxFiles = 5000;
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(20);
    /// <summary>A file written this recently may belong to a game still running. It is read next time.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    /// <summary>
    /// How far a session's last reading may be from "the PC stopped" and still be taken as the
    /// same event. Windows' own time for a stop is approximate. To be settled against real cases.
    /// </summary>
    public static readonly TimeSpan StopMatch = TimeSpan.FromMinutes(10);

    /// <summary>Problems that end a session: the PC stopped. Others happen while it carries on.</summary>
    public static bool IsStop(string category) => category is Parsers.UnexpectedShutdown or Parsers.BlueScreen;

    /// <summary>Whether a problem belongs with a session: it stopped the PC as the session ended, or happened during it.</summary>
    public static bool Matches(Entry problem, DateTime startUtc, DateTime endUtc) => IsStop(problem.Category)
        ? (problem.TimeUtc - endUtc).Duration() <= StopMatch
        : problem.TimeUtc >= startUtc - TimeSpan.FromSeconds(5) && problem.TimeUtc <= endUtc + TimeSpan.FromSeconds(60);

    /// <summary>
    /// Run after each snapshot, once the snapshot has let go of the data folder's lock. Imports
    /// only if the owner turned readings on and the folder is the one they confirmed. Whatever
    /// goes wrong here is reported in a line and never stops the snapshot.
    /// </summary>
    public static void AtSnapshot(Store store, List<string> notes)
    {
        try
        {
            var readings = new ReadingsStore(store);
            var settings = readings.LoadSettings();
            if (!settings.On) return;
            if (!settings.FolderIsConfirmed)
            {
                notes.Add("Readings: the folder isn't the one that was confirmed, so nothing was imported. Look at it and confirm it in the window.");
                return;
            }
            var folder = settings.Folder!;
            var report = Run(store, folder, save: true, settings.ImportNames, DateTime.UtcNow, ReadingsFolder.Probe.Windows, () =>
            {
                // Asked again just before storing: the owner may have turned things off in the window meanwhile.
                var now = readings.LoadSettings();
                return (now.On && now.FolderIsConfirmed && string.Equals(now.Folder, folder, StringComparison.OrdinalIgnoreCase), now.ImportNames);
            });
            using (store.Lock()) readings.SaveReport(report);
            if (report.Problem is not null) notes.Add("Readings: " + report.Problem);
        }
        // Deliberately everything: reading another program's files must never be able to break the logbook itself.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            notes.Add("Readings couldn't be imported: " + Store.Shown(e.Message));
        }
    }

    /// <summary>
    /// Looks at the folder and, if <paramref name="save"/>, stores what is new. The reading is done
    /// without the data folder's lock, because it can take a while; the lock is taken only to
    /// store, and what is stored is merged into what is there by then. So the caller must not hold
    /// the lock. <paramref name="recheck"/> is asked, under the lock, whether to store at all and
    /// whether names are still wanted.
    /// </summary>
    public static ImportReport Run(Store store, string folder, bool save, bool importNames, DateTime nowUtc, ReadingsFolder.Probe probe,
        Func<(bool Store, bool Names)>? recheck = null)
    {
        var report = new ImportReport { AtUtc = nowUtc, Stored = save };
        if (ReadingsFolder.Problem(folder, probe) is { } problem) { report.Problem = problem; return report; }

        var readings = new ReadingsStore(store);
        var sessions = readings.LoadSessions();
        // By hand, not ToDictionary: a line repeated in the logbook's own file must not stop every import.
        var byStart = new Dictionary<DateTime, ImportedSession>();
        foreach (var s in sessions) byStart.TryAdd(s.StartUtc, s);
        var have = readings.LoadWindows().Select(w => (w.SessionId, w.ProblemId)).ToHashSet();
        var problems = store.LoadEntriesWithIds().Where(x => x.Entry.Kind == EntryKind.Problem).ToList();
        var during = problems.Where(p => !IsStop(p.Entry.Category)).Select(p => p.Entry.TimeUtc).Distinct().ToList();
        var newWindows = new List<ImportedWindow>();
        var added = new List<ImportedSession>();
        var nameFills = new Dictionary<string, string>();
        var clock = Stopwatch.StartNew();

        List<FileInfo> files;
        try
        {
            // Listed by the logbook itself: no file name found inside the data is ever opened.
            files = new DirectoryInfo(ReadingsFolder.Sessions(Path.GetFullPath(folder)))
                .EnumerateFiles("*.jsonl", SearchOption.TopDirectoryOnly).Take(MaxFiles + 1).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { report.Problem = "The sessions folder couldn't be listed: " + Store.Shown(e.Message); return report; }
        if (files.Count > MaxFiles)
        {
            files.RemoveAt(MaxFiles);
            report.StoppedEarly = $"There are more than {MaxFiles:N0} files in the sessions folder; only the first {MaxFiles:N0} were looked at.";
        }

        foreach (var file in files.OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (clock.Elapsed > TimeLimit) { report.StoppedEarly = "Reading took too long and was stopped; the rest will be read next time."; break; }
            if ((file.Attributes & ReadingsFolder.NeverOpened) != 0) { report.SkipFile("a link, or kept in the cloud"); continue; }
            if (file.Length > MaxFileBytes) { report.SkipFile("larger than a session file can be"); continue; }

            try
            {
                // Read-only and fully shared: gamestats can go on writing, renaming or deleting its files.
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Asked of the open file, not taken from the folder's listing: while another program
                // holds a file open, the listing can show the time and size from when it was created.
                if (nowUtc - File.GetLastWriteTimeUtc(stream.SafeFileHandle) < Quiet) { report.SkipFile("written in the last two minutes, so perhaps still in use (it will be read next time)"); continue; }
                var header = SessionReader.ReadHeader(stream, nowUtc);
                if (header.Outcome != FileOutcome.Read) { report.SkipFile(Why(header.Outcome)); continue; }

                byStart.TryGetValue(header.StartUtc, out var known);
                if (known is not null)
                {
                    if (known.Bytes != stream.Length) { report.SkipFile("changed since it was imported (the first copy stands)"); continue; }
                    var wanted = problems.Where(p => Matches(p.Entry, known.StartUtc, known.EndUtc) && !have.Contains((known.Id, p.Id))).ToList();
                    var wantsName = importNames && known.Name is null && header.Name is not null;
                    Count(report, known.StartUtc);
                    report.Already++;
                    if (wanted.Count == 0 && !wantsName) continue;

                    // Something is still owed from this file. Read it again, and only trust it if it is the same file.
                    stream.Position = 0;
                    var again = SessionReader.Read(stream, during, nowUtc);
                    if (again.Outcome != FileOutcome.Read || again.Sha256 != known.Sha256)
                    {
                        report.Already--;
                        report.SkipFile("changed since it was imported (the first copy stands)");
                        continue;
                    }
                    if (wantsName)
                    {
                        nameFills[known.Id] = again.Name!;
                        report.NamesFilled++;
                    }
                    AddWindows(known.Id, again, wanted, have, newWindows, report);
                    continue;
                }

                stream.Position = 0;
                var read = SessionReader.Read(stream, during, nowUtc);
                if (read.Outcome != FileOutcome.Read) { report.SkipFile(Why(read.Outcome)); continue; }
                // Nothing has written to this file for a while, so a last line cut off before its end
                // will never be finished: the PC stopped while it was being written. That is the
                // session most worth having, so it is kept, without that line.
                if (!read.LastLineComplete) report.LinesSkipped[CutOff] = report.LinesSkipped.GetValueOrDefault(CutOff) + 1;
                foreach (var (why, count) in read.LineIssues) report.LinesSkipped[why] = report.LinesSkipped.GetValueOrDefault(why) + count;

                var session = new ImportedSession(ReadingsStore.SessionId(read.StartUtc), read.StartUtc, read.EndUtc, read.Seconds, read.Readings,
                    read.Average, read.Maximum, importNames ? read.Name : null, read.Sha256, read.Bytes, nowUtc);
                added.Add(session);
                byStart[session.StartUtc] = session;
                Count(report, session.StartUtc);
                report.Added++;
                AddWindows(session.Id, read, problems.Where(p => Matches(p.Entry, session.StartUtc, session.EndUtc)).ToList(), have, newWindows, report);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { report.SkipFile("couldn't be opened"); }
        }

        if (save && (added.Count > 0 || nameFills.Count > 0 || newWindows.Count > 0))
        {
            // Only now is the lock taken. Whatever the window did meanwhile (removed names, removed
            // everything, turned readings off) stands: this adds to what is there now.
            using var _ = store.Lock();
            var (keep, names) = recheck?.Invoke() ?? (true, importNames);
            if (!keep)
            {
                report.Stored = false;
                report.StoppedEarly = "Readings were turned off while this ran, so nothing was stored.";
                return report;
            }
            var current = readings.LoadSessions();
            var starts = current.Select(s => s.StartUtc).ToHashSet();
            var changed = false;
            foreach (var session in added)
            {
                if (!starts.Add(session.StartUtc)) continue;
                current.Add(names ? session : session with { Name = null });
                changed = true;
            }
            for (var i = 0; names && i < current.Count; i++)
            {
                if (current[i].Name is not null || !nameFills.TryGetValue(current[i].Id, out var name)) continue;
                current[i] = current[i] with { Name = name };
                changed = true;
            }
            if (changed) readings.SaveSessions(current);
            var ids = current.Select(s => s.Id).ToHashSet();
            var stored = readings.LoadWindows().Select(w => (w.SessionId, w.ProblemId)).ToHashSet();
            readings.AddWindows(newWindows.Where(w => ids.Contains(w.SessionId) && stored.Add((w.SessionId, w.ProblemId))).ToList());
        }
        return report;
    }

    const string CutOff = "the last line of a file, cut off before its end";

    static void AddWindows(string sessionId, SessionFile file, List<(string Id, Entry Entry)> wanted, HashSet<(string, string)> have,
        List<ImportedWindow> newWindows, ImportReport report)
    {
        foreach (var (id, problem) in wanted)
        {
            if (!have.Add((sessionId, id))) continue;
            // An empty window is stored too, so the file isn't read again for it every time.
            var window = IsStop(problem.Category) ? file.Tail : file.Before.GetValueOrDefault(problem.TimeUtc) ?? [];
            newWindows.Add(new ImportedWindow(sessionId, id, problem.TimeUtc, window));
            if (window.Count > 0) report.WindowsAdded++;
        }
    }

    static void Count(ImportReport report, DateTime startUtc)
    {
        if (report.FirstUtc is not { } first || startUtc < first) report.FirstUtc = startUtc;
        if (report.LastUtc is not { } last || startUtc > last) report.LastUtc = startUtc;
    }

    static string Why(FileOutcome outcome) => outcome switch
    {
        FileOutcome.NoVersion => "doesn't say which version of the format it is (written by a gamestats from before versions were recorded)",
        FileOutcome.UnknownVersion => "from a different version of gamestats than this logbook understands",
        FileOutcome.MostlyUnreadable => "more than half its lines couldn't be read",
        FileOutcome.TooFewReadings => "holds too few readings to be a session",
        _ => "not a gamestats session file",
    };
}
