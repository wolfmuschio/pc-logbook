using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcLogbook;

// Starts, shutdowns and restarts. When the PC is switched on and off says something about when
// it is used, so none of this is read until the owner turns it on, and it goes into an export
// only if they tick it there.

/// <summary>The owner's choice about starts and shutdowns. Off until they turn it on.</summary>
sealed class PowerSettings
{
    /// <summary>Read starts, shutdowns and restarts from Windows' log at each snapshot.</summary>
    [JsonPropertyName("on")] public bool On { get; set; }
}

/// <summary>settings.json: every optional thing the owner has chosen. Unreadable means everything is off.</summary>
sealed class SettingsFile
{
    [JsonPropertyName("readings")] public ReadingsSettings? Readings { get; set; }
    [JsonPropertyName("power")] public PowerSettings? Power { get; set; }

    static readonly JsonSerializerOptions Format = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    static string PathIn(Store store) => Path.Combine(store.Folder, "settings.json");

    public static SettingsFile Load(Store store)
    {
        var path = PathIn(store);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length < 64 * 1024)
                return JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(path, Encoding.UTF8), Format) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new(); // unreadable settings mean "off", never "on"
    }

    public void Save(Store store) => store.WriteSafely(PathIn(store), JsonSerializer.Serialize(this, Format) + "\n");
}

/// <summary>One start, shutdown or restart, as the logbook keeps it: a time and a few words. No user, no PC name.</summary>
sealed record PowerEvent(DateTime TimeUtc, string Category, string Title, string? Detail);

/// <summary>Turns Windows' own records into <see cref="PowerEvent"/>s. Pure, so the self-test can run it on made-up events.</summary>
static class PowerParser
{
    public const string Start = "Start";
    public const string Shutdown = "Shutdown";
    public const string Restart = "Restart";

    const string KernelBoot = "Microsoft-Windows-Kernel-Boot";
    const string KernelGeneral = "Microsoft-Windows-Kernel-General";
    const string User32 = "User32";

    /// <summary>
    /// The three records this needs from the System log, and nothing else: Windows started
    /// (Kernel-Boot 27), Windows stopped in an orderly way (Kernel-General 13), and a shutdown or
    /// restart was asked for (User32 1074). Sleep and waking are left alone.
    /// </summary>
    public const string Query =
        "*[System[" +
        $"(Provider[@Name='{KernelBoot}'] and EventID=27) or " +
        $"(Provider[@Name='{KernelGeneral}'] and EventID=13) or " +
        $"(Provider[@Name='{User32}'] and EventID=1074)" +
        "]]";

    /// <summary>How long after being asked Windows may take to stop and still be the same shutdown. Updates can take a while.</summary>
    static readonly TimeSpan AskedBefore = TimeSpan.FromMinutes(10);

    sealed record Request(DateTime TimeUtc, bool? IsRestart, string? Who, string? Reason);

    public static List<PowerEvent> Parse(IEnumerable<RawEvent> events)
    {
        var all = events.OrderBy(e => e.TimeUtc).ToList();
        var starts = all.Where(e => e.Provider == KernelBoot && e.Id == 27).ToList();
        var stops = all.Where(e => e.Provider == KernelGeneral && e.Id == 13).ToList();
        var requests = all.Where(e => e.Provider == User32 && e.Id == 1074).Select(ReadRequest).ToList();
        var found = new List<PowerEvent>();

        foreach (var start in starts)
            found.Add(new PowerEvent(start.TimeUtc, Start, "Windows started", BootType(start.Get("BootType")) switch
            {
                0 => "A full start.",
                1 => "After a shutdown with fast start-up: Windows was loaded back from disk, not started afresh.",
                2 => "Woke from hibernation.",
                _ => null,
            }));

        // An orderly stop, with the request that led to it if Windows recorded one. Several
        // requests can come before one stop (an update asks, then asks again); the last one counts.
        var used = new HashSet<Request>();
        foreach (var stop in stops)
        {
            var asked = requests.Where(r => r.TimeUtc <= stop.TimeUtc && stop.TimeUtc - r.TimeUtc <= AskedBefore && !used.Contains(r)).ToList();
            foreach (var r in asked) used.Add(r);
            var last = asked.LastOrDefault();
            found.Add(last switch
            {
                { IsRestart: true } => new PowerEvent(stop.TimeUtc, Restart, "Windows shut down to restart", Words(last, null)),
                { IsRestart: false } => new PowerEvent(stop.TimeUtc, Shutdown, "Windows shut down", Words(last, null)),
                not null => new PowerEvent(stop.TimeUtc, Shutdown, "Windows shut down or restarted", Words(last, null)),
                null => new PowerEvent(stop.TimeUtc, Shutdown, "Windows shut down or restarted", "Windows didn't record who asked, or which of the two it was."),
            });
        }

        // A request with no orderly stop after it. With fast start-up that is the usual shutdown:
        // Windows saves itself to disk instead of stopping, and the next start says so.
        foreach (var request in requests.Where(r => !used.Contains(r)))
        {
            var next = all.FirstOrDefault(e => e.TimeUtc > request.TimeUtc && (starts.Contains(e) || stops.Contains(e)));
            var fast = next is not null && starts.Contains(next) && BootType(next.Get("BootType")) == 1;
            found.Add(fast
                ? new PowerEvent(request.TimeUtc, Shutdown, "Windows shut down", Words(request, "Fast start-up: Windows was saved to disk, not fully stopped."))
                : new PowerEvent(request.TimeUtc, request.IsRestart == true ? Restart : Shutdown,
                    request.IsRestart switch { true => "Restart asked for", false => "Shutdown asked for", null => "Shutdown or restart asked for" },
                    Words(request, "Windows recorded no orderly shutdown after it.")));
        }

        return found.OrderByDescending(e => e.TimeUtc).ToList();
    }

