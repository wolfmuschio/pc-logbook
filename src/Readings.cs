using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcLogbook;

// Reading another program's files: the session files that gamestats (a game performance monitor)
// writes. This is optional and off until the owner of the PC turns it on and confirms the folder.
//
// Everything in that folder is untrusted. It may be the wrong folder, a half-written file, or
// something made to cause trouble. So: read it as data, believe as little as possible, and never
// let it decide what the logbook opens, runs or writes. Nothing a file names is ever opened.

/// <summary>One second of readings, as recorded by gamestats. A missing reading is null.</summary>
sealed record Reading(DateTime TimeUtc, double?[] Values)
{
    public double? this[int field] => Values[field];
}

/// <summary>The readings a session file may hold: its short name there, what to call it, and what is believable.</summary>
sealed record ReadingField(string Key, string Label, string Unit, double Min, double Max)
{
    /// <summary>
    /// Generous ranges: wide enough for any real PC, narrow enough that nonsense is dropped.
    /// Loads may read a little over 100 on some counters.
    /// </summary>
    public static readonly ReadingField[] All =
    [
        new("gpu", "Graphics card load", "%", 0, 200),
        new("temp", "Graphics card temperature", "°C", -50, 150),
        new("pw", "Graphics card power", "W", 0, 2000),
        new("clk", "Graphics card clock", "MHz", 0, 20000),
        new("vram", "Graphics memory used", "MB", 0, 1024 * 1024),
        new("cpu", "Processor load", "%", 0, 200),
        new("ram", "System memory used", "MB", 0, 16 * 1024 * 1024),
        new("g3d", "The game's share of the graphics card", "%", 0, 200),
        new("fps", "Frame rate", "fps", 0, 10000),
    ];

    public static int Index(string key) => Array.FindIndex(All, f => f.Key == key);
}

/// <summary>Why a file in the folder was or wasn't taken as a session.</summary>
enum FileOutcome
{
    Read,
    NotASession,        // the first line isn't a gamestats session header
    NoVersion,          // a header that doesn't say which format version it is
    UnknownVersion,     // a version this logbook doesn't know
    MostlyUnreadable,   // more than half its lines failed
    TooFewReadings,
}

/// <summary>What reading one session file gave.</summary>
sealed class SessionFile
{
    public FileOutcome Outcome;
    public int Version;
    public DateTime StartUtc;
    /// <summary>The game's name, cleaned. Only kept by the caller if names are being imported.</summary>
    public string? Name;
    public DateTime EndUtc;
    public double Seconds;
    public int Readings;
    public double?[] Average = new double?[ReadingField.All.Length];
    public double?[] Maximum = new double?[ReadingField.All.Length];
    /// <summary>The last ten minutes of readings.</summary>
    public List<Reading> Tail = [];
    /// <summary>The ten minutes of readings before each asked-for moment that falls inside the session.</summary>
    public Dictionary<DateTime, List<Reading>> Before = [];
    /// <summary>False if the file ends in half a line: it was still being written, or the PC stopped while it was.</summary>
    public bool LastLineComplete = true;
    public string Sha256 = "";
    public long Bytes;
    /// <summary>Lines that were skipped, by reason.</summary>
    public Dictionary<string, int> LineIssues = [];
}

/// <summary>Reads one session file from a stream, by the rules above.</summary>
static class SessionReader
{
    public const int KnownVersion = 1;
    /// <summary>A reading or header line is a few hundred bytes. Longer lines are skipped unread.</summary>
    public const int MaxLineBytes = 4096;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    /// <summary>At one reading a second a window holds 600. More than this in one is not a real session.</summary>
    public const int MaxWindowReadings = 1200;
    /// <summary>Clocks get corrected by a few seconds; more than this backwards is out of order.</summary>
    static readonly TimeSpan Backwards = TimeSpan.FromSeconds(5);
    /// <summary>A gap longer than this between readings is time the PC slept or the monitor paused, not play.</summary>
    static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(5);
    static readonly DateTime EarliestTime = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly TimeSpan AheadOfNow = TimeSpan.FromMinutes(5);

    // Flat lines only. A line nested deeper than this fails as a whole.
    static readonly JsonDocumentOptions Json = new() { MaxDepth = 2 };

