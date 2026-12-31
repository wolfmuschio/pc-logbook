namespace PcLogbook;

/// <summary>
/// A made-up PC with a made-up history, for the screenshots and for trying the window without
/// touching real data. Nothing here comes from a real machine.
///
/// The story: a memory profile is switched on, problems start three days later, a Windows update
/// arrives in the middle of them, and they stop after three changes made together.
/// </summary>
static class Demo
{
    static DateTime At(int month, int day, int hour, int minute) => new DateTime(2025, month, day, hour, minute, 0, DateTimeKind.Local).ToUniversalTime();

    /// <summary>The made-up PC's "today", five weeks after its problems stopped.</summary>
    public static DateTime NowUtc => At(3, 20, 12, 0);

    /// <summary>The made-up PC's parts. No real maker or model.</summary>
    public static List<StateItem> Pc =>
    [
        new("BIOS", "Version", "1.10"),
        new("Motherboard", "Maker", "Example Boards Inc."),
        new("Motherboard", "Model", "EX-B650 Example"),
        new("Processor", "Model", "Example CPU 8-Core"),
        new("Windows", "Version", "Windows 11 Home 24H2"),
        new("Windows", "Build", "26100.3000"),
        new("Memory", "Total", "32 GB"),
        new("Memory", "Sticks", "2"),
        new("Memory", "Running speed", "4800 MHz"),
        new("Memory", "Rated speed", "6000 MHz"),
        new("Graphics (Example Graphics 9000)", "Driver version", "2.0.0.0"),
        new("Disks", "Disk 1", "Example SSD 1 TB"),
    ];

    public static void Fill(Store store)
    {
        store.SaveSnapshot(new Snapshot(NowUtc, Pc));
        Entry Problem(DateTime t, string category, string title, string? detail = null) => new(t, EntryKind.Problem, category, title, detail);
        Entry Change(DateTime t, string category, string title, string? detail = null) => new(t, EntryKind.Change, category, title, detail);

        var entries = new List<Entry>
        {
            Problem(At(1, 4, 21, 40), Parsers.GraphicsReset, "The graphics driver stopped responding and was restarted", "driver examplegfx"),
            Change(At(1, 15, 3, 12), Parsers.WindowsUpdate, "2025-01 Security Update (KB5000001) (26100.1000)"),
            Change(At(1, 18, 19, 5), Parsers.Driver, "Example Graphics Co. graphics driver: from 1.0.0.0 to 2.0.0.0"),
            Change(At(1, 18, 19, 4), Parsers.WindowsUpdate, "Example Graphics Co. - Display - 2.0.0.0"),
            new(At(2, 3, 8, 30), EntryKind.Change, Snapshots.Hardware, "Memory running speed: from 4800 MHz to 6000 MHz",
                "usually a memory profile (EXPO or XMP) switched on or off in the BIOS", At(2, 1, 8, 30)),
            Problem(At(2, 5, 22, 14), Parsers.BlueScreen, "Stop code 0x0000001A (MEMORY_MANAGEMENT)", "Windows started again 2 min later"),
            Problem(At(2, 7, 20, 2), Parsers.UnexpectedShutdown, "The PC stopped without shutting down", "Windows started again 11 min later; the power button was held down"),
            Problem(At(2, 8, 16, 45), Parsers.UnexpectedShutdown, "The PC stopped without shutting down", "Windows started again 4 min later"),
            Change(At(2, 9, 3, 20), Parsers.WindowsUpdate, "2025-02 Security Update (KB5000002) (26100.2000)"),
            Problem(At(2, 11, 21, 31), Parsers.BlueScreen, "Stop code 0x0000001A (MEMORY_MANAGEMENT)", "Windows started again 1 min later"),
            Problem(At(2, 12, 19, 8), Parsers.UnexpectedShutdown, "The PC stopped without shutting down", "Windows started again 6 min later"),
            new(At(2, 14, 8, 30), EntryKind.Change, Snapshots.Bios, "BIOS version: from 1.00 to 1.10", null, At(2, 12, 8, 30)),
            new(At(2, 14, 8, 30), EntryKind.Change, Snapshots.Hardware, "Memory running speed: from 6000 MHz to 4800 MHz",
                "usually a memory profile (EXPO or XMP) switched on or off in the BIOS", At(2, 12, 8, 30)),
            Change(At(3, 12, 3, 15), Parsers.WindowsUpdate, "2025-03 Security Update (KB5000003) (26100.3000)"),
        };
        // A burst of corrected errors on one day shows as one row with a count.
        entries.Add(Problem(At(2, 8, 16, 0), Parsers.HardwareErrorCorrected, "Memory error") with { Count = 40 });
        store.AddEntries(entries);

        var together = "g-demo";
        store.SaveNotes(
        [
            new Note("n-demo-1", At(2, 2, 20, 15), "Turned on the memory profile (EXPO) in the BIOS", "Profile 1, 6000 MHz.", NoteKinds.BiosSetting, null),
            new Note("n-demo-2", At(2, 13, 18, 0), "Turned the memory profile off again", null, NoteKinds.BiosSetting, together),
            new Note("n-demo-3", At(2, 13, 18, 0), "Reseated both memory sticks", "Both clicked in fully this time.", NoteKinds.Hardware, together),
            new Note("n-demo-4", At(2, 13, 18, 0), "Updated the BIOS from 1.00 to 1.10", null, NoteKinds.BiosSetting, together),
        ]);

        // One automatic entry carries a note of the user's.
        var blueScreen = store.LoadEntriesWithIds().First(x => x.Entry.TimeUtc == At(2, 5, 22, 14));
        store.SaveMarks([new Mark(blueScreen.Id, false, "Was in a game at the time.")]);

        FillReadings(store);
        FillPower(store);
    }

