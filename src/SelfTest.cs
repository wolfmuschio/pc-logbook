using System.Reflection;
using System.Xml;

namespace PcLogbook;

/// <summary>
/// The built-in tests (<c>pclogbook --selftest</c>). No test framework, as that would mean a
/// third-party package. They run the parsers on the sample entries saved inside the exe, and
/// never read from the PC.
/// </summary>
static partial class SelfTest
{
    static int failed, passed;

    public static int Run()
    {
        Shutdowns();
        BlueScreens();
        HardwareErrorsAndResets();
        Updates();
        Drivers();
        DriverInstalls();
        Memory();
        SnapshotComparison();
        Storage();
        SignInEntry();
        NotesAndTimeline();
        WhatChangedBefore();
        WhatHappenedAfter();
        StabilityView();
        ReviewFixes();
        Readings();
        Exporting();
        BadInput();
        NothingPersonal();

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? $"All {passed} checks passed." : $"{failed} of {passed + failed} checks FAILED.");
        return failed == 0 ? 0 : 1;
    }

    static void Shutdowns()
    {
        var entries = Parsers.ShutdownsAndBlueScreens(Sample("shutdown.xml"));
        Check("shutdown: the two entries for one stop become one problem", entries.Count == 1);
        var e = entries[0];
        Check("shutdown: it is an unexpected shutdown", e is { Kind: EntryKind.Problem, Category: Parsers.UnexpectedShutdown });
        Check("shutdown: dated when the PC stopped (UTC half of the binary data), not when it restarted",
            e.TimeUtc == new DateTime(2025, 7, 14, 20, 6, 23, 337, DateTimeKind.Utc));
        Check("shutdown: says how long until Windows started again", e.Detail?.Contains("14 min later") == true);

        var alone = Parsers.ShutdownsAndBlueScreens(Sample("shutdown-alone.xml")).OrderBy(x => x.TimeUtc).ToList();
        Check("shutdown alone: two restarts give two problems", alone.Count == 2);
        Check("shutdown alone: dated at the restart, and says so",
            alone[0].TimeUtc == new DateTime(2025, 8, 2, 9, 15, 0, DateTimeKind.Utc) && alone[0].Detail?.Contains("wasn't recorded") == true);
        Check("shutdown alone: no power button mention without one", alone[0].Detail?.Contains("power button") == false);
        Check("shutdown alone: a held power button is mentioned", alone[1].Detail?.Contains("power button") == true);
    }

    static void BlueScreens()
    {
        var entries = Parsers.ShutdownsAndBlueScreens(Sample("bluescreen.xml"));
        Check("blue screen: three entries for one crash become one problem", entries.Count == 1);
        var e = entries[0];
        Check("blue screen: it is a blue screen, not an unexplained shutdown", e.Category == Parsers.BlueScreen);
        Check("blue screen: stop code and its name are shown", e.Title == "Stop code 0x00000116 (VIDEO_TDR_FAILURE)");
        Check("blue screen: dated when the PC stopped", e.TimeUtc == new DateTime(2025, 9, 3, 19, 0, 5, DateTimeKind.Utc));

        var only1001 = Parsers.ShutdownsAndBlueScreens(Sample("bluescreen.xml").Where(x => x.Id == 1001));
        Check("blue screen: a bug check entry on its own still gives one blue screen",
            only1001.Count == 1 && only1001[0].Category == Parsers.BlueScreen && only1001[0].Title.Contains("0x00000116"));

        var no1001 = Parsers.ShutdownsAndBlueScreens(Sample("bluescreen.xml").Where(x => x.Id != 1001));
        Check("blue screen: the stop code in the restart entry is enough",
            no1001.Count == 1 && no1001[0].Category == Parsers.BlueScreen && no1001[0].Title.Contains("VIDEO_TDR_FAILURE"));
    }

    static void HardwareErrorsAndResets()
    {
        var sample = Sample("hardware-errors.xml");
        var errors = Parsers.HardwareErrors(sample).OrderBy(x => x.TimeUtc).ToList();
        Check("hardware errors: two reports", errors.Count == 2);
        Check("hardware errors: a warning is a corrected error", errors[0].Category == Parsers.HardwareErrorCorrected && errors[0].Title == "PCIe error");
        Check("hardware errors: the device is named", errors[0].Detail?.Contains("PCI\\VEN_1111&DEV_2222") == true);
        Check("hardware errors: an error is an uncorrected one", errors[1].Category == Parsers.HardwareError && errors[1].Title.StartsWith("Processor error"));

        var resets = Parsers.GraphicsResets(sample);
        Check("graphics reset: found, with the driver's name",
            resets.Count == 1 && resets[0].Category == Parsers.GraphicsReset && resets[0].Detail == "driver examplegfx");
    }

    static void Updates()
    {
        var entries = Parsers.Updates(Sample("updates.xml")).OrderBy(x => x.TimeUtc).ToList();
        Check("updates: routine ones are left out, two remain", entries.Count == 2);
        Check("updates: the Windows update is kept", entries[0].Title == "2025-11 Security Update (KB5000001) (26100.1234)");
        Check("updates: the driver update is kept", entries[1].Title.StartsWith("Example Audio Co."));
        Check("updates: they are changes", entries.All(x => x is { Kind: EntryKind.Change, Category: Parsers.WindowsUpdate }));
        Check("updates: a title that merely starts with 9 is not taken for a Store app",
            !Parsers.IsRoutineUpdate("9th Example Driver Update (1.0)"));
    }

    static void Drivers()
    {
        var entries = Parsers.DriverChanges(Sample("drivers.xml")).OrderBy(x => x.TimeUtc).ToList();
        Check("drivers: three changes, no more", entries.Count == 3);
        Check("drivers: the graphics driver change, worded from-to",
            entries[0].Title == "Example Graphics Co. graphics driver: from 1.0.0.0 to 2.0.0.0"
            && entries[0].TimeUtc == new DateTime(2025, 7, 1, 18, 30, 0, DateTimeKind.Utc));
        Check("drivers: three devices changed together are one entry, dated at the first",
            entries[1] is { Title: "Example Audio Co. audio driver: from 5.0.0.0 to 6.0.0.0", Detail: "3 devices use this driver" }
            && entries[1].TimeUtc == new DateTime(2025, 8, 15, 20, 0, 0, DateTimeKind.Utc));
        Check("drivers: moving from Windows' driver to the maker's is a change",
            entries[2].Title == "Example Camera Co. camera driver: from 10.0.26100.1 to 3.0.0.0");
        Check("drivers: a Windows driver replaced by a Windows driver is not listed", !entries.Any(x => x.Title.Contains("firmware")));
        Check("drivers: software-only devices are not listed", !entries.Any(x => x.Title.Contains("Tunnel")));
    }

    static void DriverInstalls()
    {
        var entries = Parsers.DriverInstalls(Sample("driver-installs.xml"), []).OrderBy(x => x.TimeUtc).ToList();
        Check("driver installs: three installs of the main driver, nothing else", entries.Count == 3
            && entries.All(x => x is { Kind: EntryKind.Change, Category: Parsers.Driver, Title: "Driver installed: examplegfx (ex_disp.inf)" }));
        Check("driver installs: first, then a different package, then a reinstall",
            entries[0].Detail?.Contains("first install") == true
            && entries[1].Detail?.Contains("a different driver package") == true
            && entries[2].Detail?.Contains("a reinstall") == true);
        Check("driver installs: the device is named by make and model only",
            entries[0].Detail?.Contains(@"for device PCI\VEN_1111&DEV_2222;") == true);
        Check("driver installs: the serial-derived end of the device ID never appears",
            !entries.Any(x => x.Detail!.Contains("ABCDEF0123456789") || x.Detail.Contains("SUBSYS")));

        // The third install made for a different card: that is new hardware, not a reinstall.
        var text = SampleText("driver-installs.xml");
        var third = text.LastIndexOf("DEV_2222", text.IndexOf("usbser", StringComparison.Ordinal), StringComparison.Ordinal);
        var swapped = Parsers.DriverInstalls(RawEvent.ParseMany(text[..third] + "DEV_9999" + text[(third + 8)..]), [])
            .OrderBy(x => x.TimeUtc).ToList();
        Check("driver installs: the same driver on a different card is flagged as new hardware",
            swapped.Count == 3 && swapped[2].Detail?.Contains(@"PCI\VEN_1111&DEV_9999; a different device") == true);

        // The same device has a "device configured" entry two minutes after the second install:
        // that change is then already listed with its versions, so the install is not repeated.
        var configured = RawEvent.ParseMany(SampleText("drivers.xml")
            .Replace(@"PCI\VEN_1111&amp;DEV_2222\0001", @"PCI\VEN_1111&amp;DEV_2222&amp;SUBSYS_33334444&amp;REV_A1\ABCDEF0123456789")
            .Replace("2025-07-01T18:30:00", "2025-04-10T19:32:00")
            .Replace("2025-06-01T10:04:00", "2025-02-01T10:04:00")); // so that log reaches back before the installs
        var fewer = Parsers.DriverInstalls(Sample("driver-installs.xml"), configured);
        Check("driver installs: not repeated when the configuration log has the same change",
            fewer.Count == 2 && !fewer.Any(x => x.TimeUtc == new DateTime(2025, 4, 10, 19, 30, 0, DateTimeKind.Utc)));
        Check("driver installs: the skipped install still counts as 'the install before'",
            fewer.OrderBy(x => x.TimeUtc).Last().Detail?.Contains("a reinstall") == true);
    }

    static void Memory()
    {
        // A made-up firmware table: a BIOS structure with no text, two fitted sticks (one of them
        // 32 GB, which uses the extended size field), an empty slot, and the end marker.
        var table = new List<byte>();
        table.AddRange([0, 4, 0, 0, 0, 0]);                         // type 0, no strings
        table.AddRange(StickStructure(1, sizeField: 16384, extendedMb: 0, rated: 6000, configured: 3600, "DIMM A1", "EX-16G-6000"));
        table.AddRange(StickStructure(2, sizeField: 0x7FFF, extendedMb: 32768, rated: 6000, configured: 3600, "DIMM B1", "EX-32G-6000"));
        table.AddRange(StickStructure(3, sizeField: 0, extendedMb: 0, rated: 0, configured: 0, "DIMM A2", ""));
        table.AddRange([127, 4, 9, 0, 0, 0]);                       // end of table

        var sticks = Smbios.ParseMemory(table.ToArray());
        Check("memory: two fitted sticks, the empty slot skipped", sticks.Count == 2);
        Check("memory: size, type, slot and part number", sticks[0] is { SizeMb: 16384, Type: "DDR5", Slot: "DIMM A1", PartNumber: "EX-16G-6000" });
        Check("memory: a 32 GB stick's size comes from the extended field", sticks[1].SizeMb == 32768);
        Check("memory: rated and running speed are told apart", sticks.All(s => s is { RatedMhz: 6000, ConfiguredMhz: 3600 }));

        var items = new List<StateItem>();
        StateReader.Memory(items, sticks);
        Check("memory: total and running speed as details",
            items.Any(i => i is { Name: "Total", Value: "48 GB" }) && items.Any(i => i is { Name: "Running speed", Value: "3600 MHz" }));

        Check("memory: a cut-off table doesn't crash", Smbios.ParseMemory(table.Take(40).ToArray()).Count == 0);
    }

    static byte[] StickStructure(int handle, int sizeField, int extendedMb, int rated, int configured, string slot, string part)
    {
        var f = new byte[0x5C];
        f[0] = 17; f[1] = (byte)f.Length; f[2] = (byte)handle;
        f[0x0C] = (byte)sizeField; f[0x0D] = (byte)(sizeField >> 8);
        f[0x10] = 1;                 // slot name is string 1
        f[0x12] = 0x22;              // DDR5
        f[0x15] = (byte)rated; f[0x16] = (byte)(rated >> 8);
        f[0x19] = 2;                 // serial number is string 2: present, and never read
        f[0x1A] = 3;                 // part number is string 3
        BitConverter.GetBytes(extendedMb).CopyTo(f, 0x1C);
        f[0x20] = (byte)configured; f[0x21] = (byte)(configured >> 8);
        var bytes = new List<byte>(f);
        foreach (var s in new[] { slot, "SERIAL-DO-NOT-READ", part.Length > 0 ? part : " " })
        {
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(s));
            bytes.Add(0);
        }
        bytes.Add(0);
        return bytes.ToArray();
    }

    // ---- Phase 2: snapshots and storage -------------------------------------------------------

    static readonly DateTime T0 = new(2025, 5, 1, 8, 0, 0, DateTimeKind.Utc);
    static readonly DateTime T1 = new(2025, 5, 8, 8, 0, 0, DateTimeKind.Utc);
    const string Card = "Graphics (NVIDIA Example Card)";

    /// <summary>A made-up PC. Each test changes one thing about it.</summary>
    static Snapshot Pc(DateTime taken, Func<StateItem, StateItem?>? change = null)
    {
        var items = new List<StateItem>
        {
            new("BIOS", "Version", "1.00"), new("BIOS", "Date", "01/15/2025"),
            new("Motherboard", "Model", "EXAMPLE B1"),
            new("Processor", "Model", "Example CPU 8-Core"),
            new("Windows", "Version", "Windows 11 25H2"), new("Windows", "Build", "26100.1000"),
            new("Memory", "Total", "32 GB"), new("Memory", "Sticks", "2"),
            new("Memory", "Running speed", "3600 MHz"), new("Memory", "Rated speed", "6000 MHz"),
            new("Memory", "DIMM A1", "16 GB DDR5 EX-16G-6000"), new("Memory", "DIMM B1", "16 GB DDR5 EX-16G-6000"),
            new(Card, "Driver version", "1.0.0.0"), new(Card, "Driver date", "1-10-2025"), new(Card, "Memory", "16 GB"),
            new("Disks", "Disk 1", "EX-SSD (1000 GB)"), new("Disks", "Disk 2", "EX-HDD (4000 GB)"),
        };
        if (change is not null) items = items.Select(change).OfType<StateItem>().ToList();
        return new Snapshot(taken, items);
    }

    static Func<StateItem, StateItem?> Set(string group, string name, string value) =>
        i => i.Group == group && i.Name == name ? i with { Value = value } : i;

    static void SnapshotComparison()
    {
        var before = Pc(T0);
        Check("compare: an unchanged PC gives no changes", Snapshots.Compare(before, Pc(T1), []).Count == 0);

        var bios = Snapshots.Compare(before, Pc(T1, i => i.Group != "BIOS" ? i : i.Name == "Version" ? i with { Value = "1.10" } : i with { Value = "04/02/2025" }), []);
        Check("compare: a BIOS update is one change, worded from-to",
            bios.Count == 1 && bios[0] is { Kind: EntryKind.Change, Category: Snapshots.Bios, Title: "BIOS version: from 1.00 to 1.10" });
        Check("compare: with no log entry to date it, it is marked as between the two snapshots",
            bios[0].TimeUtc == T1 && bios[0].NotBeforeUtc == T0);

        var speed = Snapshots.Compare(before, Pc(T1, Set("Memory", "Running speed", "6000 MHz")), []);
        Check("compare: memory running at a different speed is one change, with what usually causes it",
            speed.Count == 1 && speed[0].Title == "Memory running speed: from 3600 MHz to 6000 MHz" && speed[0].Detail?.Contains("EXPO") == true);

        // The first disk is taken out, so the second moves up to "Disk 1". Only the removal is a change.
        var disk = Snapshots.Compare(before, Pc(T1, i => i is ("Disks", "Disk 1", _) ? null : i is ("Disks", _, _) ? i with { Name = "Disk 1" } : i), []);
        Check("compare: a removed disk is one change, and the disks left aren't mistaken for changed",
            disk.Count == 1 && disk[0] is { Category: Snapshots.Hardware, Title: "Disk removed: EX-SSD (1000 GB)" });

        var stick = Snapshots.Compare(before, Pc(T1, i => i is ("Memory", "DIMM B1", _) ? null
            : i is ("Memory", "Total", _) ? i with { Value = "16 GB" } : i is ("Memory", "Sticks", _) ? i with { Value = "1" } : i), []);
        Check("compare: a removed memory stick is named by its slot",
            stick.Any(e => e.Title == "Memory stick removed from DIMM B1: 16 GB DDR5 EX-16G-6000") && stick.Any(e => e.Title == "Memory total: from 32 GB to 16 GB"));

        var card = Snapshots.Compare(before, Pc(T1, i => i.Group == Card ? null : i), []);
        Check("compare: a removed graphics card is one change, not one per detail",
            card.Count == 1 && card[0].Title == "Graphics card removed: NVIDIA Example Card");

        // Graphics driver: three ways it can be dated.
        var newDriver = Pc(T1, Set(Card, "Driver version", "2.0.0.0"));
        var undated = Snapshots.Compare(before, newDriver, []);
        Check("compare: a driver version change with no log entry is listed, undated",
            undated.Count == 1 && undated[0] is { Category: Parsers.Driver, NotBeforeUtc: not null } && undated[0].Title.EndsWith("driver version: from 1.0.0.0 to 2.0.0.0"));

        var mid = T0.AddDays(3);
        var logged = new Entry(mid, EntryKind.Change, Parsers.Driver, "NVIDIA graphics driver: from 1.0.0.0 to 2.0.0.0");
        Check("compare: a driver change the log already records with its versions isn't listed twice",
            Snapshots.Compare(before, newDriver, [logged]).Count == 0);

        var install = new Entry(mid, EntryKind.Change, Parsers.Driver, "Driver installed: examplegfx (ex_disp.inf)", @"for device PCI\VEN_10DE&DEV_0001; a different driver package from the install before");
        var dated = Snapshots.Compare(before, newDriver, [install]);
        Check("compare: an install entry for the same maker's card dates the version change",
            dated.Count == 1 && dated[0].TimeUtc == mid && dated[0].NotBeforeUtc is null);
        Check("compare: an install entry for another maker's card doesn't",
            Snapshots.Compare(before, newDriver, [install with { Detail = @"for device PCI\VEN_1002&DEV_0001" }])[0].NotBeforeUtc == T0);
        Check("compare: an install entry from before the earlier snapshot doesn't",
            Snapshots.Compare(before, newDriver, [install with { TimeUtc = T0.AddDays(-1) }])[0].NotBeforeUtc == T0);

        var build = Pc(T1, Set("Windows", "Build", "26100.2000"));
        var update = new Entry(mid, EntryKind.Change, Parsers.WindowsUpdate, "2025-05 Security Update (KB5000002) (26100.2000)");
        Check("compare: a new Windows build named by an update entry isn't listed twice", Snapshots.Compare(before, build, [update]).Count == 0);
        Check("compare: a new Windows build with no update entry is listed",
            Snapshots.Compare(before, build, []) is [{ Category: Snapshots.Windows, Title: "Windows build: from 26100.1000 to 26100.2000" }]);

        // The memory couldn't be read this time. That is not "all memory removed".
        var notes = new List<string>();
        var unread = Snapshots.CarryOverUnread(before, Pc(T1, i => i.Group == "Memory" ? null : i), notes);
        Check("compare: details that couldn't be read are carried over, not recorded as removed",
            Snapshots.Compare(before, unread, []).Count == 0 && notes.Count == 1 && notes[0].StartsWith("Memory"));
    }

    static void Storage()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            var may = new Entry(new DateTime(2025, 5, 31, 23, 59, 0, DateTimeKind.Utc), EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down", "Windows started again 14 min later");
            var june = new Entry(new DateTime(2025, 6, 1, 0, 1, 0, DateTimeKind.Utc), EntryKind.Change, Parsers.Driver, @"Driver installed: examplegfx (ex_disp.inf)", @"for device PCI\VEN_1111&DEV_2222; it's new");
            var between = new Entry(T1, EntryKind.Change, Snapshots.Bios, "BIOS version: from 1.00 to 1.10", null, T0);

            Check("storage: nothing to load from a folder that doesn't exist yet", store.LoadEntries().Count == 0 && store.LoadSnapshot() is null && !Directory.Exists(folder));
            Check("storage: three new entries are added", store.AddEntries([may, june, between]).Count == 3);
            Check("storage: adding them again adds nothing", store.AddEntries([may, june, between]).Count == 0);
            Check("storage: the same entry with reworded detail is still the same entry", store.AddEntries([may with { Detail = "reworded" }]).Count == 0);

            var loaded = store.LoadEntries();
            Check("storage: they load back unchanged, newest first",
                loaded.Count == 3 && loaded[0] == june && loaded[1] == may && loaded[2] == between);
            Check("storage: one file per month", File.Exists(Path.Combine(folder, "entries-2025-05.jsonl")) && File.Exists(Path.Combine(folder, "entries-2025-06.jsonl")));
            var juneFile = Path.Combine(folder, "entries-2025-06.jsonl");
            Check("storage: the files are plain readable text",
                File.ReadAllText(juneFile).Contains(@"""title"":""Driver installed: examplegfx (ex_disp.inf)""") && File.ReadAllText(juneFile).Contains("VEN_1111&DEV_2222; it's new"));

            // A line the app can't read (damaged, or written by a newer version) must survive later writes.
            File.AppendAllText(juneFile, "this line is not an entry\n");
            var later = june with { TimeUtc = june.TimeUtc.AddDays(2), Title = "Driver installed: again" };
            store.AddEntries([later]);
            Check("storage: a line it can't read is counted, kept, and doesn't stop the rest",
                store.LoadEntries().Count == 4 && store.UnreadableLines == 1 && File.ReadAllText(juneFile).Contains("this line is not an entry"));
            Check("storage: no half-written files are left behind", !Directory.EnumerateFiles(folder, "*.tmp").Any());

            store.SaveSnapshot(Pc(T0));
            var snapshot = store.LoadSnapshot();
            Check("storage: a snapshot loads back unchanged", snapshot is not null && snapshot.TakenUtc == T0 && snapshot.Items.SequenceEqual(Pc(T0).Items));
            File.WriteAllText(Path.Combine(folder, "snapshot.json"), "{ damaged");
            Check("storage: a damaged snapshot file is treated as no snapshot, not a crash", store.LoadSnapshot() is null);

            using (store.Lock())
                Check("storage: a second writer is turned away while the first is writing", Throws<IOException>(() => store.Lock(attempts: 1).Dispose()));
            using (store.Lock()) { }
            Check("storage: and let in once it has finished", true);

            // The whole snapshot routine, three times over.
            var run = new Store(Path.Combine(folder, "run"));
            var first = Collector.Save(run, Pc(T0), [may], []);
            Check("snapshot: the first one saves the log entries and compares nothing",
                first.Previous is null && first.NewFromLogs.Count == 1 && first.NewFromComparing.Count == 0);

            var second = Collector.Save(run, Pc(T1, Set("BIOS", "Version", "1.10")), [may, june], []);
            Check("snapshot: the second saves only what is new, and finds the BIOS change",
                second.NewFromLogs.Count == 1 && second.NewFromComparing is [{ Title: "BIOS version: from 1.00 to 1.10" }]);

            // The PC stopped after the entries were saved but before the snapshot was: put the old snapshot back and go again.
            run.SaveSnapshot(Pc(T0));
            var again = Collector.Save(run, Pc(T1.AddHours(1), Set("BIOS", "Version", "1.10")), [may, june], []);
            Check("snapshot: after an interrupted save, the same change isn't recorded twice",
                again.NewFromComparing.Count == 0 && run.LoadEntries().Count(e => e.Category == Snapshots.Bios) == 1);

            var third = Collector.Save(run, Pc(T1.AddDays(7), Set("BIOS", "Version", "1.10")), [may, june], []);
            Check("snapshot: with nothing changed since, nothing is added",
                third.NewFromLogs.Count == 0 && third.NewFromComparing.Count == 0 && run.LoadEntries().Count == 3);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    static void SignInEntry()
    {
        Check("sign-in: the command quotes the path and asks for a snapshot",
            SignIn.Command(@"C:\Example Folder\pclogbook.exe", null) == @"""C:\Example Folder\pclogbook.exe"" --snapshot");
        Check("sign-in: another data folder is passed on, without a trailing backslash to break the quoting",
            SignIn.Command(@"C:\Apps\pclogbook.exe", @"D:\Log Data\") == @"""C:\Apps\pclogbook.exe"" --snapshot --data ""D:\Log Data""");
    }

    // ---- Phase 3: notes, the timeline as shown, and "what changed before this?" ----------------

    static DateTime Day(int month, int day, int hour = 12) => new(2025, month, day, hour, 0, 0, DateTimeKind.Utc);

    static void NotesAndTimeline()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            var cable = new Note("n-1", Day(3, 1), "Replaced a cable", "The old one was tight.", NoteKinds.Hardware, "g-1");
            var setting = new Note("n-2", Day(3, 1), "Changed a BIOS setting", null, NoteKinds.BiosSetting, "g-1");
            var alone = new Note("n-3", Day(3, 4), "Moved the PC", "Line one.\nLine two.", NoteKinds.Other, null);
            store.SaveNotes([cable, setting, alone]);
            Check("notes: three notes save and load back unchanged", store.LoadNotes().Notes.SequenceEqual([cable, setting, alone]));

            store.SaveNotes([alone with { Title = "Moved the PC to another room" }]);
            Check("notes: an edit replaces the note, it doesn't add one",
                store.LoadNotes().Notes is { Count: 3 } edited && edited.Single(n => n.Id == "n-3").Title == "Moved the PC to another room");
            store.DeleteNote("n-3");
            Check("notes: a deleted note is gone", store.LoadNotes().Notes.Select(n => n.Id).SequenceEqual(["n-1", "n-2"]));
            var notesFile = Path.Combine(folder, "notes.jsonl");
            Check("notes: the file keeps every step; lines are only ever added",
                File.ReadAllLines(notesFile).Length == 5 && File.ReadAllText(notesFile).Contains("Moved the PC to another room"));
            File.AppendAllText(notesFile, "not a note\n");
            store.SaveNotes([alone with { Id = "n-4" }]);
            Check("notes: a line it can't read is counted and kept",
                store.LoadNotes().Notes.Count == 3 && store.UnreadableNoteLines == 1 && File.ReadAllText(notesFile).Contains("not a note"));

            // Automatic entries: a driver update that Windows logged twice, a burst of identical errors, a shutdown.
            var driver = new Entry(Day(3, 2, 10), EntryKind.Change, Parsers.Driver, "Example Audio Co. audio driver: from 5.0.0.0 to 6.0.0.0");
            var sameUpdate = new Entry(Day(3, 2, 10).AddSeconds(-40), EntryKind.Change, Parsers.WindowsUpdate, "Example Audio Co. - MEDIA - 6.0.0.0");
            var otherUpdate = new Entry(Day(3, 2, 10).AddSeconds(20), EntryKind.Change, Parsers.WindowsUpdate, "2025-03 Security Update (KB5000003) (26100.3000)");
            var shutdown = new Entry(Day(3, 3), EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down");
            // Hardware errors are stored one entry an hour, each with a count.
            var burst = new List<Entry> { new(Day(3, 3, 15), EntryKind.Problem, Parsers.HardwareErrorCorrected, "Memory error", Count: 25), new(Day(3, 3, 16).AddMinutes(5), EntryKind.Problem, Parsers.HardwareErrorCorrected, "Memory error", Count: 15) };
            store.AddEntries([driver, sameUpdate, otherUpdate, shutdown, .. burst]);

            List<Row> Build(bool hidden = false) => Timeline.Build(store.LoadEntriesWithIds(), store.LoadNotes().Notes, store.LoadNotes().Marks, hidden, TimeZoneInfo.Utc);
            var rows = Build();
            Check("timeline: 6 entries and 3 notes become 7 rows, newest first",
                rows.Count == 7 && rows.SequenceEqual(rows.OrderByDescending(r => r.TimeUtc)));
            var driverRow = rows.Single(r => r.Category == Parsers.Driver);
            Check("timeline: a driver update logged twice is one row, saying how it arrived",
                driverRow.Ids.Count == 2 && driverRow.Detail == "arrived through Windows Update" && !rows.Any(r => r.Title.Contains("MEDIA")));
            Check("timeline: an unrelated update at the same moment is left alone", rows.Any(r => r.Title.StartsWith("2025-03 Security Update")));
            var burstRow = rows.Single(r => r.Title == "Memory error");
            Check("timeline: forty identical errors over two hours of a day are one row with a count, timed at the first",
                burstRow is { Count: 40 } && burstRow.Ids.Count == 2 && burstRow.TimeUtc == Day(3, 3, 15));
            Check("timeline: notes made together know it; a note on its own doesn't",
                rows.Count(r => r is { IsNote: true, GroupSize: 2, GroupId: "g-1" }) == 2 && rows.Single(r => r.Title == "Moved the PC") is { IsNote: true, GroupSize: 1, GroupId: null });

            var shutdownRow = rows.Single(r => r.Category == Parsers.UnexpectedShutdown);
            store.SaveMarks(shutdownRow.Ids.Select(id => new Mark(id, true, "A power cut; the whole street was out.")));
            Check("timeline: a hidden entry is left out", !Build().Any(r => r.Category == Parsers.UnexpectedShutdown));
            Check("timeline: and shown, marked hidden with its attached note, when asked for",
                Build(hidden: true).Single(r => r.Category == Parsers.UnexpectedShutdown) is { Hidden: true, Attached: "A power cut; the whole street was out." });
            store.SaveMarks(shutdownRow.Ids.Select(id => new Mark(id, false, "A power cut; the whole street was out.")));
            Check("timeline: showing it again brings it back, note and all",
                Build().Single(r => r.Category == Parsers.UnexpectedShutdown) is { Hidden: false, Attached: not null });
            store.SaveMarks(burstRow.Ids.Select(id => new Mark(id, true, null)));
            Check("timeline: hiding a row with a count hides every entry behind it", !Build().Any(r => r.Title == "Memory error"));
            Check("timeline: the stored entries themselves are never changed by any of this", store.LoadEntries().Count == 6);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    static void WhatChangedBefore()
    {
        Entry Problem(DateTime t) => new(t, EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down");
        Entry Change(DateTime t, string title, DateTime? notBefore = null) => new(t, EntryKind.Change, Snapshots.Hardware, title, null, notBefore);

        // One early problem; a quiet month; then a run of four problems on 1, 3, 5 and 8 March.
        // The question is asked of the third.
        var entries = new List<Entry>
        {
            Change(Day(1, 25), "before the early problem"),
            Problem(Day(2, 1)),
            Change(Day(2, 25), "found by comparing, both times in the quiet", Day(2, 20)),
            Change(Day(2, 26), "in the quiet time"),
            Problem(Day(3, 1)),
            Change(Day(3, 2), "after the run started"),
            Change(Day(3, 2, 18), "found by comparing, straddling the start", Day(2, 27)),
            Problem(Day(3, 3)),
            Problem(Day(3, 5)),
            Change(Day(3, 6), "after the chosen problem"),
            Change(Day(3, 7), "found by comparing, noticed afterwards", Day(3, 4)),
            Change(Day(3, 9), "found by comparing, wholly afterwards", Day(3, 6)),
            Problem(Day(3, 8)),
        };
        var ids = entries.Select(e => (Store.Key(e), e)).ToList();
        var rows = Timeline.Build(ids, [], new Dictionary<string, Mark>(), false, TimeZoneInfo.Utc);
        var chosen = rows.Single(r => r.Kind == EntryKind.Problem && r.TimeUtc == Day(3, 5));

        var r = Timeline.Before(rows, chosen, lookBackDays: 14, quietDays: 7);
        Check("before: the run is found, with the problems after the chosen one counted in", r is { RunCount: 4 } && r.RunStartUtc == Day(3, 1));
        Check("before: the quiet time before the run is measured", r.QuietDays == 28);
        Timing? Of(BeforeResult result, string title) => result.Changes.Where(c => c.Change.Title == title).Select(c => (Timing?)c.Timing).FirstOrDefault();
        Check("before: a change in the quiet time is marked so", Of(r, "in the quiet time") == Timing.WhileQuiet);
        Check("before: a change after the run started is marked so", Of(r, "after the run started") == Timing.AfterStart);
        Check("before: a change found by comparing, wholly in the quiet time, is marked as in it", Of(r, "found by comparing, both times in the quiet") == Timing.WhileQuiet);
        Check("before: one whose two possible times straddle the start is marked as not known", Of(r, "found by comparing, straddling the start") == Timing.Uncertain);
        Check("before: one noticed after the problem but possibly made before it is listed, as not known", Of(r, "found by comparing, noticed afterwards") == Timing.Uncertain);
        Check("before: changes after the problem are not listed",
            Of(r, "after the chosen problem") is null && Of(r, "found by comparing, wholly afterwards") is null);
        Check("before: nor are changes from before the look-back", Of(r, "before the early problem") is null && r.Changes.Count == 5);
        Check("before: closest first", r.Changes.Select(c => c.Change.TimeUtc).SequenceEqual(r.Changes.Select(c => c.Change.TimeUtc).OrderByDescending(t => t)));

        var wide = Timeline.Before(rows, chosen, lookBackDays: 40, quietDays: 7);
        Check("before: a longer look-back reaches a change from before the earlier problem, marked so",
            Of(wide, "before the early problem") == Timing.BeforeEarlierProblem && wide.Changes.Count == 6);

        var strict = Timeline.Before(rows, chosen, lookBackDays: 14, quietDays: 2);
        Check("before: with a shorter quiet spell the same problem stands on its own",
            strict is { RunCount: 1, QuietDays: 2 } && strict.RunStartUtc == Day(3, 5));

        var hidden = rows.Select(x => x.Kind == EntryKind.Problem && x.TimeUtc < Day(3, 5) ? x with { Hidden = true } : x).ToList();
        var first = Timeline.Before(hidden, chosen, lookBackDays: 14, quietDays: 7);
        Check("before: hidden problems take no part", first is { QuietDays: null, RunCount: 2 } && first.RunStartUtc == Day(3, 5));

        // The wording: order, never cause.
        var texts = new List<string>
        {
            Wording.Run(r, TimeZoneInfo.Utc), Wording.Run(strict, TimeZoneInfo.Utc), Wording.Run(first, TimeZoneInfo.Utc),
            Wording.Summary(r, 14), Wording.Summary(strict, 14), Wording.MadeTogether(3),
        };
        texts.AddRange(Enum.GetValues<Timing>().SelectMany(t => new[] { Wording.TimingText(t, 1), Wording.TimingText(t, 4) }));
        Check("wording: the run is described", Wording.Run(r, TimeZoneInfo.Utc) == "This is one of a run of 4 problems that started on 1 March 2025. Before the run, the PC had gone 28 days without a problem.");
        Check("wording: a problem on its own, and a logbook with no earlier problem",
            Wording.Run(strict, TimeZoneInfo.Utc).StartsWith("This problem stands on its own") && Wording.Run(first, TimeZoneInfo.Utc).EndsWith("The logbook has no earlier problem."));
        Check("wording: changes made together", Wording.MadeTogether(3) == "One of 3 changes made together, so any one of them could be responsible.");
        Check("wording: nothing the app says claims a cause",
            !texts.Any(t => t.Contains("caus", StringComparison.OrdinalIgnoreCase) || t.Contains("because", StringComparison.OrdinalIgnoreCase) || t.Contains("due to", StringComparison.OrdinalIgnoreCase)));
        Check("wording: how long before",
            Wording.HowLongBefore(Day(3, 2), Day(3, 5)) == "3 days before" && Wording.HowLongBefore(Day(3, 5, 7), Day(3, 5)) == "5 hours before" && Wording.HowLongBefore(Day(3, 7), Day(3, 5)) == "noticed afterwards");
    }

    // ---- Phase 4: "what happened after this?" and stability ------------------------------------

    static List<Row> Rows(IEnumerable<Entry> entries, IEnumerable<Note>? notes = null) =>
        Timeline.Build(entries.Select(e => (Store.Key(e), e)).ToList(), notes ?? [], new Dictionary<string, Mark>(), false, TimeZoneInfo.Utc);

    static void WhatHappenedAfter()
    {
        Entry Problem(DateTime t) => new(t, EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down");
        Entry Change(DateTime t, string title, DateTime? notBefore = null) => new(t, EntryKind.Change, Snapshots.Hardware, title, null, notBefore);

        // The logbook starts on 1 January. Problems on 10, 20 and 25 February and 1 March; three
        // notes made together on 2 March; nothing after; "now" is 13 April, six weeks on.
        var now = Day(4, 13);
        var entries = new List<Entry>
        {
            Change(Day(1, 1), "the first entry"),
            Problem(Day(2, 10)), Problem(Day(2, 20)), Problem(Day(2, 25)), Problem(Day(3, 1)),
            Change(Day(3, 20), "a later update"),
        };
        var group = new[]
        {
            new Note("n-a", Day(3, 2), "Replaced a cable", null, NoteKinds.Hardware, "g-x"),
            new Note("n-b", Day(3, 2), "Cleaned the connector", null, NoteKinds.Hardware, "g-x"),
            new Note("n-c", Day(3, 2), "Changed a BIOS setting", null, NoteKinds.BiosSetting, "g-x"),
        };
        var rows = Rows(entries, group);
        var cable = rows.Single(r => r.Title == "Replaced a cable");

        var r = Analysis.After(rows, cable, now, weeks: 8);
        Check("after: problems on each side are counted, within the weeks asked for", r is { BeforeCount: 4, AfterCount: 0, UnknownCount: 0 });
        Check("after: 'before' is the full eight weeks; 'after' stops at now", r.BeforeDays == 56 && r.AfterDays == 42);
        Check("after: the other changes made together aren't counted as other changes; a later one is", r.OtherChanges == 1);
        var lines = Wording.After(r);
        Check("after: the counts are stated with a weekly rate", lines[0] == "In the 8 weeks before: 4 problems (0.5 a week). In the 6 weeks since: none.");
        Check("after: grouped changes after which the problems stopped get the grouped wording",
            lines[1] == "The problems stopped after these 3 changes, made together, so any one of them could be the fix.");
        Check("after: other changes in the same time are pointed out", lines.Any(l => l.StartsWith("1 other change was recorded in the 6 weeks since")));
        Check("after: one bar a week, eight before and eight after, with the weeks after now left uncovered",
            r.Bars.Count == 16 && r.BarsBefore == 8 && r.Bars.Take(8).Sum(b => b.Problems) == 4
            && r.Bars.Skip(8).Take(6).All(b => b.Problems == 0) && r.Bars.Skip(14).All(b => b.Problems is null));
        Check("after: a week in which something else changed is marked", r.Bars[8 + 2] is { HasChange: true, HasNote: false });

        var single = Rows(entries, [group[0] with { GroupId = null }]).Single(x => x.IsNote);
        Check("after: a change made on its own gets the plain wording",
            Wording.After(Analysis.After(Rows(entries, [group[0] with { GroupId = null }]), single, now, 8))[1] == "The problems stopped after this change.");

        var soon = Wording.After(Analysis.After(rows, cable, Day(3, 5), 8));
        Check("after: three days on, it says it is too soon", soon[1] == "It has been only 3 days; too soon to say whether anything is different.");

        // A change with trouble on both sides, and one before which the logbook holds nothing.
        var update = rows.Single(x => x.Title == "a later update");
        var mixed = Rows([.. entries, Problem(Day(4, 1))]);
        Check("after: problems on both sides are reported as just that",
            Wording.After(Analysis.After(mixed, mixed.Single(x => x.Title == "a later update"), now, 8))[1] == "Problems were recorded both before and after this change.");
        var firstEntry = rows.Single(x => x.Title == "the first entry");
        var atStart = Analysis.After(rows, firstEntry, now, 8);
        Check("after: nothing before the logbook's first entry is claimed",
            atStart.BeforeDays == 0 && atStart.Bars.Take(8).All(b => b.Problems is null) && Wording.After(atStart)[0].StartsWith("The logbook has nothing from before this change"));
        var started = Rows([Change(Day(1, 1), "the first entry"), Change(Day(2, 1), "a new driver"), Problem(Day(2, 5)), Problem(Day(2, 9))]);
        Check("after: problems that only appear after a change are reported as starting after it",
            Wording.After(Analysis.After(started, started.Single(x => x.Title == "a new driver"), now, 8))[1] == "The problems started after this change.");

        // A change found by comparing snapshots, some time between 18 and 26 February.
        var between = Rows([.. entries, Change(Day(2, 26), "memory speed", Day(2, 18))]);
        var b = Analysis.After(between, between.Single(x => x.Title == "memory speed"), now, 8);
        Check("after: problems inside an undated change's window are on neither side",
            b is { BeforeCount: 1, UnknownCount: 2, AfterCount: 1 } && Wording.After(b).Any(l => l.StartsWith("2 problems fell in the time when this change was made")));

        var hidden = rows.Select(x => x.Kind == EntryKind.Problem ? x with { Hidden = true } : x).ToList();
        Check("after: hidden problems take no part", Analysis.After(hidden, cable, now, 8) is { BeforeCount: 0, AfterCount: 0 });

        var all = new[] { lines, soon, Wording.After(b), Wording.After(atStart), Wording.After(Analysis.After(started, started.Single(x => x.Title == "a new driver"), now, 8)) }.SelectMany(x => x);
        Check("after: nothing it says claims a cause",
            !all.Any(t => t.Contains("caus", StringComparison.OrdinalIgnoreCase) || t.Contains("because", StringComparison.OrdinalIgnoreCase) || t.Contains("due to", StringComparison.OrdinalIgnoreCase)));
        _ = update;
    }

    static void StabilityView()
    {
        Entry Problem(DateTime t, string category) => new(t, EntryKind.Problem, category, "A problem");
        // 2025-03-03 is a Monday. "Now" is Wednesday 26 March.
        var now = Day(3, 26);
        var entries = new List<Entry>
        {
            new(Day(3, 3), EntryKind.Change, Parsers.Driver, "A driver change"),
            Problem(Day(3, 4), Parsers.BlueScreen),
            Problem(Day(3, 9, 23), Parsers.UnexpectedShutdown),      // Sunday night: still the first week
            Problem(Day(3, 10, 1), Parsers.UnexpectedShutdown),      // Monday morning: the second
        };
        entries.AddRange(Enumerable.Range(0, 5).Select(i => new Entry(Day(3, 12).AddMinutes(i), EntryKind.Problem, Parsers.HardwareErrorCorrected, "Memory error")));
        var rows = Rows(entries, [new Note("n-s", Day(3, 18), "Reseated the memory", null, NoteKinds.Hardware, null)]);

        var s = Analysis.Stability(rows, now, TimeZoneInfo.Utc);
        Check("stability: days since the last problem, and how much the logbook covers", s.DaysSinceLastProblem == 14 && s.DaysCovered == 23);
        Check("stability: each kind of problem has its own last time, the most recently seen first",
            s.Kinds.Select(k => k.Category).SequenceEqual([Parsers.HardwareErrorCorrected, Parsers.UnexpectedShutdown, Parsers.BlueScreen])
            && s.Kinds[0].DaysSince == 14 && s.Kinds[2].DaysSince == 22);
        Check("stability: a kind's total counts every occurrence, bursts included", s.Kinds[0].Recorded == 5 && s.Kinds[1].Recorded == 2);
        Check("stability: one bar a week from the first entry's week to this week, Monday to Sunday",
            s.Bars.Select(x => x.Label).SequenceEqual(["3 Mar", "10 Mar", "17 Mar", "24 Mar"]));
        Check("stability: problems fall in the right week, and a burst counts once in the chart",
            s.Bars.Select(x => x.Problems).SequenceEqual(new int?[] { 2, 2, 0, 0 }));
        Check("stability: weeks with a change or a note are marked",
            s.Bars[0] is { HasChange: true, HasNote: false } && s.Bars[2] is { HasChange: false, HasNote: true } && s.Bars[3] is { HasChange: false, HasNote: false });
        Check("stability: the summary line", Wording.Stability(s) == "14 days since the last problem. The logbook covers 3 weeks.");

        var quiet = Analysis.Stability(Rows([new Entry(Day(3, 3), EntryKind.Change, Parsers.Driver, "A driver change")]), now, TimeZoneInfo.Utc);
        Check("stability: a logbook with no problems says so", Wording.Stability(quiet) == "No problem has been recorded in the 3 weeks the logbook covers.");
        Check("stability: an empty logbook says so", Wording.Stability(Analysis.Stability([], now, TimeZoneInfo.Utc)) == "The logbook is empty so far.");

        var year = Enumerable.Range(0, 80).Select(i => Problem(now.AddDays(-7 * i), Parsers.BlueScreen));
        Check("stability: the chart shows at most the last 52 weeks", Analysis.Stability(Rows(year), now, TimeZoneInfo.Utc).Bars.Count == 52);
    }

    // ---- Phase 5: export ----------------------------------------------------------------------

    static void Exporting()
    {
        var utc = TimeZoneInfo.Utc;
        var now = Day(3, 20);
        var entries = new List<Entry>
        {
            new(Day(2, 1, 9), EntryKind.Change, Parsers.Driver, "Example driver: from 1.0 to 2.0", @"installed from C:\Users\Sam.Example\Downloads on EXAMPLE-PC"),
            new(Day(2, 3, 22), EntryKind.Problem, Parsers.BlueScreen, "Stop code 0x0000001A (MEMORY_MANAGEMENT)", "Windows started again 2 min later"),
            new(Day(2, 5, 8), EntryKind.Change, Snapshots.Bios, "BIOS version: from 1.00 to 1.10", null, Day(2, 4, 8)),
            new(Day(2, 20), EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down"),
            new(Day(2, 6), EntryKind.Change, Parsers.Driver, "=cmd|' /C calc'!A0, a \"quoted\" name"),
        };
        entries.AddRange(Enumerable.Range(0, 3).Select(i => new Entry(Day(2, 4).AddMinutes(i), EntryKind.Problem, Parsers.HardwareErrorCorrected, "Memory error")));
        var notes = new[]
        {
            new Note("n-1", Day(2, 2, 18), "Moved the *left* stick to slot [A2]", "First line.\nSecond line, typed on example-pc.", NoteKinds.Hardware, "g-1"),
            new Note("n-2", Day(2, 2, 18), "Changed a BIOS setting", null, NoteKinds.BiosSetting, "g-1"),
        };
        var built = Timeline.Build(entries.Select(e => (Store.Key(e), e)).ToList(), notes, new Dictionary<string, Mark>(), false, utc);
        var rows = built.Select(r => r.Title.StartsWith("Example driver") ? r with { Attached = "Sam.Example did this" } : r).ToList();
        var names = ("EXAMPLE-PC", "Sam.Example");
        var pc = new List<StateItem> { new("BIOS", "Version", "1.10"), new("Disks", "Disk 1", "Example SSD 1 TB") };
        var feb = new ExportOptions(new DateTime(2025, 2, 1), new DateTime(2025, 2, 10), ExportFormat.Markdown);

        var md = Export.Build(rows, pc, feb, utc, now, names);
        Check("export: only the days asked for, both ends included", md.Contains("Example driver") && !md.Contains("stopped without shutting down") && md.Contains("### Saturday 1 February 2025"));
        Check("export: oldest first", md.IndexOf("Example driver", StringComparison.Ordinal) < md.IndexOf("MEMORY", StringComparison.Ordinal));
        Check("export: the heading and the counts", md.StartsWith("# PC logbook: 1 February 2025 to 10 February 2025") && md.Contains("2 problems, 3 changes noticed by the app, 2 notes written by hand."));
        Check("export: the PC's name and the user's name are replaced, whatever the case, in details and notes",
            !md.Contains("EXAMPLE-PC", StringComparison.OrdinalIgnoreCase) && !md.Contains("Sam.Example", StringComparison.OrdinalIgnoreCase)
            && md.Contains(Export.PcNamePlaceholder.Replace("[", "\\[").Replace("]", "\\]")) && md.Contains("\\[user name\\]"));
        var underscore = rows.Select(r => r.IsNote ? r with { Detail = "typed by sam_example" } : r).ToList();
        Check("export: a name with a Markdown character in it is still replaced",
            Export.Build(underscore, pc, feb, utc, now, ("EXAMPLE-PC", "sam_example")) is var u
            && !u.Contains("sam_example", StringComparison.OrdinalIgnoreCase) && !u.Contains(@"sam\_example", StringComparison.OrdinalIgnoreCase)
            && u.Contains(@"typed by \[user name\]"));
        Check("export: a short name is left alone, so ordinary words survive", Export.Scrub("a pc and a PC", "PC", "al") == "a pc and a PC");
        Check("export: Markdown characters in recorded text are escaped", md.Contains(@"Moved the \*left\* stick to slot \[A2\]"));
        Check("export: a note's line break doesn't break the list", md.Contains("First line. Second line"));
        Check("export: a burst shows once with its count", md.Contains("Memory error (x3)") && md.Split("Memory error").Length == 2);
        Check("export: grouped notes and undated changes say so", md.Contains("one of 2 changes made together") && md.Contains("it happened some time after 2025-02-04 08:00"));
        Check("export: the PC's details are included, and can be left out",
            md.Contains("## The PC") && md.Contains("- **BIOS:** Version 1.10") && !Export.Build(rows, pc, feb with { PcDetails = false }, utc, now, names).Contains("## The PC"));
        Check("export: it says it shows order, and nothing claims a cause",
            md.Contains("It doesn't say what caused what.") && !md.Replace("It doesn't say what caused what.", "").Contains("caus", StringComparison.OrdinalIgnoreCase));

        var onlyProblems = Export.Build(rows, pc, feb with { Changes = false, Notes = false }, utc, now, names);
        Check("export: kinds can be left out", onlyProblems.Contains("MEMORY") && !onlyProblems.Contains("Example driver") && !onlyProblems.Contains("Moved the"));
        var hidden = rows.Select(r => r.Kind == EntryKind.Problem ? r with { Hidden = true } : r).ToList();
        Check("export: hidden entries are left out", !Export.Build(hidden, pc, feb, utc, now, names).Contains("MEMORY"));
        Check("export: an empty stretch says so",
            Export.Build(rows, null, feb with { From = new DateTime(2025, 1, 1), To = new DateTime(2025, 1, 2) }, utc, now, names).Contains("Nothing was recorded in this time."));

        var csv = Export.Build(rows, pc, feb with { Format = ExportFormat.Csv }, utc, now, names);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Check("export: CSV has a heading line and one line per entry", lines.Length == 8 && lines[0] == "Date,Time,Kind,Category,What,More,Times that day,Made together (group)");
        Check("export: CSV cells with commas or quotes are quoted", csv.Contains("\"'=cmd|' /C calc'!A0, a \"\"quoted\"\" name\""));
        Check("export: CSV text that a spreadsheet would run as a formula is defused", !lines.Any(l => l.Split(',').Any(c => c.StartsWith('=') || c.StartsWith("\"="))));
        Check("export: CSV keeps the count and the group in their own columns",
            lines.Any(l => l.StartsWith("2025-02-04,12:00,Problem,") && l.EndsWith(",3,")) && lines.Count(l => l.EndsWith(",1,1")) == 2);
        Check("export: CSV is scrubbed too", !csv.Contains("EXAMPLE-PC", StringComparison.OrdinalIgnoreCase) && !csv.Contains("Sam.Example", StringComparison.OrdinalIgnoreCase));

        // The made-up PC, start to finish: nothing that looks like a serial or a name gets out.
        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            Demo.Fill(store);
            var (n, m) = store.LoadNotes();
            var demo = Timeline.Build(store.LoadEntriesWithIds(), n, m, false, TimeZoneInfo.Local);
            var all = new ExportOptions(new DateTime(2025, 1, 1), new DateTime(2025, 3, 20), ExportFormat.Markdown);
            var text = Export.Build(demo, store.LoadSnapshot()?.Items, all, TimeZoneInfo.Local, Demo.NowUtc, Export.NamesHere());
            Check("export: the made-up PC exports whole, with its details", text.Contains("## The PC") && text.Contains("Example CPU 8-Core") && text.Contains("Reseated both memory sticks"));
            Check("export: no serial numbers in it", !text.Contains("serial", StringComparison.OrdinalIgnoreCase));
            var path = Path.Combine(folder, "out.csv");
            Export.Save(path, Export.Build(demo, null, all with { Format = ExportFormat.Csv }, TimeZoneInfo.Local, Demo.NowUtc, Export.NamesHere()), ExportFormat.Csv);
            var bytes = File.ReadAllBytes(path);
            Check("export: a saved CSV starts with the mark spreadsheets need for accented letters", bytes is [0xEF, 0xBB, 0xBF, ..]);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    // ---- Fixes from the code review ------------------------------------------------------------

    static RawEvent Event(string provider, int id, int level, DateTime timeUtc, params (string Name, string Value)[] fields) => new()
    {
        Provider = provider, Id = id, Level = level, TimeUtc = timeUtc,
        Named = fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.OrdinalIgnoreCase),
        Data = fields.Select(f => f.Value).ToList(),
        Binary = [],
    };

    static void ReviewFixes()
    {
        // A flood of corrected errors: 600 reports over two hours from one device, one from another.
        const string whea = "Microsoft-Windows-WHEA-Logger";
        var start = new DateTime(2025, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var flood = Enumerable.Range(0, 600).Select(i => Event(whea, 17, 3, start.AddSeconds(5 + i * 12), ("PrimaryDeviceName", @"PCI\VEN_1111&DEV_2222"))).ToList();
        flood.Add(Event(whea, 17, 3, start.AddMinutes(30), ("PrimaryDeviceName", @"PCI\VEN_1111&DEV_3333")));
        var errors = Parsers.HardwareErrors(flood).OrderBy(e => e.TimeUtc).ThenBy(e => e.Detail).ToList();
        Check("flood: 601 error reports become one entry an hour for each device, with counts",
            errors.Count == 3 && errors.Sum(e => e.Count) == 601 && errors.Count(e => e.Detail!.Contains("DEV_3333")) == 1
            && errors[0] is { Count: 300 } && errors[0].TimeUtc == start.AddSeconds(5));

        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            var early = Parsers.HardwareErrors(flood.Take(100));            // a snapshot taken part-way through the first hour
            Check("flood: the first snapshot stores one entry", store.AddEntries(early).Count == 1 && store.LoadEntries().Single().Count == 100);
            Check("flood: later reports in the same hour raise its count; it isn't stored as a new entry",
                store.AddEntries(Parsers.HardwareErrors(flood)).Count == 2 && store.LoadEntries().Count == 3
                && store.LoadEntries().OrderBy(e => e.TimeUtc).First().Count == 300);
            Check("flood: a count never goes down, as when old reports have left Windows' log",
                store.AddEntries(early).Count == 0 && store.LoadEntries().OrderBy(e => e.TimeUtc).First().Count == 300);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }

        // Old events leaving Windows' logs must not make an entry look new.
        var config = Sample("drivers.xml");
        string AudioKey(IEnumerable<RawEvent> events) => Store.Key(Parsers.DriverChanges(events).Single(e => e.Title.Contains("audio")));
        var withoutOne = config.Where(e => !(e.Get("DeviceInstanceId") == @"HDAUDIO\FUNC_01\0003" && e.TimeUtc.Month == 6)).ToList();
        Check("rollover: a driver change is the same entry when fewer of its devices are still in the log",
            Parsers.DriverChanges(withoutOne).Single(e => e.Title.Contains("audio")).Detail == "2 devices use this driver" && AudioKey(withoutOne) == AudioKey(config));
        var shortLog = new[] { Event("Microsoft-Windows-Kernel-PnP", 400, 4, new DateTime(2025, 4, 11, 0, 0, 0, DateTimeKind.Utc), ("DeviceInstanceId", @"ACPI\EXMP0001\0"), ("DriverVersion", "1.0")) };
        var afterRollover = Parsers.DriverInstalls(Sample("driver-installs.xml"), shortLog);
        Check("rollover: installs from before the device configuration log begins are left alone, not listed late",
            afterRollover.Count == 1 && afterRollover[0].TimeUtc > shortLog[0].TimeUtc && afterRollover[0].Detail?.Contains("a reinstall") == true);

        // Only a maker and model may be taken from a device ID.
        Check("device IDs: a Bluetooth device's address is never kept",
            Parsers.HardwareId(@"BTHENUM\Dev_AABBCCDDEEFF\8&1234abcd&0&BluetoothDevice_AABBCCDDEEFF") == "BTHENUM (no make or model given)");
        Check("device IDs: make and model are kept for PCI, USB and audio devices",
            Parsers.HardwareId(@"PCI\VEN_1111&DEV_2222&SUBSYS_33334444&REV_A1\ABCDEF0123456789") == @"PCI\VEN_1111&DEV_2222"
            && Parsers.HardwareId(@"USB\VID_AAAA&PID_BBBB\SERIAL0001") == @"USB\VID_AAAA&PID_BBBB"
            && Parsers.HardwareId(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_11112222\5&1&0&0001") == @"HDAUDIO\VEN_10EC&DEV_0897");
        Check("device IDs: an ID in no known form gives nothing away", Parsers.HardwareId(@"odd id with spaces\AABBCCDDEEFF") == "unknown (no make or model given)");

        // A blue screen whose report Windows wrote twenty minutes after the restart is still one problem.
        var late = RawEvent.ParseMany(SampleText("bluescreen.xml").Replace("2025-09-03T19:02:40", "2025-09-03T19:22:40"));
        var lateEntries = Parsers.ShutdownsAndBlueScreens(late);
        Check("blue screen: a report written long after the restart still belongs to it",
            lateEntries.Count == 1 && lateEntries[0].Category == Parsers.BlueScreen && lateEntries[0].Detail?.Contains("parameters") == true);
        var twoCrashes = late.Concat(RawEvent.ParseMany(SampleText("bluescreen.xml").Replace("2025-09-03", "2025-09-04"))).ToList();
        Check("blue screen: two crashes with a report each stay two problems", Parsers.ShutdownsAndBlueScreens(twoCrashes).Count == 2);

        // What comes and goes isn't the PC's hardware.
        Check("disks: USB, card and virtual disks are left out; SATA and NVMe are kept",
            new[] { 7, 12, 13, 14, 15 }.All(StateReader.ComesAndGoes) && !new[] { 3, 8, 10, 11, 17 }.Any(StateReader.ComesAndGoes));
        Check("graphics: software and USB display adapters are left out; cards in the PC are kept",
            new[] { "ROOT", "SWD", "usb" }.All(StateReader.IsPassingAdapter) && !new[] { "PCI", "ACPI" }.Any(StateReader.IsPassingAdapter));

        // A path that is shown or printed doesn't give the Windows user name.
        const string local = @"C:\Users\sam.example\AppData\Local", roaming = @"C:\Users\sam.example\AppData\Roaming", profile = @"C:\Users\sam.example";
        Check("shown paths: the data folder is shown without the user name",
            Store.Shown(local + @"\PcLogbook", local, roaming, profile) == @"%LOCALAPPDATA%\PcLogbook");
        Check("shown paths: so is a path inside an error message, whatever its capitals",
            Store.Shown(@"Access to the path 'c:\users\SAM.EXAMPLE\Documents\out.md' is denied.", local, roaming, profile) == @"Access to the path '%USERPROFILE%\Documents\out.md' is denied.");
        Check("shown paths: a path elsewhere is left as it is, and so is everything when the folders aren't known",
            Store.Shown(@"D:\Logbook", local, roaming, profile) == @"D:\Logbook" && Store.Shown(@"C:\Users\sam.example\x", "", "", "") == @"C:\Users\sam.example\x");
        Check("shown paths: this PC's own data folder is shown without its user name",
            Store.Shown(Store.DefaultFolder) == @"%LOCALAPPDATA%\PcLogbook");

        // The window's status line says when something couldn't be read.
        var snapshot = new Snapshot(start, []);
        var result = new SnapshotResult(snapshot, snapshot, [], [], ["System log: access was denied"]);
        Check("status: a read that failed is said, not passed over",
            Program.DescribeWithNotes(result).Contains("Not everything could be read: System log: access was denied")
            && Program.DescribeWithNotes(result with { Notes = [] }) == Program.Describe(result));
    }

    static void BadInput()
    {
        Check("bad input: text that isn't XML is refused, not half-read", Throws<XmlException>(() => RawEvent.Parse("not xml")));
        Check("bad input: XML that isn't an event is refused", Throws<FormatException>(() => RawEvent.Parse("<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'/>")));

        // A 6008 entry whose binary data is too short to hold the stop time.
        var xml = SampleText("shutdown.xml").Replace(
            "E907070001000E001500060017005101E907070001000E0014000600170051013C0000003C000000000000000000000000000000000000000100000000000000",
            "E907");
        var entries = Parsers.ShutdownsAndBlueScreens(RawEvent.ParseMany(xml));
        Check("bad input: a 6008 entry without a stop time still gives one problem, dated at the restart",
            entries.Count == 1 && entries[0].TimeUtc == new DateTime(2025, 7, 14, 20, 20, 23, DateTimeKind.Utc).AddTicks(9234592));
    }

    /// <summary>Every sample carries a PC name and user IDs. None may reach an entry.</summary>
    static void NothingPersonal()
    {
        var system = new List<RawEvent>();
        foreach (var name in new[] { "shutdown.xml", "shutdown-alone.xml", "bluescreen.xml", "hardware-errors.xml", "updates.xml", "driver-installs.xml" })
            system.AddRange(Sample(name));
        var entries = Parsers.All(system, Sample("drivers.xml"));
        var text = string.Join("\n", entries.Select(e => $"{e.Category}|{e.Title}|{e.Detail}"));
        Check("nothing personal: all samples together give entries", entries.Count >= 10);
        Check("nothing personal: no PC name in any entry", !text.Contains("EXAMPLE-PC", StringComparison.OrdinalIgnoreCase));
        Check("nothing personal: no user ID in any entry", !text.Contains("S-1-5"));
        Check("nothing personal: no file path in any entry", !text.Contains(@"C:\") && !text.Contains("SystemRoot"));
        Check("nothing personal: no serial-derived device ID in any entry", !text.Contains("ABCDEF0123456789"));
        Check("nothing personal: the memory serial number isn't read", !Smbios.ParseMemory(
            StickStructure(1, 16384, 0, 6000, 3600, "DIMM A1", "EX-16G-6000")).Any(s => $"{s}".Contains("SERIAL")));
    }

    // ---- Plumbing -----------------------------------------------------------------------------

    static List<RawEvent> Sample(string name) => RawEvent.ParseMany(SampleText(name));

    static string SampleText(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("samples/" + name)
                           ?? throw new InvalidOperationException($"Sample {name} is missing from the exe.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    static void Check(string what, bool ok)
    {
        if (ok) passed++; else failed++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
    }
}
