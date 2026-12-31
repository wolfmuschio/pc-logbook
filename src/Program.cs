using System.Globalization;
using System.Text;

namespace PcLogbook;

/// <summary>
/// With no arguments it takes a snapshot, saves what is new in the data folder, and opens the
/// window. With an argument it runs one command as text and exits.
/// </summary>
static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool AttachConsole(int processId);

    [STAThread]
    static int Main(string[] args)
    {
        // A windowed app has no console of its own. For the text commands, borrow the one it was
        // started from (if any), so their output appears there. Output sent to a file or a pipe
        // works either way. The sign-in snapshot has no console to borrow and shows nothing.
        var windowOnly = args.Length == 0 || (args.Length == 2 && args[0] == "--data");
        if (!windowOnly)
        {
            AttachConsole(-1);
            try { Console.OutputEncoding = Encoding.UTF8; } catch (IOException) { }
        }

        // --data <folder> may come anywhere; the rest is one command.
        var rest = args.ToList();
        string? dataFolder = null;
        var at = rest.IndexOf("--data");
        if (at >= 0)
        {
            if (at + 1 >= rest.Count) return Usage();
            dataFolder = rest[at + 1];
            rest.RemoveRange(at, 2);
        }

        try
        {
            var store = new Store(dataFolder ?? Store.DefaultFolder);
            return rest switch
            {
                [] => OpenWindow(store),
                ["--print"] => Print(store),
                ["--demo"] => OpenDemo(),
                ["--preview", var folder] => Preview(folder),
                ["--export", var file] => ExportTo(store, file, null, null),
                ["--export", var file, var from, var to] => ExportTo(store, file, from, to),
                ["--snapshot"] => SnapshotOnly(store),
                ["--look"] => Look(),
                ["--selftest"] => SelfTest.Run(),
                ["--version"] => PrintVersion(),
                ["--readings", "look", var folder] => ReadingsLook(store, folder),
                ["--readings", var what] => ReadingsCommand(store, what),
                ["--starts", var what] => StartsCommand(store, what),
                ["--signin", var what] => SignInCommand(what, dataFolder is null ? null : store.Folder),
                _ => Usage(),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Console.Error.WriteLine("Couldn't finish: " + Store.Shown(e.Message));
            return 1;
        }
    }

    static int Usage()
    {
        Console.Error.WriteLine("""
            Usage:
              pclogbook                 take a snapshot, save what is new, open the window
              pclogbook --print         the same, but print the timeline as text instead
              pclogbook --snapshot      take a snapshot and save what is new, printing one line
              pclogbook --demo          open the window on a made-up PC; your data isn't touched
              pclogbook --preview <dir> draw each screen, with the made-up PC, to PNG files in <dir>
              pclogbook --export <file> [<from> <to>]
                                        write the saved timeline to <file>: Markdown, or CSV if the
                                        name ends in .csv. Dates as 2026-01-31; without them, everything.
                                        Takes no snapshot.
              pclogbook --look          print what the PC's logs hold right now; saves nothing
              pclogbook --signin on     take a snapshot at each sign-in (adds one sign-in entry for you)
              pclogbook --signin off    remove that sign-in entry
              pclogbook --signin status say whether it is on
              pclogbook --selftest      run the built-in tests
              pclogbook --version       print the version and the commit it was built from
              pclogbook --readings look <folder>
                                        look at a gamestats data folder and say what could be imported
                                        from it; stores nothing. Turning readings on is done in the window.
              pclogbook --readings status|off|remove|remove-names
                                        say what is set and stored; stop importing; remove everything
                                        imported; remove only the game names
              pclogbook --starts on|off|status|remove
                                        record when Windows starts, shuts down and restarts (off unless
                                        you turn it on); stop; say what is set and stored; remove them
            Add  --data <folder>  to any of these to use a data folder other than the usual one.
            """);
        return 2;
    }

    // ---- Version ------------------------------------------------------------------------------

    // The build writes "0.1.0+<commit>" when it runs inside the repository, "0.1.0" otherwise.
    static readonly string BuiltAs = System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Program).Assembly)
        ?.InformationalVersion ?? "unknown";

    /// <summary>The version number alone, as shown in the window's title.</summary>
    public static string Version => BuiltAs.Split('+')[0];

    static int PrintVersion()
    {
        var commit = BuiltAs.Contains('+') ? BuiltAs[(BuiltAs.IndexOf('+') + 1)..] : null;
        Console.WriteLine("PC logbook " + Version + (commit is null ? "" : ", built from commit " + commit));
        return 0;
    }

    // ---- Commands -----------------------------------------------------------------------------

    static int OpenWindow(Store store)
    {
        ApplicationConfiguration.Initialize();
        string statusText;
        try { statusText = DescribeWithNotes(Collector.TakeSnapshot(store)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another copy is writing, or the folder can't be written. Show what is saved anyway.
            statusText = "The PC couldn't be checked just now: " + Store.Shown(e.Message);
        }
        Application.Run(new Ui.MainForm(store, statusText + "   Data folder: " + Store.Shown(store.Folder)) { Text = "PC logbook " + Version });
        return 0;
    }

    /// <summary>The window on a made-up PC, in a temporary folder that is deleted on closing.</summary>
    static int OpenDemo()
    {
        ApplicationConfiguration.Initialize();
        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-demo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            Demo.Fill(store);
            Application.Run(new Ui.MainForm(store, "A made-up PC, with its \"today\" set to 20 March 2025. Nothing here is saved, and your own data isn't touched.", () => Demo.NowUtc, madeUp: true) { Text = "PC logbook " + Version + " (made-up PC)" });
            return 0;
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    static int Preview(string folder)
    {
        ApplicationConfiguration.Initialize();
        return Ui.Preview.Run(folder);
    }

    static int Print(Store store)
    {
        var result = Collector.TakeSnapshot(store);
        PrintDetails(result.Snapshot.Items);

        var entries = store.LoadEntries();
        Console.WriteLine();
        Console.WriteLine("TIMELINE (newest first, local time)");
        PrintTimeline(entries);

        Console.WriteLine();
        Console.WriteLine("SUMMARY");
        Console.WriteLine("  " + Describe(result));
        Console.WriteLine($"  Data folder: {Store.Shown(store.Folder)}");
        PrintCounts(entries);
        foreach (var note in result.Notes) Console.WriteLine("  Note: " + note);
        return 0;
    }

    static int ExportTo(Store store, string file, string? from, string? to)
    {
        static DateTime? Day(string? text) =>
            DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        if (from is not null && (Day(from) is null || Day(to) is null || Day(to) < Day(from)))
        {
            Console.Error.WriteLine("Dates are written like 2026-01-31, the first day and then the last.");
            return 2;
        }

        var zone = TimeZoneInfo.Local;
        var (notes, marks) = store.LoadNotes();
        var rows = Timeline.Build(store.LoadEntriesWithIds(), notes, marks, includeHidden: false, zone);
        if (rows.Count == 0)
        {
            Console.Error.WriteLine($"The logbook in {Store.Shown(store.Folder)} is empty; nothing to export.");
            return 1;
        }
        var format = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ExportFormat.Csv : ExportFormat.Markdown;
        var options = new ExportOptions(
            Day(from) ?? Timeline.Local(rows.Min(r => r.TimeUtc), zone).Date,
            Day(to) ?? Timeline.Local(DateTime.UtcNow, zone).Date,
            format);
        var text = Export.Build(rows, store.LoadSnapshot()?.Items, options, zone, DateTime.UtcNow, Export.NamesHere());
        Export.Save(file, text, format);
        Console.WriteLine($"Wrote {Export.Select(rows, options, zone).Count} entries to {Path.GetFullPath(file)}");
        return 0;
    }

    static int SnapshotOnly(Store store)
    {
        var result = Collector.TakeSnapshot(store);
        Console.WriteLine(Describe(result));
        foreach (var note in result.Notes) Console.WriteLine("Note: " + note);
        return 0;
    }

    static int Look()
    {
        var (now, entries, notes) = Collector.ReadPc();
        PrintDetails(now.Items);
        Console.WriteLine();
        Console.WriteLine("TIMELINE from Windows' logs only (newest first, local time)");
        PrintTimeline(entries);
        Console.WriteLine();
        Console.WriteLine("SUMMARY");
        Console.WriteLine("  Nothing was saved.");
        PrintCounts(entries);
        foreach (var note in notes) Console.WriteLine("  Note: " + note);
        return 0;
    }

    static int SignInCommand(string what, string? dataFolder)
    {
        var exe = Environment.ProcessPath ?? throw new IOException("The app couldn't find its own path.");
        var wanted = SignIn.Command(exe, dataFolder);
        var current = SignIn.Current();
        switch (what)
        {
            case "on":
                SignIn.On(wanted);
                Console.WriteLine("On. Windows will run this at each sign-in:");
                Console.WriteLine("  " + wanted);
                Console.WriteLine("If the app is moved, run --signin on again from its new place.");
                return 0;
            case "off":
                Console.WriteLine(SignIn.Off() ? "Off. The sign-in entry was removed." : "It was already off.");
                return 0;
            case "status":
                if (current is null) Console.WriteLine("Off.");
                else if (current == wanted) Console.WriteLine("On: " + current);
                else Console.WriteLine($"On, but for a different place or data folder:\n  {current}\nRun --signin on to point it here.");
                return 0;
            default:
                return Usage();
        }
    }

    // ---- Starts, shutdowns and restarts (optional) --------------------------------------------

    static int StartsCommand(Store store, string what)
    {
        var power = new PowerStore(store);
        switch (what)
        {
            case "status":
                Console.WriteLine(power.LoadSettings().On ? "On." : "Off.");
                Console.WriteLine(PowerView.Stored(power.Load(), TimeZoneInfo.Local));
                return 0;
            case "on":
                using (store.Lock()) power.SaveSettings(new PowerSettings { On = true });
                var notes = new List<string>();
                var added = PowerLog.Run(store, notes) ?? 0;
                Console.WriteLine($"On. {added} found in Windows' log and added. Each snapshot from now on adds what is new.");
                foreach (var note in notes) Console.WriteLine("Note: " + note);
                return 0;
            case "off":
                using (store.Lock()) power.SaveSettings(new PowerSettings { On = false });
                Console.WriteLine("Off. Windows' log is no longer read for these. What was recorded is kept; --starts remove deletes it.");
                return 0;
            case "remove":
                using (store.Lock()) power.RemoveAll();
                Console.WriteLine("Every recorded start, shutdown and restart has been removed.");
                if (power.LoadSettings().On) Console.WriteLine("It is still on, so the next snapshot will read Windows' log again. --starts off stops that.");
                return 0;
            default:
                return Usage();
        }
    }

    // ---- Readings recorded by gamestats (optional) --------------------------------------------

    static int ReadingsLook(Store store, string folder)
    {
        var settings = new ReadingsStore(store).LoadSettings();
        var report = ReadingsImport.Run(store, folder, save: false, settings.ImportNames, DateTime.UtcNow, ReadingsFolder.Probe.Windows);
        foreach (var line in report.Lines()) Console.WriteLine(Store.Shown(line));
        return report.Problem is null && report.Readable > 0 ? 0 : 1;
    }

    static int ReadingsCommand(Store store, string what)
    {
        var readings = new ReadingsStore(store);
        var settings = readings.LoadSettings();
        switch (what)
        {
            case "status":
                Console.WriteLine(settings.On ? "On." : "Off.");
                if (settings.Folder is not null)
                    Console.WriteLine($"Folder: {Store.Shown(settings.Folder)}{(settings.FolderIsConfirmed ? "" : " (not confirmed, so nothing is imported from it)")}");
                Console.WriteLine($"Game names: {(settings.ImportNames ? "imported" : "not imported")}, {(settings.ExportNames ? "included in exports" : "left out of exports")}.");
                var sessions = readings.LoadSessions();
                Console.WriteLine($"Stored: {sessions.Count} session summaries ({sessions.Count(s => s.Name is not null)} with a name), and readings before {readings.LoadWindows().Count(w => w.Readings.Count > 0)} problem(s).");
                if (readings.LoadReport() is { } last)
                {
                    Console.WriteLine($"Last import, {Local(last.AtUtc):yyyy-MM-dd HH:mm}:");
                    foreach (var line in last.Lines) Console.WriteLine("  " + Store.Shown(line));
                }
                return 0;
            case "off":
                using (store.Lock())
                {
                    settings.On = false;
                    readings.SaveSettings(settings);
                }
                Console.WriteLine("Off. Nothing more will be imported. What was imported before is kept; --readings remove deletes it.");
                return 0;
            case "remove":
                using (store.Lock()) readings.RemoveAll();
                Console.WriteLine("Every imported session summary and reading has been removed.");
                return 0;
            case "remove-names":
                int removed;
                using (store.Lock()) removed = readings.RemoveNames();
                Console.WriteLine($"The game's name was removed from {removed} session(s). The summaries and readings are kept.");
                if (settings.On && settings.ImportNames)
                    Console.WriteLine("Names are still set to be imported, so they will be filled in again at the next snapshot. Turn that off in the window first.");
                return 0;
            default:
                return Usage();
        }
    }

    // ---- Printing -----------------------------------------------------------------------------

    /// <summary>
    /// For the window's status line: what the snapshot found, and anything that couldn't be
    /// read. Without the second part a failed read would look the same as "nothing happened".
    /// </summary>
    public static string DescribeWithNotes(SnapshotResult r) =>
        r.Notes.Count == 0 ? Describe(r) : $"{Describe(r)}   Not everything could be read: {string.Join("  ", r.Notes)}";

    public static string Describe(SnapshotResult r)
    {
        var logs = $"{r.NewFromLogs.Count} new from Windows' logs";
        if (r.Previous is null) return $"First snapshot taken: {logs}. Changes to the PC's details are found from the next snapshot on.";
        return $"Snapshot taken: {logs}, {r.NewFromComparing.Count} found by comparing with the snapshot of {Local(r.Previous.TakenUtc):yyyy-MM-dd HH:mm}.";
    }

    static void PrintDetails(List<StateItem> items)
    {
        Console.WriteLine("CURRENT DETAILS");
        foreach (var group in items.GroupBy(i => i.Group))
        {
            Console.WriteLine($"  {group.Key}");
            foreach (var item in group) Console.WriteLine($"    {item.Name,-16}{item.Value}");
        }
    }

    static void PrintTimeline(List<Entry> entries)
    {
        if (entries.Count == 0) { Console.WriteLine("  Nothing yet."); return; }
        foreach (var day in entries.OrderByDescending(e => e.TimeUtc).GroupBy(e => Local(e.TimeUtc).Date))
        {
            Console.WriteLine($"  {day.Key.ToString("yyyy-MM-dd dddd", CultureInfo.InvariantCulture)}");
            // Identical entries on one day (a burst of corrected errors, say) print once with a count.
            foreach (var same in day.GroupBy(e => (e.Kind, e.Category, e.Title, e.Detail)))
            {
                var first = same.Last(); // newest first, so the last is the earliest
                var times = same.Sum(e => e.Count);
                var count = times > 1 ? $" (x{times}, first at this time)" : "";
                var detail = first.Detail is null ? "" : $" - {first.Detail}";
                // A change found by comparing snapshots: the time shown is when it was noticed.
                var window = first.NotBeforeUtc is { } after
                    ? $" - noticed at this time; it happened some time after {Local(after):yyyy-MM-dd HH:mm}"
                    : "";
                Console.WriteLine($"    {Local(first.TimeUtc):HH:mm}  {Label(first.Kind)} {first.Category}: {first.Title}{detail}{window}{count}");
            }
        }
    }

    static void PrintCounts(List<Entry> entries)
    {
        if (entries.Count > 0) Console.WriteLine($"  Oldest entry: {Local(entries.Min(e => e.TimeUtc)):yyyy-MM-dd}.");
        foreach (var g in entries.GroupBy(e => (e.Kind, e.Category)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Category))
            Console.WriteLine($"  {g.Sum(e => e.Count),5}  {Label(g.Key.Kind)} {g.Key.Category}");
    }

    // A word, not colour alone, tells changes and problems apart.
    static string Label(EntryKind kind) => kind == EntryKind.Problem ? "[PROBLEM]" : "[change] ";

    static DateTime Local(DateTime utc) => utc.ToLocalTime();
}
