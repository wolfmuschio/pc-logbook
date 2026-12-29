using System.Text;

namespace PcLogbook;

// The checks for reading gamestats session files. Every file here is made up, and most are
// wrong, broken or hostile on purpose: the reader has to cope with all of them.
static partial class SelfTest
{
    static readonly DateTime ReadingsNow = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime SessionStart = new(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);
    const string GoodHeader = """{"type":"start","version":1,"key":"c:\\users\\someone\\games\\example\\example.exe","name":"Example Game","exe":"C:\\Users\\Someone\\Games\\Example\\example.exe","start":"2026-12-20T20:00:00+00:00"}""";

    static string At(int second, string offset = "+00:00") => SessionStart.AddSeconds(second).ToString("yyyy-MM-ddTHH:mm:ss") + offset;
    static string Line(int second, string rest = "\"gpu\":90,\"temp\":70,\"pw\":300,\"clk\":2700,\"vram\":8000,\"cpu\":30,\"ram\":20000,\"g3d\":88,\"fps\":120") =>
        $"{{\"t\":\"{At(second)}\",{rest}}}";
    static IEnumerable<string> Lines(int count) => Enumerable.Range(0, count).Select(i => Line(i));

    static SessionFile ReadSession(IEnumerable<string> lines, bool endLastLine = true, params DateTime[] moments) =>
        ReadBytes(Encoding.UTF8.GetBytes(string.Join("\n", lines) + (endLastLine ? "\n" : "")), moments);

    static SessionFile ReadBytes(byte[] bytes, params DateTime[] moments)
    {
        using var stream = new MemoryStream(bytes);
        return SessionReader.Read(stream, moments, ReadingsNow);
    }

    static void Readings()
    {
        ReadingASession();
        WrongAndBrokenFiles();
        UnbelievableContent();
        GameNames();
        FolderChecks();
        Importing();
    }

    static void ReadingASession()
    {
        var gpu = ReadingField.Index("gpu");
        var temp = ReadingField.Index("temp");
        var reset = SessionStart.AddSeconds(300);
        var s = ReadSession([GoodHeader, .. Lines(700)], true, reset);
        Check("readings: a session file is read", s.Outcome == FileOutcome.Read && s.Version == 1 && s.StartUtc == SessionStart && s.Readings == 700);
        Check("readings: its length is the gaps between readings added up", s.Seconds == 699 && s.EndUtc == SessionStart.AddSeconds(699));
        Check("readings: averages and maximums", s.Average[gpu] == 90 && s.Maximum[temp] == 70);
        Check("readings: the last ten minutes are kept, not the whole session", s.Tail.Count == 601 && s.Tail[0].TimeUtc == SessionStart.AddSeconds(99));
        Check("readings: the ten minutes before a moment inside the session are kept", s.Before.TryGetValue(reset, out var before) && before.Count == 301 && before[^1].TimeUtc == reset);
        Check("readings: a moment outside the session gets nothing", ReadSession([GoodHeader, .. Lines(700)], true, SessionStart.AddHours(5)).Before.Count == 0);
        Check("readings: the game's name is read from the header", s.Name == "Example Game");

        var again = ReadSession([GoodHeader, .. Lines(700)]);
        Check("readings: the same file always has the same fingerprint and size", again.Sha256 == s.Sha256 && s.Sha256.Length == 64 && s.Bytes == again.Bytes && s.Bytes > 0);
        Check("readings: a changed file has a different fingerprint", ReadSession([GoodHeader, .. Lines(701)]).Sha256 != s.Sha256);

        var withMark = ReadBytes([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(string.Join("\r\n", [GoodHeader, .. Lines(5)]) + "\r\n")]);
        Check("readings: a byte order mark and Windows line ends are accepted", withMark.Outcome == FileOutcome.Read && withMark.Readings == 5);

        // The clocks go back an hour: local times repeat, but each line says its offset, so the order is still clear.
        var clocks = ReadSession([GoodHeader.Replace("20:00:00+00:00", "21:00:00+01:00"),
            "{\"t\":\"2026-12-20T21:00:01+01:00\",\"gpu\":50}", "{\"t\":\"2026-12-20T21:00:02+01:00\",\"gpu\":50}", "{\"t\":\"2026-12-20T20:00:03+00:00\",\"gpu\":50}"]);
        Check("readings: times are turned into UTC by their own offsets, so a clock change loses nothing",
            clocks.Readings == 3 && clocks.StartUtc == SessionStart && clocks.EndUtc == SessionStart.AddSeconds(3) && clocks.LineIssues.Count == 0);
    }

