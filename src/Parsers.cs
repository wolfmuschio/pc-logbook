using System.Globalization;
using System.Text.RegularExpressions;

namespace PcLogbook;

/// <summary>
/// Turns raw events into timeline entries. Everything here is pure (no reading from the PC), so
/// the self-test can run it on saved samples.
/// </summary>
static partial class Parsers
{
    public const string UnexpectedShutdown = "Unexpected shutdown";
    public const string BlueScreen = "Blue screen";
    public const string HardwareError = "Hardware error";
    public const string HardwareErrorCorrected = "Hardware error (corrected)";
    public const string GraphicsReset = "Graphics driver reset";
    public const string WindowsUpdate = "Windows update";
    public const string Driver = "Driver";

    const string KernelPower = "Microsoft-Windows-Kernel-Power";
    const string BugCheckProvider = "Microsoft-Windows-WER-SystemErrorReporting";
    const string Whea = "Microsoft-Windows-WHEA-Logger";
    const string UpdateClient = "Microsoft-Windows-WindowsUpdateClient";
    const string KernelPnp = "Microsoft-Windows-Kernel-PnP";

    public static List<Entry> All(IReadOnlyCollection<RawEvent> systemEvents, IReadOnlyCollection<RawEvent> deviceConfigEvents)
    {
        var entries = new List<Entry>();
        entries.AddRange(ShutdownsAndBlueScreens(systemEvents));
        entries.AddRange(HardwareErrors(systemEvents));
        entries.AddRange(GraphicsResets(systemEvents));
        entries.AddRange(Updates(systemEvents));
        entries.AddRange(DriverChanges(deviceConfigEvents));
        entries.AddRange(DriverInstalls(systemEvents, deviceConfigEvents));
        return entries.OrderByDescending(e => e.TimeUtc).ToList();
    }

    // ---- Unexpected shutdowns and blue screens ------------------------------------------------

    sealed class Stop
    {
        public bool HasReport;           // a bug check report has been matched to it
        public DateTime? StoppedUtc;     // when the PC stopped, from the EventLog 6008 entry
        public DateTime RestartUtc;      // when Windows started again and wrote the entries
        public int StopCode;             // non-zero if Windows recorded a bug check
        public string? StopParameters;
        public bool PowerButton;
        public bool DuringSleep;
    }

    /// <summary>
    /// After a PC stops without shutting down, Windows writes two entries at the next start:
    /// Kernel-Power 41 ("restarted without shutting down cleanly") and EventLog 6008 ("the
    /// previous shutdown was unexpected", which holds the time the PC actually stopped). They
    /// describe one stop, so they become one entry, dated when the PC stopped. If a stop code was
    /// recorded, the stop is a blue screen, not an unexplained shutdown.
    /// </summary>
    public static List<Entry> ShutdownsAndBlueScreens(IEnumerable<RawEvent> events)
    {
        var all = events.ToList();
        var restarts = all.Where(e => e.Provider == KernelPower && e.Id == 41).OrderBy(e => e.TimeUtc).ToList();
        var unexpected = all.Where(e => e.Provider == "EventLog" && e.Id == 6008).OrderBy(e => e.TimeUtc).ToList();
        var bugChecks = all.Where(e => e.Provider == BugCheckProvider && e.Id == 1001).OrderBy(e => e.TimeUtc).ToList();

        var stops = new List<Stop>();
        foreach (var r in restarts)
        {
            stops.Add(new Stop
            {
                RestartUtc = r.TimeUtc,
                StopCode = ParseInt(r.Get("BugcheckCode")),
                PowerButton = ParseInt(r.Get("PowerButtonTimestamp")) != 0
                              || r.Get("LongPowerButtonPressDetected").Equals("true", StringComparison.OrdinalIgnoreCase),
                DuringSleep = ParseInt(r.Get("SleepInProgress")) != 0,
            });
        }

        // Pair each 6008 with the nearest restart written within five minutes of it.
        foreach (var u in unexpected)
        {
            var stop = Nearest(stops.Where(s => s.StoppedUtc is null), u.TimeUtc, TimeSpan.FromMinutes(5));
            if (stop is null)
            {
                stop = new Stop { RestartUtc = u.TimeUtc };
                stops.Add(stop);
            }
            stop.StoppedUtc = StoppedTime(u);
        }

        // A bug check report is written after the restart it belongs to: usually within a minute,
        // but it can be much later, once Windows has finished with the memory dump. So it goes
        // with the latest restart before it that has no report yet, up to six hours back (and a
        // few minutes forward, as the two entries can be written in either order).
        foreach (var b in bugChecks)
        {
            var text = b.Get("param1") is { Length: > 0 } p ? p : b.Data.FirstOrDefault() ?? "";
            var match = StopCodePattern().Match(text);
            var code = match.Success ? int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
            var stop = stops.Where(s => !s.HasReport
                                        && s.RestartUtc <= b.TimeUtc + TimeSpan.FromMinutes(10)
                                        && b.TimeUtc - s.RestartUtc <= TimeSpan.FromHours(6))
                            .OrderByDescending(s => s.RestartUtc).FirstOrDefault();
            if (stop is null)
            {
                stop = new Stop { RestartUtc = b.TimeUtc };
                stops.Add(stop);
            }
            stop.HasReport = true;
            if (code != 0) stop.StopCode = code;
            var parameters = text.IndexOf('(') is >= 0 and var i ? text[i..].Trim() : null;
            stop.StopParameters = parameters;
        }

        var entries = new List<Entry>();
        foreach (var s in stops)
        {
            var detail = new List<string>();
            if (s.StoppedUtc is { } stopped && s.RestartUtc > stopped)
                detail.Add($"Windows started again {Describe(s.RestartUtc - stopped)} later");
            else if (s.StoppedUtc is null)
                detail.Add("the time it stopped wasn't recorded; this is when Windows started again");
            if (s.PowerButton) detail.Add("the power button was held down");
            if (s.DuringSleep) detail.Add("it was going to sleep or waking");

            var time = s.StoppedUtc ?? s.RestartUtc;
            if (s.StopCode != 0)
            {
                var name = StopCodeNames.TryGetValue(s.StopCode, out var n) ? $" ({n})" : "";
                if (s.StopParameters is not null) detail.Insert(0, "parameters " + s.StopParameters);
                entries.Add(new Entry(time, EntryKind.Problem, BlueScreen,
                    $"Stop code 0x{s.StopCode:X8}{name}", Join(detail)));
            }
            else
            {
                entries.Add(new Entry(time, EntryKind.Problem, UnexpectedShutdown,
                    "The PC stopped without shutting down", Join(detail)));
            }
        }
        return entries;
    }