    // A time must say how far it is from UTC, so that it means one moment and no guess is needed.
    static readonly Regex TimeWithOffset = new(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?(Z|[+-]\d\d:\d\d)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a session. <paramref name="moments"/> are times (of problems) to keep the ten minutes
    /// before, where they fall inside the session.
    /// </summary>
    public static SessionFile Read(Stream stream, IReadOnlyCollection<DateTime> moments, DateTime nowUtc)
    {
        var file = new SessionFile();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var pending = new Queue<DateTime>(moments.Order());
        var recent = new Queue<Reading>();
        var sums = new double[ReadingField.All.Length];
        var counts = new int[ReadingField.All.Length];
        var first = true;
        int lines = 0, bad = 0;
        Reading? last = null;

        void Issue(string why) { bad++; file.LineIssues[why] = file.LineIssues.GetValueOrDefault(why) + 1; }

        foreach (var (text, complete) in Lines(stream, hash, n => file.Bytes += n))
        {
            if (!complete) { file.LastLineComplete = false; break; } // half a line: left for next time
            if (first)
            {
                first = false;
                file.Outcome = Header(text, nowUtc, file);
                if (file.Outcome != FileOutcome.Read) break;
                continue;
            }
            if (text is { Length: 0 }) continue;
            lines++;
            if (text is null) { Issue("longer than a reading can be"); continue; }

            var (reading, why, dropped) = Line(text, nowUtc);
            if (dropped > 0) file.LineIssues["a reading outside any believable range (dropped, the rest of its line kept)"] =
                file.LineIssues.GetValueOrDefault("a reading outside any believable range (dropped, the rest of its line kept)") + dropped;
            if (reading is null) { Issue(why!); continue; }
            if (reading.TimeUtc < (last?.TimeUtc ?? file.StartUtc) - Backwards) { Issue("a time earlier than the line before it"); continue; }

            // The ten minutes before each moment this reading has now passed.
            while (pending.Count > 0 && pending.Peek() < reading.TimeUtc)
            {
                var moment = pending.Dequeue();
                var before = recent.Where(r => r.TimeUtc >= moment - Window && r.TimeUtc <= moment).ToList();
                if (before.Count > 0) file.Before[moment] = before;
            }

            if (last is not null)
            {
                var gap = reading.TimeUtc - last.TimeUtc;
                file.Seconds += Math.Clamp(gap.TotalSeconds, 0, LongestGap.TotalSeconds);
            }
            for (var i = 0; i < sums.Length; i++)
            {
                if (reading[i] is not { } v) continue;
                sums[i] += v; counts[i]++;
                if (file.Maximum[i] is not { } max || v > max) file.Maximum[i] = v;
            }
            recent.Enqueue(reading);
            while (recent.Count > MaxWindowReadings || recent.Peek().TimeUtc < reading.TimeUtc - Window) recent.Dequeue();
            last = reading;
            file.Readings++;
        }
        // Whatever is left of the file still counts towards its size and its fingerprint.
        file.Sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

        if (first) file.Outcome = FileOutcome.NotASession; // empty, or only half a first line
        if (file.Outcome != FileOutcome.Read) return file;
        if (bad * 2 > lines) { file.Outcome = FileOutcome.MostlyUnreadable; return file; }
        if (last is null || file.Readings < 2) { file.Outcome = FileOutcome.TooFewReadings; return file; }

        // A moment just after the last reading (a driver reset as the game closed) still gets its window.
        while (pending.Count > 0 && pending.Peek() <= last.TimeUtc + TimeSpan.FromSeconds(60))
        {
            var moment = pending.Dequeue();
            var before = recent.Where(r => r.TimeUtc >= moment - Window && r.TimeUtc <= moment).ToList();
            if (before.Count > 0) file.Before[moment] = before;
        }

        file.EndUtc = last.TimeUtc;
        file.Tail = recent.Where(r => r.TimeUtc >= last.TimeUtc - Window).ToList();
        for (var i = 0; i < sums.Length; i++)
            if (counts[i] > 0) file.Average[i] = Math.Round(sums[i] / counts[i], 1);
        return file;
    }

    /// <summary>The first line only: enough to tell which session a file is without reading it all.</summary>
    public static SessionFile ReadHeader(Stream stream, DateTime nowUtc)
    {
        var file = new SessionFile { Outcome = FileOutcome.NotASession };
        foreach (var (text, complete) in Lines(stream, null, _ => { }))
        {
            if (complete) file.Outcome = Header(text, nowUtc, file);
            break;
        }
        return file;
    }

    static FileOutcome Header(string? text, DateTime nowUtc, SessionFile file)
    {
        if (text is null) return FileOutcome.NotASession;
        try
        {
            using var doc = JsonDocument.Parse(text, Json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return FileOutcome.NotASession;
            if (!Fields(doc.RootElement, out var fields)) return FileOutcome.NotASession;
            if (!fields.TryGetValue("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "start")
                return FileOutcome.NotASession;
            if (!fields.TryGetValue("start", out var start) || start.ValueKind != JsonValueKind.String || Time(start.GetString(), nowUtc) is not { } startUtc)
                return FileOutcome.NotASession;
            // No version is refused like an unknown one: there is one strict path and no lenient one.
            if (!fields.TryGetValue("version", out var version)) return FileOutcome.NoVersion;
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != KnownVersion)
                return FileOutcome.UnknownVersion;

            file.Version = number;
            file.StartUtc = startUtc;
            file.Name = fields.TryGetValue("name", out var name) && name.ValueKind == JsonValueKind.String ? CleanName(name.GetString()) : null;
            return FileOutcome.Read;
        }
        catch (JsonException) { return FileOutcome.NotASession; }
    }

    /// <summary>One line of readings, or why it was skipped, and how many of its readings were dropped as unbelievable.</summary>
    static (Reading? Reading, string? Why, int Dropped) Line(string text, DateTime nowUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, Json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, "not a line of readings", 0);
            if (!Fields(doc.RootElement, out var fields)) return (null, "the same reading given twice", 0);
            if (!fields.TryGetValue("t", out var t) || t.ValueKind != JsonValueKind.String) return (null, "no time", 0);
            if (!TimeWithOffset.IsMatch(t.GetString() ?? "")) return (null, "a time that doesn't say how far it is from UTC", 0);
            if (Time(t.GetString(), nowUtc) is not { } timeUtc) return (null, "a time in the future or the distant past", 0);

            var values = new double?[ReadingField.All.Length];
            var dropped = 0;
            for (var i = 0; i < values.Length; i++)
            {
                var field = ReadingField.All[i];
                if (!fields.TryGetValue(field.Key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
                if (value.ValueKind != JsonValueKind.Number) return (null, "a reading that isn't a number", 0);
                // A number too large for a double reads as infinity; treat it like any other nonsense.
                if (!value.TryGetDouble(out var number) || !double.IsFinite(number) || number < field.Min || number > field.Max) { dropped++; continue; }
                values[i] = number;
            }
            return (new Reading(timeUtc, values), null, dropped);
        }
        catch (JsonException) { return (null, "not readable as a line of readings", 0); }
    }

    /// <summary>A line's fields by name. False if a name is given twice: such a line can't be trusted to mean one thing.</summary>
    static bool Fields(JsonElement line, out Dictionary<string, JsonElement> fields)
    {
        fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in line.EnumerateObject())
            if (!fields.TryAdd(property.Name, property.Value)) return false;
        return true;
    }

    /// <summary>A time with its offset, as UTC, if it is a moment a session could have been recorded at.</summary>
    static DateTime? Time(string? text, DateTime nowUtc)
    {
        if (text is null || !TimeWithOffset.IsMatch(text)) return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return null;
        var utc = time.UtcDateTime;
        return utc < EarliestTime || utc > nowUtc + AheadOfNow ? null : utc;
    }

    /// <summary>
    /// A game's name made safe to show: one line, nothing invisible, not long. Control characters
    /// and the marks that change text direction or hide text are removed.
    /// </summary>
    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var hidden = category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned || rune.Value == 0xFFFD;
            if (hidden || Rune.IsWhiteSpace(rune))
            {
                if (clean.Length > 0 && clean[^1] != ' ') clean.Append(' ');
            }
            else clean.Append(rune.ToString());
            if (clean.Length >= MaxNameLength) break;
        }
        var result = clean.ToString().Trim();
        if (result.Length > MaxNameLength) result = result[..MaxNameLength].TrimEnd();
        // Cutting may have split a character made of two halves.
        if (result.Length > 0 && char.IsHighSurrogate(result[^1])) result = result[..^1];
        return result.Length == 0 ? null : result;
    }