    static void WrongAndBrokenFiles()
    {
        Check("readings: a header with no version is refused", ReadSession([GoodHeader.Replace("\"version\":1,", ""), .. Lines(10)]).Outcome == FileOutcome.NoVersion);
        Check("readings: an unknown version is refused", ReadSession([GoodHeader.Replace("\"version\":1", "\"version\":2"), .. Lines(10)]).Outcome == FileOutcome.UnknownVersion);
        Check("readings: a version that isn't a whole number is refused",
            ReadSession([GoodHeader.Replace("\"version\":1", "\"version\":\"1\""), .. Lines(10)]).Outcome == FileOutcome.UnknownVersion
            && ReadSession([GoodHeader.Replace("\"version\":1", "\"version\":1.5"), .. Lines(10)]).Outcome == FileOutcome.UnknownVersion);
        Check("readings: other JSON is not a session", ReadSession(["{\"hello\":1}", .. Lines(10)]).Outcome == FileOutcome.NotASession
            && ReadSession(["[1,2,3]"]).Outcome == FileOutcome.NotASession && ReadSession(["{\"type\":\"start\",\"version\":1}"]).Outcome == FileOutcome.NotASession);
        Check("readings: an empty file is not a session", ReadBytes([]).Outcome == FileOutcome.NotASession);
        var random = new byte[20000];
        new Random(7).NextBytes(random);
        Check("readings: a file of random bytes is not a session", ReadBytes(random).Outcome == FileOutcome.NotASession);
        Check("readings: a header given twice over (the same field repeated) is not a session",
            ReadSession([GoodHeader.Replace("\"version\":1,", "\"version\":1,\"version\":1,"), .. Lines(10)]).Outcome == FileOutcome.NotASession);
        Check("readings: a header longer than a header can be is not a session",
            ReadSession([GoodHeader.Replace("Example Game", new string('x', SessionReader.MaxLineBytes)), .. Lines(10)]).Outcome == FileOutcome.NotASession);

        // The monitor may be half-way through a line. Cut the last line at every possible point.
        var whole = Encoding.UTF8.GetBytes(string.Join("\n", [GoodHeader, .. Lines(4)]) + "\n");
        var lastLine = Encoding.UTF8.GetByteCount(Line(3)) + 1;
        var allCuts = true;
        for (var cut = 1; cut < lastLine; cut++)
        {
            var part = ReadBytes(whole[..^cut]);
            allCuts &= part.Outcome == FileOutcome.Read && part.Readings == 3 && !part.LastLineComplete && part.LineIssues.Count == 0;
        }
        Check("readings: a last line cut off anywhere is left for next time, not counted as an error", allCuts);
        Check("readings: a file that ends cleanly says so", ReadBytes(whole).LastLineComplete);

        var huge = ReadSession([GoodHeader, .. Lines(5), "{\"t\":\"" + At(5) + "\",\"junk\":\"" + new string('a', 3_000_000) + "\"}", Line(6), Line(7)]);
        Check("readings: a line of several megabytes is skipped and the rest is read", huge.Outcome == FileOutcome.Read && huge.Readings == 7 && huge.LineIssues.Values.Sum() == 1);

        var nested = ReadSession([GoodHeader, .. Lines(5), "{\"t\":\"" + At(5) + "\",\"gpu\":{\"a\":{\"b\":1}}}", new string('[', 2000) + new string(']', 2000), Line(6)]);
        Check("readings: nested or deeply nested JSON costs only its own line", nested.Outcome == FileOutcome.Read && nested.Readings == 6 && nested.LineIssues.Values.Sum() == 2);

        var mostlyBad = ReadSession([GoodHeader, .. Lines(3), "nonsense", "more nonsense", "{}", "{\"t\":5}"]);
        Check("readings: a file where more than half the lines fail is dropped whole", mostlyBad.Outcome == FileOutcome.MostlyUnreadable);
        Check("readings: a header and one reading are too few to be a session", ReadSession([GoodHeader, Line(0)]).Outcome == FileOutcome.TooFewReadings);
    }

