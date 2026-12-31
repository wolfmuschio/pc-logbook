namespace PcLogbook;

// The checks for starts, shutdowns and restarts. Every event here is made up.
static partial class SelfTest
{
    static RawEvent PowerEventAt(string provider, int id, DateTime time, params (string Name, string Value)[] fields) => new()
    {
        Provider = provider, Id = id, Level = 4, TimeUtc = time,
        Named = fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.OrdinalIgnoreCase),
        Data = fields.Select(f => f.Value).ToList(),
        Binary = [],
    };

    static void StartsAndShutdowns()
    {
        var day = new DateTime(2025, 2, 9, 0, 0, 0, DateTimeKind.Utc);
        RawEvent Start(double minutes, string type) => PowerEventAt("Microsoft-Windows-Kernel-Boot", 27, day.AddMinutes(minutes), ("BootType", type));
        RawEvent Stop(double minutes) => PowerEventAt("Microsoft-Windows-Kernel-General", 13, day.AddMinutes(minutes), ("StopTime", "2025-02-09T00:00:00Z"));
        RawEvent Asked(double minutes, string type, string program = @"C:\WINDOWS\system32\MoUsoCoreWorker.exe (EXAMPLE-PC)", string reason = "Operating System: Service pack (Planned)") =>
            PowerEventAt("User32", 1074, day.AddMinutes(minutes), ("param1", program), ("param2", "EXAMPLE-PC"), ("param3", reason),
                ("param4", "0x80020010"), ("param5", type), ("param6", "a comment someone typed"), ("param7", @"EXAMPLE-PC\example-user"));

        // A restart for an update that asked twice, a shutdown with fast start-up, a start after it,
        // a stop nobody asked for, and a request that came to nothing.
        var events = new List<RawEvent>
        {
            Asked(10, "restart"), Asked(11, "restart"), Stop(12), Start(13, "0"),
            Asked(100, "power off", @"C:\WINDOWS\SystemApps\Example_abc\StartMenuExperienceHost.exe (EXAMPLE-PC)", "Other (Unplanned)"), Start(600, "1"),
            Stop(700), Start(701, "0x2"),
            Asked(800, "restart", @"C:\Tools\odd name;rm.exe (EXAMPLE-PC)"), Asked(900, "herunterfahren", "nonsense"), Stop(905), Start(906, "7"),
        };
        var found = PowerParser.Parse(events);
        PowerEvent At(double minutes) => found.Single(e => e.TimeUtc == day.AddMinutes(minutes));

        Check("starts: one row per start, per orderly stop, and per request that no stop followed", found.Count == 9
            && found.Zip(found.Skip(1)).All(p => p.First.TimeUtc >= p.Second.TimeUtc));
        Check("starts: a restart is dated when Windows stopped, and says who asked and why",
            At(12) is { Category: PowerParser.Restart, Title: "Windows shut down to restart" } restart
            && restart.Detail == "Asked for by Windows Update (MoUsoCoreWorker.exe). Windows' reason: Operating System: Service pack (Planned).");
        Check("starts: two requests before one stop are one row", !found.Any(e => e.TimeUtc == day.AddMinutes(10) || e.TimeUtc == day.AddMinutes(11)));
        Check("starts: the kind of start is said", At(13).Detail == "A full start." && At(600).Detail!.StartsWith("After a shutdown with fast start-up")
            && At(701).Detail == "Woke from hibernation." && At(906) is { Title: "Windows started", Detail: null });
        Check("starts: a shutdown with fast start-up has no orderly stop, and is still a shutdown",
            At(100) is { Category: PowerParser.Shutdown, Title: "Windows shut down" } fast
            && fast.Detail == "Asked for from the Start menu. Fast start-up: Windows was saved to disk, not fully stopped.");
        Check("starts: a stop nobody asked for doesn't guess which it was",
            At(700) is { Category: PowerParser.Shutdown, Title: "Windows shut down or restarted" } alone && alone.Detail!.Contains("didn't record who asked"));
        Check("starts: a request nothing followed is only a request", At(800) is { Category: PowerParser.Restart, Title: "Restart asked for" } only
            && only.Detail == "Windows' reason: Operating System: Service pack (Planned). Windows recorded no orderly shutdown after it.");
        Check("starts: a word Windows wrote in another language isn't guessed at", At(905) is { Title: "Windows shut down or restarted" });
        Check("starts: the user name, the PC name and a typed comment are never taken",
            found.All(e => !$"{e.Title} {e.Detail}".Contains("EXAMPLE-PC", StringComparison.OrdinalIgnoreCase)
                && !$"{e.Title} {e.Detail}".Contains("example-user") && !$"{e.Title} {e.Detail}".Contains("comment")));
        Check("starts: only a plain file name is kept of the program",
            PowerParser.ProgramName(@"C:\Windows\System32\shutdown.exe (EXAMPLE-PC)") == "shutdown.exe" && PowerParser.ProgramName(@"C:\A (B)\x.exe (EXAMPLE-PC)") == "x.exe"
            && PowerParser.ProgramName("EXAMPLE-PC") is null && PowerParser.ProgramName(@"C:\Tools\odd name;rm.exe (PC)") is null
            && PowerParser.ProgramName(new string('a', 80) + ".exe") is null && PowerParser.ProgramName("") is null);
        Check("starts: the query asks Windows for these three records and no others",
            PowerParser.Query.Split("EventID=").Length == 4 && !EventLogSource.SystemQuery.Contains("1074") && !EventLogSource.SystemQuery.Contains("Kernel-Boot"));

        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            var power = new PowerStore(store);
            Check("starts: off until turned on, and then nothing is read or stored", !power.LoadSettings().On && PowerLog.Run(store) is null
                && !File.Exists(Path.Combine(folder, "power.jsonl")));

            // The two optional things share one settings file; saving one must not undo the other.
            var readings = new ReadingsStore(store);
            readings.SaveSettings(new ReadingsSettings { On = true, Folder = @"D:\Example", ConfirmedFolder = @"D:\Example", ImportNames = true });
            power.SaveSettings(new PowerSettings { On = true });
            readings.SaveSettings(readings.LoadSettings());
            Check("starts: its switch and the readings' choices are kept side by side",
                power.LoadSettings().On && readings.LoadSettings() is { On: true, ImportNames: true, FolderIsConfirmed: true });
            power.SaveSettings(new PowerSettings { On = false });
            Check("starts: turning it off leaves the readings' choices alone", !power.LoadSettings().On && readings.LoadSettings().On);
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{ not json");
            Check("starts: settings that can't be read mean off", !power.LoadSettings().On && !readings.LoadSettings().On);

            Check("starts: storing adds each once", power.Add(found) == 9 && power.Add(found) == 0 && power.Load().Count == 9
                && power.Add([found[0] with { Detail = "reworded" }]) == 0 && power.Load().SequenceEqual(found));
            Check("starts: an unreadable line is passed over", AppendLine(Path.Combine(folder, "power.jsonl"), "{ not json") && power.Load().Count == 9);

            var zone = TimeZoneInfo.Utc;
            var rows = PowerView.Rows(power.Load());
            Check("starts: each is a row of its own that can't be mistaken for a stored entry", rows.Count == 9
                && rows.All(r => r.IsPower && !r.IsSession && !r.IsNote && r.KindWord == "On/off" && r.Ids is [var id] && id.StartsWith("power:")));
            Check("starts: the count says how far back they go", PowerView.Stored(power.Load(), zone) == "9 starts, shutdowns and restarts are stored, the earliest from 9 February 2025."
                && PowerView.Stored([found[0]], zone).StartsWith("1 start, shutdown or restart is stored") && PowerView.Stored([], zone) == "None are stored.");

            // On the timeline and in exports, beside made-up entries.
            Demo.Fill(new Store(Path.Combine(folder, "demo")));
            var demo = new Store(Path.Combine(folder, "demo"));
            var (notes, marks) = demo.LoadNotes();
            var own = Timeline.Build(demo.LoadEntriesWithIds(), notes, marks, includeHidden: false, zone);
            var demoPower = PowerView.Rows(new PowerStore(demo).Load());
            Check("demo: the made-up PC has made-up starts and shutdowns", demoPower.Count == 13 && new PowerStore(demo).LoadSettings().On);
            var ticked = Timeline.Ticked(own, [], demoPower, true, true, true, false, power: true);
            Check("show: starts and shutdowns are slotted in by time when ticked, and no own row is lost or moved",
                ticked.Count == own.Count + 13 && ticked.Zip(ticked.Skip(1)).All(p => p.First.TimeUtc >= p.Second.TimeUtc)
                && ticked.Where(r => !r.IsPower).SequenceEqual(own));
            Check("show: unticked, they are not there; alone, only they are",
                Timeline.Ticked(own, [], demoPower, true, true, true, false, power: false).SequenceEqual(own)
                && Timeline.Ticked(own, [], demoPower, false, false, false, false, power: true).SequenceEqual(demoPower));

            List<Row> both = [.. own, .. demoPower];
            var options = new ExportOptions(new DateTime(2025, 1, 1), new DateTime(2025, 3, 20), ExportFormat.Markdown);
            string Out(ExportOptions o) => Export.Build(both, Demo.Pc, o, zone, Demo.NowUtc, ("EXAMPLE-PC", "example-user"));
            Check("export: starts and shutdowns are left out unless asked for", !Out(options).Contains("On/off") && !Out(options).Contains("Windows shut down")
                && Out(options) == Export.Build(own, Demo.Pc, options, zone, Demo.NowUtc, ("EXAMPLE-PC", "example-user"))
                && !Out(options with { Format = ExportFormat.Csv }).Contains("On/off"));
            var with = Out(options with { Power = true });
            Check("export: when asked for they are there, counted apart from changes",
                with.Contains("**On/off** (Restart): Windows shut down to restart") && with.Contains(", 13 starts and shutdowns of Windows.")
                && with.Contains(Out(options).Split('\n')[2].Split(" written by hand")[0])
                && Out(options with { Power = true, Format = ExportFormat.Csv }).Split('\n').Count(l => l.Contains(",On/off,")) == 13);
            Check("export: they don't depend on the other boxes", Export.Select(both, options with { Power = true, Problems = false, Changes = false, Notes = false }, zone).Count == 13);

            power.RemoveAll();
            File.WriteAllText(Path.Combine(folder, "power.jsonl.tmp"), "left over");
            power.RemoveAll();
            Check("starts: removing them removes the file and anything a cut-short save left", power.Load().Count == 0 && Directory.GetFiles(folder, "power*").Length == 0);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    static bool AppendLine(string path, string line)
    {
        File.AppendAllText(path, line + "\n");
        return true;
    }
}