    public const int MaxNameLength = 80;

    /// <summary>
    /// The stream's lines, read with a fixed-size buffer. A line longer than
    /// <see cref="MaxLineBytes"/> comes back as null without ever being held in memory. The last
    /// item is marked incomplete if the stream ends without a line end.
    /// </summary>
    static IEnumerable<(string? Text, bool Complete)> Lines(Stream stream, IncrementalHash? hash, Action<int> read)
    {
        var buffer = new byte[16 * 1024];
        var line = new byte[MaxLineBytes];
        int length = 0;
        bool tooLong = false, any = false;
        // Invalid bytes become the replacement character, which then fails as JSON or is cleaned from a name.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

        string? Take()
        {
            var end = length > 0 && line[length - 1] == (byte)'\r' ? length - 1 : length;
            var start = end >= 3 && line[0] == 0xEF && line[1] == 0xBB && line[2] == 0xBF ? 3 : 0; // a byte order mark
            var text = tooLong ? null : utf8.GetString(line, start, end - start);
            length = 0; tooLong = false; any = false;
            return text;
        }

        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash?.AppendData(buffer, 0, count);
            read(count);
            for (var i = 0; i < count; i++)
            {
                var b = buffer[i];
                if (b == (byte)'\n') { yield return (Take(), true); continue; }
                any = true;
                if (length < line.Length) line[length++] = b; else tooLong = true;
            }
        }
        if (any) yield return (Take(), false);
    }
}

