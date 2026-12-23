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
    }
}