    static int? BootType(string text)
    {
        text = text.Trim();
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var type) ? type : null;
    }

    /// <summary>
    /// The record of a request also names the signed-in user and the PC. Neither is taken: only
    /// the program's file name, which of the two was asked for, and Windows' own reason.
    /// </summary>
    static Request ReadRequest(RawEvent e)
    {
        bool? restart = e.Get("param5").Trim().ToLowerInvariant() switch
        {
            "restart" => true,
            "power off" or "shutdown" or "shut down" => false,
            _ => null, // Windows in another language; the row then says "shut down or restarted"
        };
        return new Request(e.TimeUtc, restart, ProgramName(e.Get("param1")), Reason(e.Get("param3")));
    }

    /// <summary>"C:\Windows\System32\example.exe (PC-NAME)" gives "example.exe". Anything that isn't plainly a file name gives nothing.</summary>
    public static string? ProgramName(string text)
    {
        var end = text.LastIndexOf(" (", StringComparison.Ordinal);
        if (end > 0) text = text[..end];
        var name = text[(text.LastIndexOfAny(['\\', '/']) + 1)..].Trim();
        return name.Length is > 0 and <= 64 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? name : null;
    }

    /// <summary>Windows' reason, on one line and not too long. "Other" says nothing, so it is dropped.</summary>
    static string? Reason(string text)
    {
        text = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length > 80) text = text[..80].TrimEnd() + "…";
        // "No title for this reason could be found" is what Windows writes when it has no reason.
        return text.Length == 0 || text.StartsWith("Other (", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("No title for this reason", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    static string? Words(Request request, string? more)
    {
        var parts = new List<string>();
        if (request.Who is { } who)
            parts.Add("Asked for " + who.ToLowerInvariant() switch
            {
                "startmenuexperiencehost.exe" => "from the Start menu",
                "mousocoreworker.exe" or "monotificationux.exe" or "musnotificationux.exe" or "usoclient.exe" => $"by Windows Update ({who})",
                "trustedinstaller.exe" => $"by Windows' installer for updates ({who})",
                "shutdown.exe" => $"with the shutdown command ({who})",
                "systemsettings.exe" => $"from Settings ({who})",
                _ => $"by {who}",
            } + ".");
        if (request.Reason is { } reason) parts.Add($"Windows' reason: {reason}.");
        if (more is not null) parts.Add(more);
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }
}

/// <summary>
/// The logbook's own copy, in its data folder: power.jsonl, one start, shutdown or restart per
/// line. Lines are only added, until the owner asks for all of them to be removed.
/// </summary>
sealed class PowerStore(Store store)
{
    string FilePath => Path.Combine(store.Folder, "power.jsonl");

    static readonly JsonSerializerOptions LineFormat = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    sealed class Stored
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("time")] public string? Time { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("detail")] public string? Detail { get; set; }
    }

    public PowerSettings LoadSettings() => SettingsFile.Load(store).Power ?? new();

    public void SaveSettings(PowerSettings settings)
    {
        var file = SettingsFile.Load(store);
        file.Power = settings;
        file.Save(store);
    }

    /// <summary>What makes two the same: the moment and the kind. The wording isn't part of it, so rewording never doubles a row.</summary>
    public static string Id(PowerEvent e) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"power|{e.TimeUtc.Ticks}|{e.Category}")), 0, 8).ToLowerInvariant();

    public List<PowerEvent> Load()
    {
        var all = new Dictionary<string, PowerEvent>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(FilePath)) return [];
        foreach (var line in File.ReadLines(FilePath, Encoding.UTF8))
        {
            if (line.Length == 0) continue;
            try
            {
                var s = JsonSerializer.Deserialize<Stored>(line, LineFormat);
                if (s?.Time is null || s.Category is null || s.Title is null) continue;
                if (!DateTime.TryParse(s.Time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)) continue;
                var e = new PowerEvent(time, s.Category, s.Title, s.Detail);
                all.TryAdd(Id(e), e); // the first copy stands
            }
            catch (JsonException) { }
        }
        return all.Values.OrderByDescending(e => e.TimeUtc).ToList();
    }

    /// <summary>Adds the ones that aren't stored yet. Returns how many were added.</summary>
    public int Add(IEnumerable<PowerEvent> events)
    {
        var known = Load().Select(Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = new StringBuilder();
        var added = 0;
        foreach (var e in events.OrderBy(e => e.TimeUtc))
        {
            if (!known.Add(Id(e))) continue;
            lines.Append(JsonSerializer.Serialize(new Stored
            {
                Id = Id(e), Category = e.Category, Title = e.Title, Detail = e.Detail,
                Time = e.TimeUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            }, LineFormat)).Append('\n');
            added++;
        }
        if (added == 0) return 0;
        var existing = File.Exists(FilePath) ? File.ReadAllText(FilePath, Encoding.UTF8) : "";
        if (existing.Length > 0 && !existing.EndsWith('\n')) existing += "\n";
        store.WriteSafely(FilePath, existing + lines);
        return added;
    }

    /// <summary>Removes every stored start, shutdown and restart. The owner's choice in settings stays.</summary>
    public void RemoveAll()
    {
        // A save that was cut short leaves a ".tmp" copy beside the file; that goes too.
        foreach (var file in new[] { FilePath, FilePath + ".tmp" })
            if (File.Exists(file)) File.Delete(file);
    }
}