/// <summary>Whether a folder may be read at all. Checked every time, not only when it is chosen.</summary>
static class ReadingsFolder
{
    /// <summary>How the check asks Windows about a path, so the self-test can stand in for it.</summary>
    public sealed record Probe(Func<string, DriveType?> DriveTypeOf, Func<string, FileAttributes?> AttributesOf)
    {
        public static readonly Probe Windows = new(
            root => { try { return new DriveInfo(root).DriveType; } catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; } },
            path => { try { return File.GetAttributes(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; } });
    }

    static readonly Regex DrivePath = new(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant);

    /// <summary>Files that live in the cloud and would be fetched on opening, or that are links.</summary>
    public const FileAttributes NeverOpened = FileAttributes.ReparsePoint | FileAttributes.Offline
        | (FileAttributes)0x00040000   // recall on open
        | (FileAttributes)0x00400000;  // recall on data access

    /// <summary>The sessions folder inside a data folder.</summary>
    public static string Sessions(string folder) => Path.Combine(folder, "sessions");

    /// <summary>Null if the folder may be read; otherwise why not, in words for the user.</summary>
    public static string? Problem(string? folder, Probe probe)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "No folder has been chosen.";
        if (folder.Length > 240) return "The folder's path is too long.";
        // A network path, a device path, or anything that isn't a plain path on a lettered drive.
        // Even listing a network folder contacts another computer, and this app uses no network.
        if (!DrivePath.IsMatch(folder) || folder.IndexOf(':', 2) >= 0 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "Only a folder on one of this PC's own disks can be read (a path like D:\\Games\\gamestats\\data). Network and device paths are refused.";
        string full;
        try { full = Path.GetFullPath(folder); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return "That isn't a usable folder path."; }
        if (!string.Equals(full.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "The folder's path must be written in full, without \"..\" or other shortcuts.";

        var root = full[..3];
        if (probe.DriveTypeOf(root) != DriveType.Fixed)
            return $"Drive {root[..2]} isn't a local disk. Network drives, memory sticks and disc drives are refused.";

        // The folder, every folder above it, and its sessions folder: none may be a link, because a
        // link can lead anywhere, including to another computer.
        var parts = full.TrimEnd('\\').Split('\\');
        var path = parts[0] + "\\";
        for (var i = 1; i < parts.Length; i++) // the root itself is covered by its drive type
        {
            path = Path.Combine(path, parts[i]);
            var attributes = probe.AttributesOf(path);
            if (attributes is null || (attributes & FileAttributes.Directory) == 0) return "That folder doesn't exist, or can't be looked at.";
            if ((attributes & NeverOpened) != 0)
                return "That folder, or one above it, is a link or is kept in the cloud. Only an ordinary folder on this PC can be read.";
        }

        var sessions = probe.AttributesOf(Sessions(full));
        if (sessions is null || (sessions & FileAttributes.Directory) == 0)
        {
            var hint = parts[^1].Equals("sessions", StringComparison.OrdinalIgnoreCase)
                ? " You chose the sessions folder itself; choose the folder that holds it."
                : " gamestats keeps it in the \"data\" folder beside its exe.";
            return "This doesn't look like a gamestats data folder: it has no \"sessions\" folder inside." + hint;
        }
        if ((sessions & NeverOpened) != 0) return "The sessions folder is a link or is kept in the cloud. Only an ordinary folder on this PC can be read.";
        return null;
    }
}