    static void UnbelievableContent()
    {
        var gpu = ReadingField.Index("gpu");
        var temp = ReadingField.Index("temp");
        SessionFile With(params string[] odd) => ReadSession([GoodHeader, .. Lines(6), .. odd, Line(20), Line(21)]);

        var text = With("{\"t\":\"" + At(6) + "\",\"gpu\":\"90\"}", "{\"t\":\"" + At(7) + "\",\"temp\":true}");
        Check("readings: a reading given as text or true/false makes its line fail", text.Readings == 8 && text.LineIssues.Values.Sum() == 2);

        var wild = With("{\"t\":\"" + At(6) + "\",\"gpu\":-5,\"temp\":71}", "{\"t\":\"" + At(7) + "\",\"gpu\":91,\"temp\":9000}", "{\"t\":\"" + At(8) + "\",\"gpu\":1e999,\"temp\":72}");
        Check("readings: a negative, huge or infinite reading is dropped and the rest of its line kept",
            wild.Readings == 11 && wild.Maximum[gpu] == 91 && wild.Maximum[temp] == 72 && wild.LineIssues.Values.Sum() == 3);
        Check("readings: a missing or null reading is simply missing", With("{\"t\":\"" + At(6) + "\",\"gpu\":null}").LineIssues.Count == 0);
        Check("readings: a reading given twice makes its line fail", With("{\"t\":\"" + At(6) + "\",\"gpu\":1,\"gpu\":99}").Readings == 8);

        Check("readings: a time without an offset is skipped, not guessed at", With("{\"t\":\"2026-12-20T20:00:06\",\"gpu\":90}").Readings == 8);
        Check("readings: a time in the future is skipped", With("{\"t\":\"2026-12-22T20:00:06+00:00\",\"gpu\":90}").Readings == 8);
        Check("readings: a time in 1970 is skipped", With("{\"t\":\"1970-01-01T00:00:06+00:00\",\"gpu\":90}").Readings == 8);
        Check("readings: a time that isn't one, or no time at all, is skipped", With("{\"t\":\"yesterday\",\"gpu\":90}", "{\"gpu\":90}", "{\"t\":12345}").Readings == 8);
        Check("readings: a line earlier than the one before it is skipped", With("{\"t\":\"2026-12-20T19:00:00+00:00\",\"gpu\":90}").Readings == 8);
        Check("readings: a header whose start is in the future is not a session",
            ReadSession([GoodHeader.Replace("2026-12-20T20:00:00+00:00", "2027-06-01T20:00:00+00:00"), .. Lines(5)]).Outcome == FileOutcome.NotASession);

        // Thousands of readings stamped with the same second can't swell a window without limit.
        var flood = ReadSession([GoodHeader, .. Enumerable.Repeat(Line(1), 5000)]);
        Check("readings: a flood of readings in one second can't make a window grow without limit", flood.Tail.Count <= SessionReader.MaxWindowReadings);
    }

    static void GameNames()
    {
        Check("names: line breaks and tabs become spaces", SessionReader.CleanName("Example\r\n\tGame") == "Example Game");
        Check("names: marks that reverse or hide text are removed", SessionReader.CleanName("Exam\u202Eple\u200B Game\u2066") == "Exam ple Game");
        Check("names: control characters are removed", SessionReader.CleanName("Example\0\u0007\u001b[31m Game") == "Example [31m Game");
        Check("names: a long name is cut short", SessionReader.CleanName(new string('n', 500))!.Length == SessionReader.MaxNameLength);
        Check("names: cutting never splits a character in two", !char.IsHighSurrogate(SessionReader.CleanName(new string('n', 79) + "\U0001F600")![^1]));
        Check("names: a name of nothing visible is no name", SessionReader.CleanName(" \u200B\n ") is null && SessionReader.CleanName(null) is null);
        Check("names: half a character from broken text is removed", SessionReader.CleanName("Exa\uD800mple") == "Exa mple");
        var hostile = ReadSession([GoodHeader.Replace("Example Game", "=cmd|' /c calc'!A1 <b>[x](http://example.invalid)</b>\\nline two"), .. Lines(5)]);
        Check("names: a name made to look like a formula, HTML or a link is kept as plain text on one line",
            hostile.Name == "=cmd|' /c calc'!A1 <b>[x](http://example.invalid)</b> line two");
    }