/// <summary>Reading Windows' log for starts and shutdowns, and only when the owner has turned that on.</summary>
static class PowerLog
{
    /// <summary>Reads the log. Saves nothing.</summary>
    public static List<PowerEvent> ReadPc(out string? problem) =>
        PowerParser.Parse(EventLogSource.Read(EventLogSource.SystemLog, PowerParser.Query, out problem));

    /// <summary>
    /// Reads and stores what is new, if it is turned on. The caller must not hold the store's
    /// lock: this takes it only to store, and looks at the setting again once it has it, so that
    /// turning it off in another copy of the app while the log was being read is respected.
    /// Returns how many were added, or null if it is off.
    /// </summary>
    public static int? Run(Store store, List<string>? notes = null)
    {
        var power = new PowerStore(store);
        if (!power.LoadSettings().On) return null;
        var found = ReadPc(out var problem);
        if (problem is not null) notes?.Add("System log, starts and shutdowns: " + problem);
        using (store.Lock())
            return power.LoadSettings().On ? power.Add(found) : null;
    }
}

/// <summary>Starts and shutdowns as the window and exports show them.</summary>
static class PowerView
{
    public const string KindWord = "On/off";

    /// <summary>
    /// The stored starts and shutdowns as rows for the timeline. Like game sessions they are for
    /// showing only: added beside the logbook's own rows, never into them, so nothing that counts
    /// or compares changes and problems sees them.
    /// </summary>
    public static List<Row> Rows(IEnumerable<PowerEvent> events) => events
        .OrderByDescending(e => e.TimeUtc)
        .Select(e => new Row(["power:" + PowerStore.Id(e)], e.TimeUtc, EntryKind.Change, e.Category, e.Title, e.Detail,
            null, false, null, 1, false, null, 1) { IsPower = true })
        .ToList();

    /// <summary>"212 starts, shutdowns and restarts are stored, the earliest from 11 May 2026."</summary>
    public static string Stored(IReadOnlyCollection<PowerEvent> events, TimeZoneInfo zone)
    {
        if (events.Count == 0) return "None are stored.";
        var earliest = Timeline.Local(events.Min(e => e.TimeUtc), zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        return events.Count == 1
            ? $"1 start, shutdown or restart is stored, from {earliest}."
            : $"{events.Count} starts, shutdowns and restarts are stored, the earliest from {earliest}.";
    }
}