    /// <summary>Made-up starts, shutdowns and restarts, as if those had been turned on.</summary>
    static void FillPower(Store store)
    {
        const string full = "A full start.";
        var power = new PowerStore(store);
        power.SaveSettings(new PowerSettings { On = true });
        power.Add(
        [
            new(At(1, 18, 19, 10), PowerParser.Restart, "Windows shut down to restart", "Asked for from the Start menu."),
            new(At(1, 18, 19, 11), PowerParser.Start, "Windows started", full),
            new(At(2, 5, 22, 16), PowerParser.Start, "Windows started", full),
            new(At(2, 6, 23, 30), PowerParser.Shutdown, "Windows shut down", "Asked for from the Start menu. Fast start-up: Windows was saved to disk, not fully stopped."),
            new(At(2, 7, 18, 30), PowerParser.Start, "Windows started", "After a shutdown with fast start-up: Windows was loaded back from disk, not started afresh."),
            new(At(2, 7, 20, 13), PowerParser.Start, "Windows started", full),
            new(At(2, 8, 16, 49), PowerParser.Start, "Windows started", full),
            new(At(2, 9, 3, 21), PowerParser.Restart, "Windows shut down to restart", "Asked for by Windows Update (MoUsoCoreWorker.exe). Windows' reason: Operating System: Service pack (Planned)."),
            new(At(2, 9, 3, 22), PowerParser.Start, "Windows started", full),
            new(At(2, 11, 21, 32), PowerParser.Start, "Windows started", full),
            new(At(2, 12, 19, 14), PowerParser.Start, "Windows started", full),
            new(At(2, 13, 17, 50), PowerParser.Shutdown, "Windows shut down", "Asked for from the Start menu."),
            new(At(2, 13, 18, 25), PowerParser.Start, "Windows started", full),
        ]);
    }

    /// <summary>
    /// Made-up game sessions, as if readings had been turned on and copied from gamestats: two
    /// evenings that ended when the PC stopped, and a few that didn't. The game is made up too.
    /// </summary>
    static void FillReadings(Store store)
    {
        var readings = new ReadingsStore(store);
        var ids = store.LoadEntriesWithIds();
        var sessions = new List<ImportedSession>();
        var windows = new List<ImportedWindow>();

        // One reading a second for the ten minutes before `end`. Graphics memory climbs until it is nearly full.
        static List<Reading> Climb(DateTime end, double vramEnd)
        {
            var list = new List<Reading>();
            for (var i = 600; i >= 0; i--)
            {
                var part = (600 - i) / 600.0;
                var values = new double?[ReadingField.All.Length];
                values[ReadingField.Index("vram")] = Math.Round(vramEnd - 4200 * (1 - part) * (1 - part));
                values[ReadingField.Index("ram")] = Math.Round(21000 + 2600 * part + 300 * Math.Sin(i / 9.0));
                values[ReadingField.Index("temp")] = Math.Round(74 + 4 * part + Math.Sin(i / 14.0), 1);
                values[ReadingField.Index("pw")] = Math.Round(296 + 14 * Math.Sin(i / 6.0) + 10 * part);
                values[ReadingField.Index("gpu")] = Math.Round(96 + 3 * Math.Sin(i / 5.0));
                values[ReadingField.Index("cpu")] = Math.Round(34 + 6 * Math.Sin(i / 11.0));
                values[ReadingField.Index("fps")] = Math.Round(118 - 46 * part * part + 4 * Math.Sin(i / 4.0));
                list.Add(new Reading(end.AddSeconds(-i), values));
            }
            return list;
        }

        void Session(DateTime start, DateTime end, DateTime? stoppedAt = null, double vramEnd = 12000)
        {
            var tail = Climb(end, vramEnd);
            double?[] Each(Func<IEnumerable<double>, double> pick) => Enumerable.Range(0, ReadingField.All.Length)
                .Select(i => tail.Any(r => r[i] is not null) ? (double?)Math.Round(pick(tail.Select(r => r[i]!.Value)), 1) : null).ToArray();
            var session = new ImportedSession(ReadingsStore.SessionId(start), start, end, (end - start).TotalSeconds, (int)(end - start).TotalSeconds + 1,
                Each(v => v.Average()), Each(v => v.Max()), "Example Game", "", 0, NowUtc);
            sessions.Add(session);
            if (stoppedAt is { } at && ids.FirstOrDefault(x => x.Entry.TimeUtc == at) is { Id: not null } problem)
                windows.Add(new ImportedWindow(session.Id, problem.Id, at, tail));
        }

        Session(At(1, 10, 19, 30), At(1, 10, 21, 5));
        Session(At(1, 25, 20, 0), At(1, 25, 22, 40));
        Session(At(2, 5, 21, 2), At(2, 5, 22, 13).AddSeconds(52), At(2, 5, 22, 14), vramEnd: 15900);
        Session(At(2, 7, 18, 40), At(2, 7, 20, 1).AddSeconds(20), At(2, 7, 20, 2), vramEnd: 15700);
        Session(At(2, 22, 19, 0), At(2, 22, 22, 30));
        Session(At(3, 8, 14, 0), At(3, 8, 17, 15));
        readings.SaveSessions(sessions);
        readings.AddWindows(windows);
    }
}