    static void FolderChecks()
    {
        // A made-up PC: C: is built in, R: is a USB disk, N: is a network drive.
        var folders = new Dictionary<string, FileAttributes>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Apps"] = FileAttributes.Directory, [@"C:\Apps\gamestats"] = FileAttributes.Directory,
            [@"C:\Apps\gamestats\data"] = FileAttributes.Directory, [@"C:\Apps\gamestats\data\sessions"] = FileAttributes.Directory,
            [@"C:\Linked"] = FileAttributes.Directory | FileAttributes.ReparsePoint, [@"C:\Linked\data"] = FileAttributes.Directory, [@"C:\Linked\data\sessions"] = FileAttributes.Directory,
            [@"C:\Cloud"] = FileAttributes.Directory, [@"C:\Cloud\data"] = FileAttributes.Directory | (FileAttributes)0x00400000, [@"C:\Cloud\data\sessions"] = FileAttributes.Directory,
            [@"C:\Other"] = FileAttributes.Directory, [@"C:\Other\data"] = FileAttributes.Directory, [@"C:\Other\data\sessions"] = FileAttributes.Directory | FileAttributes.ReparsePoint,
            [@"C:\Empty"] = FileAttributes.Directory, [@"C:\Empty\sessions.txt"] = FileAttributes.Normal,
            [@"R:\data"] = FileAttributes.Directory, [@"R:\data\sessions"] = FileAttributes.Directory,
            [@"N:\data"] = FileAttributes.Directory, [@"N:\data\sessions"] = FileAttributes.Directory,
        };
        var probe = new ReadingsFolder.Probe(
            root => root.ToUpperInvariant() switch { @"C:\" => DriveType.Fixed, @"R:\" => DriveType.Removable, @"N:\" => DriveType.Network, _ => null },
            path => folders.TryGetValue(path.TrimEnd('\\'), out var a) ? a : null);
        bool Refused(string folder, string saying = "") => ReadingsFolder.Problem(folder, probe) is { } why && why.Contains(saying);

        Check("folder: an ordinary folder on a built-in drive is accepted", ReadingsFolder.Problem(@"C:\Apps\gamestats\data", probe) is null && ReadingsFolder.Problem(@"c:\apps\gamestats\data\", probe) is null);
        Check("folder: a network path is refused", Refused(@"\\server\share\data", "Network") && Refused(@"\\192.0.2.1\c$\data", "Network"));
        Check("folder: a device path is refused", Refused(@"\\?\C:\Apps\gamestats\data") && Refused(@"\\.\C:\Apps\gamestats\data") && Refused(@"\\?\UNC\server\share"));
        Check("folder: a mapped network drive is refused", Refused(@"N:\data", "Network drives"));
        Check("folder: a removable drive is refused", Refused(@"R:\data", "removable"));
        Check("folder: a drive that isn't there is refused", Refused(@"Q:\data"));
        Check("folder: a relative path, or one with \"..\" in it, is refused", Refused("data") && Refused(@"C:data") && Refused(@"C:\Apps\..\Apps\gamestats\data", "in full"));
        Check("folder: a path with a second colon (a hidden stream) is refused", Refused(@"C:\Apps\gamestats\data:stream"));
        Check("folder: a web address is refused", Refused("https://example.invalid/data") && Refused("file://server/share"));
        Check("folder: a folder reached through a link is refused", Refused(@"C:\Linked\data", "link"));
        Check("folder: a folder kept in the cloud is refused", Refused(@"C:\Cloud\data", "cloud"));
        Check("folder: a sessions folder that is a link is refused", Refused(@"C:\Other\data", "link"));
        Check("folder: a folder that doesn't exist is refused", Refused(@"C:\Nowhere\data", "doesn't exist"));
        Check("folder: a folder without sessions inside says what was expected", Refused(@"C:\Empty", "no \"sessions\" folder") && Refused(@"C:\Apps\gamestats", "\"data\" folder"));
        Check("folder: choosing the sessions folder itself says so", Refused(@"C:\Apps\gamestats\data\sessions", "the folder that holds it"));
        Check("folder: no folder, or a path far too long, is refused", Refused("") && Refused(null!) && Refused(@"C:\" + new string('a', 300)));
    }

    static void Importing()
    {
        var root = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        // The temporary folder stands in for a built-in drive, wherever the tests happen to run.
        var probe = new ReadingsFolder.Probe(_ => DriveType.Fixed, path => Directory.Exists(path) ? FileAttributes.Directory : null);
        try
        {
            var data = Path.Combine(root, "gamestats", "data");
            var sessions = Path.Combine(data, "sessions");
            Directory.CreateDirectory(sessions);
            var written = ReadingsNow.AddHours(-2);
            string Put(string name, string content, DateTime? writtenUtc = null)
            {
                var path = Path.Combine(sessions, name);
                File.WriteAllText(path, content, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(path, writtenUtc ?? written);
                return path;
            }
            string Session(string header, int count) => string.Join("\n", [header, .. Lines(count)]) + "\n";

            var store = new Store(Path.Combine(root, "logbook"));
            var readings = new ReadingsStore(store);
            var reset = new Entry(SessionStart.AddSeconds(300), EntryKind.Problem, Parsers.GraphicsReset, "The graphics driver stopped responding and was restarted");
            var stop = new Entry(SessionStart.AddSeconds(699 + 120), EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down");
            var unrelated = new Entry(SessionStart.AddDays(-3), EntryKind.Problem, Parsers.UnexpectedShutdown, "The PC stopped without shutting down");
            store.AddEntries([reset, stop, unrelated]);
            ImportReport Run(bool save, bool names = false) => ReadingsImport.Run(store, data, save, names, ReadingsNow, probe);

            Check("import: settings start with everything off", readings.LoadSettings() is { On: false, ImportNames: false, ExportNames: false, Folder: null });
            Check("import: an empty sessions folder is not a gamestats folder to use", Run(false) is { Readable: 0, Problem: null } empty && empty.Lines()[0].Contains("doesn't look like"));

            var good = Put("20261220-200000-ExampleGame.jsonl", Session(GoodHeader, 700));
            var look = Run(save: false);
            Check("import: a look reports what it found and stores nothing",
                look is { Added: 1, Already: 0, WindowsAdded: 2, Stored: false } && readings.LoadSessions().Count == 0 && !Directory.EnumerateFiles(store.Folder, "readings-*").Any());
            Check("import: the report gives the dates and says nothing was stored", look.Lines()[0].Contains("20 December 2026") && look.Lines()[1].Contains("Nothing was stored"));

            var first = Run(save: true);
            var stored = readings.LoadSessions();
            var windows = readings.LoadWindows();
            Check("import: a session's summary is stored", first is { Added: 1, Stored: true } && stored is [{ Readings: 700, Seconds: 699 } only] && only.StartUtc == SessionStart
                && only.Average[ReadingField.Index("fps")] == 120 && only.ImportedUtc == ReadingsNow);
            Check("import: the ten minutes before a problem during the session are stored",
                windows.Single(w => w.ProblemId == Store.Key(reset)) is { Readings.Count: 301 } w1 && w1.Readings[^1].TimeUtc == reset.TimeUtc && w1.Readings[0][ReadingField.Index("temp")] == 70);
            Check("import: the last ten minutes before the PC stopped are stored", windows.Single(w => w.ProblemId == Store.Key(stop)).Readings.Count == 601);
            Check("import: a problem days away from any session gets nothing", windows.Count == 2);
            var kept = string.Concat(Directory.EnumerateFiles(store.Folder).Select(File.ReadAllText));
            Check("import: with names off, the game's name is not stored anywhere", !kept.Contains("Example", StringComparison.OrdinalIgnoreCase) && stored[0].Name is null);
            Check("import: the exe path and its user name are never stored", !kept.Contains("someone", StringComparison.OrdinalIgnoreCase) && !kept.Contains(".exe", StringComparison.OrdinalIgnoreCase));
            Check("import: the session file's own name is never stored", !kept.Contains("20261220-200000", StringComparison.Ordinal) && !kept.Contains(".jsonl\"", StringComparison.Ordinal));
            Check("import: what is stored says where it came from", kept.Contains("\"source\":\"gamestats\""));
            Check("import: the gamestats folder itself is left exactly as it was",
                Directory.GetFiles(sessions).Length == 1 && File.GetLastWriteTimeUtc(good) == written && !Directory.EnumerateFileSystemEntries(data).Any(p => Path.GetFileName(p) != "sessions"));

            var second = Run(save: true);
            Check("import: importing the same folder again changes nothing", second is { Added: 0, Already: 1, WindowsAdded: 0 } && readings.LoadSessions().Count == 1 && readings.LoadWindows().Count == 2);

            // A problem that only comes to light later still gets its readings, while the file is unchanged.
            var late = new Entry(SessionStart.AddSeconds(400), EntryKind.Problem, Parsers.HardwareErrorCorrected, "A corrected hardware error was reported", "Example device");
            store.AddEntries([late]);
            Check("import: a problem found later gets its readings from the unchanged file",
                Run(save: true) is { Added: 0, Already: 1, WindowsAdded: 1 } && readings.LoadWindows().Single(w => w.ProblemId == Store.Key(late)).Readings.Count == 401);

            var named = Run(save: true, names: true);
            Check("import: turning names on fills in the name of a session imported before", named is { NamesFilled: 1, Added: 0 } && readings.LoadSessions()[0].Name == "Example Game");
            Check("import: removing names leaves the summaries and readings", readings.RemoveNames() == 1 && readings.LoadSessions() is [{ Name: null, Readings: 700 }] && readings.LoadWindows().Count == 3);

            // The file changes after it was imported: the first copy stands.
            File.AppendAllText(good, Line(700, "\"gpu\":1,\"temp\":149") + "\n");
            File.SetLastWriteTimeUtc(good, written);
            var changed = Run(save: true, names: true);
            Check("import: a file that changed after it was imported is not read again",
                changed is { Added: 0, Already: 0, NamesFilled: 0 } && changed.FilesSkipped.Keys.Single().Contains("first copy stands")
                && readings.LoadSessions() is [{ Name: null, Readings: 700 }]);

            // A folder of trouble around one more good session.
            var otherStart = "2026-12-19T20:00:00+00:00";
            Put("20261219-200000-Other.jsonl", Session(GoodHeader.Replace("2026-12-20T20:00:00+00:00", otherStart), 10).Replace("2026-12-20T20", "2026-12-19T20"));
            Put("old.jsonl", Session(GoodHeader.Replace("\"version\":1,", "").Replace("20:00:00+00:00", "10:00:00+00:00"), 10));
            Put("newer.jsonl", Session(GoodHeader.Replace("\"version\":1", "\"version\":7").Replace("20:00:00+00:00", "11:00:00+00:00"), 10));
            Put("other.jsonl", "{\"hello\":\"world\"}\n");
            File.WriteAllBytes(Path.Combine(sessions, "random.jsonl"), [0, 159, 146, 150, 10, 255, 254, 10]);
            File.SetLastWriteTimeUtc(Path.Combine(sessions, "random.jsonl"), written);
            Put("notes.txt", "not a session file at all");
            Put("in-use.jsonl", Session(GoodHeader.Replace("20:00:00+00:00", "12:00:00+00:00"), 10), ReadingsNow.AddSeconds(-30));
            Put("half.jsonl", Session(GoodHeader.Replace("20:00:00+00:00", "13:00:00+00:00"), 10).TrimEnd('\n'));
            var cloud = Put("cloud.jsonl", Session(GoodHeader.Replace("20:00:00+00:00", "14:00:00+00:00"), 10));
            File.SetAttributes(cloud, FileAttributes.Offline);
            var big = Path.Combine(sessions, "big.jsonl");
            using (var stream = new FileStream(big, FileMode.Create)) stream.SetLength(ReadingsImport.MaxFileBytes + 1);
            File.SetLastWriteTimeUtc(big, written);
            Directory.CreateDirectory(Path.Combine(sessions, "folder.jsonl"));
            Directory.CreateDirectory(Path.Combine(sessions, "deeper"));
            Put(Path.Combine("deeper", "20261218-200000-Hidden.jsonl"), Session(GoodHeader.Replace("2026-12-20T20", "2026-12-18T20"), 10).Replace("2026-12-20T20", "2026-12-18T20"));

            var mixed = Run(save: true);
            bool Skipped(string saying, int count = 1) => mixed.FilesSkipped.Any(s => s.Key.Contains(saying) && s.Value == count);
            Check("import: one bad file doesn't stop the rest", mixed is { Added: 1, Problem: null } && readings.LoadSessions().Count == 2);
            Check("import: a file with no version is counted and not read", Skipped("doesn't say which version"));
            Check("import: a file of an unknown version is counted and not read", Skipped("different version"));
            Check("import: files that aren't sessions are counted and not read", Skipped("not a gamestats session file", 2));
            Check("import: a file written moments ago is left for next time", Skipped("last two minutes"));
            Check("import: a file ending in half a line is left for next time", Skipped("half a line"));
            Check("import: a file kept in the cloud is never opened", Skipped("cloud"));
            Check("import: a file larger than a session can be is never opened", Skipped("larger than"));
            Check("import: the changed file is still refused", Skipped("first copy stands"));
            Check("import: files of other kinds, and folders inside, are not looked at", mixed.FilesSkipped.Values.Sum() == 9 && readings.LoadSessions().All(s => s.StartUtc >= SessionStart.AddDays(-1)));
            Check("import: every line of the report is in plain words, with no path in it", mixed.Lines().All(l => !l.Contains(root, StringComparison.OrdinalIgnoreCase) && !l.Contains(":\\")));

            Check("import: a folder that can't be used gives one message and stores nothing",
                ReadingsImport.Run(store, @"\\server\share\data", true, false, ReadingsNow, probe) is { Problem: not null, Added: 0 } bad && bad.Lines().Count == 1);

            // Settings, and the snapshot's own import.
            var settings = new ReadingsSettings { On = true, Folder = data, ConfirmedFolder = Path.Combine(root, "elsewhere"), ImportNames = true };
            readings.SaveSettings(settings);
            Check("import: settings read back", readings.LoadSettings() is { On: true, ImportNames: true, ExportNames: false } back && back.Folder == data);
            Check("import: a folder counts as confirmed only if it is the one that was looked at",
                !settings.FolderIsConfirmed && new ReadingsSettings { Folder = data + "\\", ConfirmedFolder = data.ToUpperInvariant() }.FolderIsConfirmed && !new ReadingsSettings().FolderIsConfirmed);
            var before = readings.LoadSessions().Count;
            var notes = new List<string>();
            ReadingsImport.AtSnapshot(store, notes);
            Check("import: a snapshot imports nothing from a folder that wasn't confirmed, and says so",
                notes is [var note] && note.Contains("confirmed") && readings.LoadSessions().Count == before && readings.LoadReport() is null);
            File.WriteAllText(Path.Combine(store.Folder, "settings.json"), "{ this is not json");
            notes.Clear();
            ReadingsImport.AtSnapshot(store, notes);
            Check("import: settings that can't be read mean off, never on", readings.LoadSettings() is { On: false } && notes.Count == 0);

            readings.SaveReport(mixed);
            Check("import: the last report is kept to be read again", readings.LoadReport() is { } last && last.AtUtc == ReadingsNow && last.Lines.SequenceEqual(mixed.Lines()));
            readings.SaveSettings(settings);
            readings.RemoveAll();
            Check("import: removing everything deletes the copies and keeps the settings and the timeline",
                readings.LoadSessions().Count == 0 && readings.LoadWindows().Count == 0 && readings.LoadReport() is null
                && !Directory.EnumerateFiles(store.Folder, "readings-*").Any() && readings.LoadSettings().On && store.LoadEntries().Count == 4);
            Check("import: after all that, the gamestats folder still holds exactly what was put there",
                Directory.GetFiles(sessions).Length == 11 && File.ReadAllText(Path.Combine(sessions, "other.jsonl")) == "{\"hello\":\"world\"}\n");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