    static Stop? Nearest(IEnumerable<Stop> stops, DateTime timeUtc, TimeSpan within) =>
        stops.Select(s => (Stop: s, Gap: (s.RestartUtc - timeUtc).Duration()))
             .Where(x => x.Gap <= within)
             .OrderBy(x => x.Gap)
             .Select(x => x.Stop)
             .FirstOrDefault();

    /// <summary>
    /// The 6008 entry's binary data starts with two SYSTEMTIME blocks holding the last moment
    /// the PC was known to be running: local time first, then UTC. (Confirmed on a real PC in
    /// summer time, where the two differ by an hour.) The entry's text holds the same moment,
    /// but in the PC's own date format, so the binary is the dependable one.
    /// </summary>
    static DateTime? StoppedTime(RawEvent e)
    {
        if (e.Binary.Length < 32) return null;
        ushort At(int i) => BitConverter.ToUInt16(e.Binary, 16 + i * 2);
        try
        {
            // year, month, day of week, day, hour, minute, second, millisecond
            return new DateTime(At(0), At(1), At(3), At(4), At(5), At(6), At(7), DateTimeKind.Utc);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    static string Describe(TimeSpan gap) =>
        gap.TotalMinutes < 1 ? "less than a minute"
        : gap.TotalMinutes < 90 ? $"{Math.Round(gap.TotalMinutes):0} min"
        : gap.TotalHours < 48 ? $"{Math.Round(gap.TotalHours):0} hours"
        : $"{Math.Round(gap.TotalDays):0} days";

    [GeneratedRegex(@"0x([0-9a-fA-F]{1,8})")]
    private static partial Regex StopCodePattern();

    /// <summary>The stop codes that most often point at hardware or drivers. Others show as a number.</summary>
    static readonly Dictionary<int, string> StopCodeNames = new()
    {
        [0x0A] = "IRQL_NOT_LESS_OR_EQUAL",
        [0x1A] = "MEMORY_MANAGEMENT",
        [0x1E] = "KMODE_EXCEPTION_NOT_HANDLED",
        [0x3B] = "SYSTEM_SERVICE_EXCEPTION",
        [0x50] = "PAGE_FAULT_IN_NONPAGED_AREA",
        [0x7E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
        [0x9F] = "DRIVER_POWER_STATE_FAILURE",
        [0xD1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        [0xEF] = "CRITICAL_PROCESS_DIED",
        [0x101] = "CLOCK_WATCHDOG_TIMEOUT",
        [0x116] = "VIDEO_TDR_FAILURE",
        [0x119] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        [0x124] = "WHEA_UNCORRECTABLE_ERROR",
        [0x133] = "DPC_WATCHDOG_VIOLATION",
        [0x141] = "VIDEO_ENGINE_TIMEOUT_DETECTED",
    };

    // ---- Hardware error reports (WHEA) --------------------------------------------------------

    /// <summary>
    /// A failing part can report errors several times a second for days. Each report as its own
    /// entry would bury everything else and grow the logbook without limit, so identical reports
    /// within one clock hour (UTC) become one entry with a count, dated at the first of them.
    /// The entry is known by its hour (see <see cref="Store.Key"/>), so when more reports arrive
    /// in the same hour the stored entry's count goes up; it isn't stored twice.
    /// </summary>
    public static List<Entry> HardwareErrors(IEnumerable<RawEvent> events) =>
        EachHardwareError(events)
            .GroupBy(e => (Hour: Hour(e.TimeUtc), e.Category, e.Title, e.Detail))
            .Select(g => g.MinBy(e => e.TimeUtc)! with { Count = g.Count() })
            .ToList();

    public static DateTime Hour(DateTime utc) => new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);

    public static bool IsHardwareError(string category) => category is HardwareError or HardwareErrorCorrected;

    static List<Entry> EachHardwareError(IEnumerable<RawEvent> events)
    {
        var entries = new List<Entry>();
        foreach (var e in events.Where(e => e.Provider == Whea))
        {
            // Windows logs corrected errors as warnings and uncorrected ones as errors.
            var corrected = e.Level >= 3;
            var what = e.Id switch
            {
                17 => "PCIe error",
                18 or 19 => "Processor error (machine check)",
                47 => "Memory error",
                _ => $"Hardware error report (event {e.Id})",
            };
            var detail = new List<string>();
            if (e.Get("PrimaryDeviceName") is { Length: > 0 } device) detail.Add("device " + device);
            if (e.Get("PrimaryBusNumber") is { Length: > 0 } bus)
                detail.Add($"bus {bus}, device {e.Get("PrimaryDeviceNumber")}, function {e.Get("PrimaryFunctionNumber")}");
            if (e.Get("ErrorType") is { Length: > 0 } type) detail.Add("error type " + type);
            entries.Add(new Entry(e.TimeUtc, EntryKind.Problem,
                corrected ? HardwareErrorCorrected : HardwareError, what, Join(detail)));
        }
        return entries;
    }

    // ---- Graphics driver resets ---------------------------------------------------------------

    public static List<Entry> GraphicsResets(IEnumerable<RawEvent> events) =>
        events.Where(e => e.Provider == "Display" && e.Id == 4101)
              .Select(e => new Entry(e.TimeUtc, EntryKind.Problem, GraphicsReset,
                  "The graphics driver stopped responding and was restarted",
                  e.Data.FirstOrDefault() is { Length: > 0 } driver ? "driver " + driver : null))
              .ToList();

    // ---- Windows updates ----------------------------------------------------------------------

    /// <summary>
    /// Keeps the installs that change Windows or a driver. Left out, because they're routine and
    /// would bury the rest: Store app updates (their titles start with a 12-character Store ID),
    /// antivirus definition updates, and the monthly malware scan tool.
    /// </summary>
    public static bool IsRoutineUpdate(string title) =>
        StoreAppPattern().IsMatch(title)
        || title.StartsWith("Security Intelligence Update", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("Windows Malicious Software Removal Tool", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^9[A-Z0-9]{11}-")]
    private static partial Regex StoreAppPattern();

    public static List<Entry> Updates(IEnumerable<RawEvent> events)
    {
        var entries = new List<Entry>();
        foreach (var e in events.Where(e => e.Provider == UpdateClient && e.Id == 19))
        {
            var title = (e.Get("updateTitle") is { Length: > 0 } t ? t : e.Data.FirstOrDefault() ?? "").Trim();
            if (title.Length == 0 || IsRoutineUpdate(title)) continue;
            entries.Add(new Entry(e.TimeUtc, EntryKind.Change, WindowsUpdate, title));
        }
        return entries;
    }

    // ---- Driver changes -----------------------------------------------------------------------

    /// <summary>
    /// Windows writes a "device configured" entry (Kernel-PnP 400) each time it sets a device up,
    /// which is far more often than a driver changes. A driver change is kept when:
    ///  - the same device was configured before with a different driver version, and
    ///  - at least one of the two drivers didn't come with Windows (when both did, the change is
    ///    a Windows update, which is already on the timeline), and
    ///  - the device is real or a virtual driver, not one of Windows' software-only devices
    ///    (the SWD ones), which flip back and forth as programs start and stop.
    /// One driver package often serves several devices, so identical changes made within ten
    /// minutes become one entry.
    /// </summary>
    public static List<Entry> DriverChanges(IEnumerable<RawEvent> events)
    {
        var last = new Dictionary<string, (string Version, bool Inbox)>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<(DateTime First, DateTime Last, string Key, string Title, int Count)>();

        foreach (var e in events.Where(e => e.Provider == KernelPnp && e.Id == 400).OrderBy(e => e.TimeUtc))
        {
            var device = e.Get("DeviceInstanceId");
            var version = e.Get("DriverVersion");
            if (device.Length == 0 || version.Length == 0) continue;
            var inbox = e.Get("DriverInbox").Equals("true", StringComparison.OrdinalIgnoreCase);

            var changed = last.TryGetValue(device, out var before) && before.Version != version;
            last[device] = (version, inbox);
            if (!changed || (before.Inbox && inbox)) continue;
            if (device.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)) continue;

            var provider = e.Get("DriverProvider").Trim();
            var kind = DeviceClassNames.TryGetValue(e.Get("ClassGuid").Trim('{', '}'), out var k) ? k + " driver" : "driver";
            var who = provider.Length > 0 ? provider + " " + kind : char.ToUpperInvariant(kind[0]) + kind[1..];
            var title = $"{who}: from {before.Version} to {version}";

            var i = groups.FindLastIndex(g => g.Key == title && e.TimeUtc - g.Last <= TimeSpan.FromMinutes(10));
            if (i >= 0) groups[i] = groups[i] with { Last = e.TimeUtc, Count = groups[i].Count + 1 };
            else groups.Add((e.TimeUtc, e.TimeUtc, title, title, 1));
        }

        // The number of devices goes in the detail, not the title: the title is part of what
        // makes an entry the same entry, and the number can shrink as old events leave the log.
        return groups.Select(g => new Entry(g.First, EntryKind.Change, Driver, g.Title,
            g.Count > 1 ? $"{g.Count} devices use this driver" : null)).ToList();
    }

    /// <summary>
    /// Some driver installs never reach the device configuration log; a graphics driver put in
    /// by its maker's own installer is one (found on a real PC, where months of graphics driver
    /// updates left no "device configured" entry at all). Windows does note each of those in the
    /// System log, when it registers the driver's service (UserPnp 20003). That entry has no
    /// version, but it has the time, the device and the driver package, and a different package
    /// means a different driver.
    ///
    /// Kept: the device's main driver (not helper services), successfully installed, from a
    /// driver package (not a driver that is part of Windows), on a real device, and only when
    /// the device configuration log has nothing for that device within ten minutes (otherwise
    /// the change is already listed, with its versions).
    /// </summary>
    public static List<Entry> DriverInstalls(IEnumerable<RawEvent> systemEvents, IEnumerable<RawEvent> deviceConfigEvents)
    {
        var configEvents = deviceConfigEvents.Where(e => e.Provider == KernelPnp && e.Id == 400).ToList();
        var configured = configEvents
            .Select(e => (Device: e.Get("DeviceInstanceId"), e.TimeUtc))
            .ToLookup(x => x.Device, x => x.TimeUtc, StringComparer.OrdinalIgnoreCase);

        // The device configuration log is small and loses its old events sooner than the System
        // log does. An install from before its oldest event can't be checked against it: it may
        // be one that was listed, with its versions, while that log still reached back so far.
        // Listing it now would show the same change twice, so installs that old are left alone.
        // (They still set what counts as "the install before" for later ones.)
        DateTime? configFrom = configEvents.Count > 0 ? configEvents.Min(e => e.TimeUtc) : null;

        var lastPackage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Entry>();
        foreach (var e in systemEvents.Where(e => e.Provider == "Microsoft-Windows-UserPnp" && e.Id == 20003).OrderBy(e => e.TimeUtc))
        {
            var device = e.Get("DeviceInstanceID");
            var service = e.Get("ServiceName");
            var match = DriverPackagePattern().Match(e.Get("DriverFileName"));
            if (!match.Success || service.Length == 0 || device.Length == 0) continue;
            if (!e.Get("PrimaryService").Equals("true", StringComparison.OrdinalIgnoreCase)) continue;
            if (ParseInt(e.Get("AddServiceStatus")) != 0) continue;
            if (device.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)) continue;

            var package = match.Groups[1].Value;   // e.g. example.inf_amd64_0123456789abcdef
            var sameAsBefore = lastPackage.TryGetValue(service, out var before) ? before.Equals(package, StringComparison.OrdinalIgnoreCase) : (bool?)null;
            lastPackage[service] = package;
            var hardware = HardwareId(device);
            var newDevice = seenDevices.Add(service + "|" + hardware);
            if (configFrom is { } from && e.TimeUtc < from) continue;
            if (configured[device].Any(t => (t - e.TimeUtc).Duration() <= TimeSpan.FromMinutes(10))) continue;

            var infEnd = package.IndexOf(".inf", StringComparison.OrdinalIgnoreCase);
            var inf = infEnd > 0 ? package[..(infEnd + 4)] : package;
            var detail = new List<string> { "for device " + hardware };
            detail.Add((sameAsBefore, newDevice) switch
            {
                (null, _) => "the first install of this driver in the log",
                (_, true) => "a different device from the install before (new or replaced hardware)",
                (true, _) => "the same driver package as the install before (a reinstall)",
                (false, _) => "a different driver package from the install before",
            });
            detail.Add("Windows doesn't record the version here");
            entries.Add(new Entry(e.TimeUtc, EntryKind.Change, Driver, $"Driver installed: {service} ({inf})", Join(detail)));
        }
        return entries;
    }

    [GeneratedRegex(@"\\DriverStore\\FileRepository\\([^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex DriverPackagePattern();

    /// <summary>
    /// The make and model part of a device ID, e.g. <c>PCI\VEN_1111&amp;DEV_2222</c>. The rest of the
    /// ID is dropped: its last part can be derived from the device's serial number.
    /// </summary>
    public static string HardwareId(string deviceInstanceId)
    {
        // Only the forms known to name a maker and a model are kept. On other buses the middle
        // part can itself be unique to one device (a Bluetooth device's address, for one), so
        // there only the kind of connection is given.
        var parts = deviceInstanceId.Split('\\');
        var bus = BusPattern().IsMatch(parts[0]) ? parts[0].ToUpperInvariant() : "unknown";
        var model = parts.Length >= 2 ? MakeAndModelPattern().Match(parts[1]) : Match.Empty;
        return model.Success ? $"{bus}\\{model.Value.ToUpperInvariant()}" : $"{bus} (no make or model given)";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,24}$")]
    private static partial Regex BusPattern();

    [GeneratedRegex(@"VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex MakeAndModelPattern();

    /// <summary>Windows' device classes, by ID, in plain words. Unknown ones show as just "driver".</summary>
    static readonly Dictionary<string, string> DeviceClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["4d36e968-e325-11ce-bfc1-08002be10318"] = "graphics",
        ["4d36e972-e325-11ce-bfc1-08002be10318"] = "network",
        ["4d36e96c-e325-11ce-bfc1-08002be10318"] = "audio",
        ["4d36e97d-e325-11ce-bfc1-08002be10318"] = "system device",
        ["4d36e96e-e325-11ce-bfc1-08002be10318"] = "monitor",
        ["4d36e967-e325-11ce-bfc1-08002be10318"] = "disk",
        ["4d36e96a-e325-11ce-bfc1-08002be10318"] = "storage controller",
        ["4d36e97b-e325-11ce-bfc1-08002be10318"] = "storage controller",
        ["4d36e96b-e325-11ce-bfc1-08002be10318"] = "keyboard",
        ["4d36e96f-e325-11ce-bfc1-08002be10318"] = "mouse",
        ["36fc9e60-c465-11cf-8056-444553540000"] = "USB",
        ["745a17a0-74d3-11d0-b6fe-00a0c90f57da"] = "input device",
        ["e0cbf06c-cd8b-4647-bb8a-263b43f0f974"] = "Bluetooth",
        ["ca3e7ab9-b4c3-4ae6-8251-579ef933890f"] = "camera",
        ["5c4c3332-344d-483c-8739-259e934c9cc8"] = "software component",
        ["e2f84ce7-8efa-411c-aa69-97454ca4cb57"] = "extension",
        ["f2e7dd72-6468-4e36-b6f1-6488f42c1b52"] = "firmware",
        ["50127dc3-0f36-415e-a6cc-4cb3be910b65"] = "processor",
    };

    // ---- Helpers ------------------------------------------------------------------------------

    static int ParseInt(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : 0;
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? (n == 0 ? 0 : n > int.MaxValue ? int.MaxValue : (int)n) : 0;
    }

    static string? Join(List<string> parts) => parts.Count == 0 ? null : string.Join("; ", parts);
}
