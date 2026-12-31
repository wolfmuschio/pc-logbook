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
        ShowingReadings();
        StartsAndShutdowns();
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

        Check("folder: an ordinary folder on a local disk is accepted", ReadingsFolder.Problem(@"C:\Apps\gamestats\data", probe) is null && ReadingsFolder.Problem(@"c:\apps\gamestats\data\", probe) is null);
        Check("folder: a network path is refused", Refused(@"\\server\share\data", "Network") && Refused(@"\\192.0.2.1\c$\data", "Network"));
        Check("folder: a device path is refused", Refused(@"\\?\C:\Apps\gamestats\data") && Refused(@"\\.\C:\Apps\gamestats\data") && Refused(@"\\?\UNC\server\share"));
        Check("folder: a mapped network drive is refused", Refused(@"N:\data", "Network drives"));
        Check("folder: a removable drive is refused", Refused(@"R:\data", "memory sticks"));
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
        // The temporary folder stands in for a local disk, wherever the tests happen to run.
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
            Check("import: one bad file doesn't stop the rest", mixed is { Added: 2, Problem: null } && readings.LoadSessions().Count == 3);
            Check("import: a file with no version is counted and not read", Skipped("doesn't say which version"));
            Check("import: a file of an unknown version is counted and not read", Skipped("different version"));
            Check("import: files that aren't sessions are counted and not read", Skipped("not a gamestats session file", 2));
            Check("import: a file written moments ago is left for next time", Skipped("last two minutes"));
            // The PC stopped while a line was being written: the session is kept, without that line.
            Check("import: a quiet file whose last line was cut off is imported without that line",
                mixed.LinesSkipped.Single(l => l.Key.Contains("cut off")).Value == 1
                && readings.LoadSessions().Single(s => s.StartUtc == SessionStart.AddHours(-7)) is { Readings: 9 });
            Check("import: a file kept in the cloud is never opened", Skipped("cloud"));
            Check("import: a file larger than a session can be is never opened", Skipped("larger than"));
            Check("import: the changed file is still refused", Skipped("first copy stands"));
            Check("import: files of other kinds, and folders inside, are not looked at", mixed.FilesSkipped.Values.Sum() == 8 && readings.LoadSessions().All(s => s.StartUtc >= SessionStart.AddDays(-1)));
            Check("import: every line of the report is in plain words, with no path in it", mixed.Lines().All(l => !l.Contains(root, StringComparison.OrdinalIgnoreCase) && !l.Contains(":\\")));

            // A file another program still holds open: the folder's listing can show an old time for it.
            var open = Path.Combine(sessions, "open.jsonl");
            using (var writer = new FileStream(open, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                writer.Write(Encoding.UTF8.GetBytes(Session(GoodHeader.Replace("20:00:00+00:00", "15:00:00+00:00"), 10)));
                writer.Flush();
                Check("import: a file being written right now is left alone, whatever the folder's listing says",
                    ReadingsImport.Run(store, data, false, false, DateTime.UtcNow, probe).FilesSkipped.Any(s => s.Key.Contains("last two minutes") && s.Value == 1));
            }
            File.Delete(open);

            // The logbook's own file with a line repeated, by hand or by a bad copy.
            var own = Path.Combine(store.Folder, "readings-sessions.jsonl");
            var ownText = File.ReadAllText(own);
            File.AppendAllText(own, File.ReadLines(own).First() + "\n");
            Check("import: a repeated line in the logbook's own file doesn't stop an import", Run(save: true) is { Added: 0, Problem: null });
            File.WriteAllText(own, ownText);

            // What the window did while the import was reading stands.
            var late2 = Put("20261217-200000-Late.jsonl", Session(GoodHeader.Replace("2026-12-20T20", "2026-12-17T20"), 10).Replace("2026-12-20T20", "2026-12-17T20"));
            var storedCount = readings.LoadSessions().Count;
            var off = ReadingsImport.Run(store, data, true, true, ReadingsNow, probe, () => (false, false));
            Check("import: turned off while it was reading, it stores nothing and says so",
                off is { Stored: false, StoppedEarly: not null } && readings.LoadSessions().Count == storedCount);
            var noNames = ReadingsImport.Run(store, data, true, true, ReadingsNow, probe, () => (true, false));
            Check("import: names switched off while it was reading are not stored",
                noNames is { Added: 1 } && readings.LoadSessions().Count == storedCount + 1 && readings.LoadSessions().All(s => s.Name is null));
            File.Delete(late2);

            // A save that was cut short leaves a temporary copy; removing takes it along.
            File.WriteAllText(own + ".tmp", "{\"name\":\"Example Game\"}\n");
            readings.RemoveNames();
            Check("import: removing names also removes a leftover temporary copy", !File.Exists(own + ".tmp"));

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

    static void ShowingReadings()
    {
        var zone = TimeZoneInfo.Local;
        Check("words: lengths of time read naturally", ReadingsView.Length(45) == "45 s" && ReadingsView.Length(720) == "12 min"
            && ReadingsView.Length(4320) == "1 h 12 min" && ReadingsView.Length(7200) == "2 h" && ReadingsView.Length(-5) == "0 s");

        double?[] none = new double?[ReadingField.All.Length];
        Reading At(DateTime t, double vram, double temp)
        {
            var values = new double?[ReadingField.All.Length];
            values[ReadingField.Index("vram")] = vram;
            values[ReadingField.Index("temp")] = temp;
            return new Reading(t, values);
        }
        var stop = SessionStart.AddMinutes(72);
        var session = new ImportedSession("s1", SessionStart, stop.AddSeconds(-40), 72 * 60 - 40, 4000, none, none, "Example Game", "", 0, ReadingsNow);
        var window = new ImportedWindow("s1", "p1", stop, [At(stop.AddSeconds(-640), 9000, 70), At(stop.AddSeconds(-340), 15300, 81), At(stop.AddSeconds(-40), 15100, 78)]);
        var found = new ProblemReadings(session, window);

        var lines = ReadingsView.Lines(found, stop, zone, withName: true);
        Check("words: the readings are said to be gamestats', not the logbook's", lines[0].Contains("gamestats") && lines[0].Contains("didn't measure"));
        Check("words: the game is named when its name was imported", lines[1].StartsWith("\"Example Game\" was running, from ") && lines[1].EndsWith("for 1 h 11 min."));
        Check("words: how long before the entry the last reading was", lines[2] == "The last reading is 40 s before this entry's time.");
        Check("words: the last readings, with units", lines[3] == "Last readings: graphics memory used 15,100 MB; graphics card temperature 78 °C.");
        Check("words: the highest readings before", lines[4] == "Highest in the 10 min before that: graphics memory used 15,300 MB; graphics card temperature 81 °C.");
        Check("words: nothing in them claims a cause", !string.Join(" ", lines).Contains("caus", StringComparison.OrdinalIgnoreCase) && !string.Join(" ", lines).Contains("because", StringComparison.OrdinalIgnoreCase));
        Check("words: without the name it is only \"a game\"", ReadingsView.Lines(found, stop, zone, withName: false)[1].StartsWith("A game was running")
            && ReadingsView.Lines(found with { Session = session with { Name = null } }, stop, zone, withName: true)[1].StartsWith("A game was running"));
        Check("words: a last reading after the entry's time says Windows' time is approximate",
            ReadingsView.Lines(found, stop.AddSeconds(-100), zone, true)[2] == "The last reading is 60 s after this entry's time; Windows' own time for it is approximate.");
        Check("words: a session with no readings then says so", ReadingsView.Lines(found with { Window = window with { Readings = [] } }, stop, zone, true) is [_, _, var only] && only.Contains("no readings"));

        var oneLine = ReadingsView.OneLine(found, stop, zone, withName: false);
        Check("words: for an export it is one line, without the name unless asked",
            !oneLine.Contains('\n') && !oneLine.Contains("Example") && oneLine.StartsWith("readings recorded by gamestats (a separate program): a game was running, from ")
            && oneLine.EndsWith("the last reading is 40 s before this entry's time; graphics memory used 15,100 MB; graphics card temperature 78 °C")
            && ReadingsView.OneLine(found, stop, zone, withName: true).Contains("\"Example Game\" was running"));

        // Two sessions near one problem: the one whose end is nearer is shown.
        var earlier = session with { Id = "s0", StartUtc = SessionStart.AddHours(-3), EndUtc = stop.AddMinutes(-9) };
        var both = ReadingsView.ByProblem([earlier, session], [window with { SessionId = "s0" }, window, window with { SessionId = "gone", ProblemId = "p2" }]);
        Check("view: a problem is shown with the session that ended nearest to it, and never with one that isn't stored", both.Count == 1 && both["p1"].Session.Id == "s1");

        // The made-up PC, as the window and an export see it.
        var folder = Path.Combine(Path.GetTempPath(), "pclogbook-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(folder);
            Demo.Fill(store);
            var copied = new ReadingsStore(store);
            var sessions = copied.LoadSessions();
            var (notes, marks) = store.LoadNotes();
            var rows = Timeline.Build(store.LoadEntriesWithIds(), notes, marks, includeHidden: false, zone);
            var byProblem = ReadingsView.ByProblem(sessions, copied.LoadWindows());
            Check("demo: the made-up PC has made-up sessions, and readings before two of its problems", sessions.Count == 6 && byProblem.Count == 2
                && rows.Count(r => ReadingsView.For(r, byProblem) is not null) == 2 && byProblem.Values.All(p => p.Window.Readings.Count == 601));
            Check("view: only problems get readings", rows.Where(r => r.Kind != EntryKind.Problem || r.IsNote).All(r => ReadingsView.For(r, byProblem) is null));
            Check("stability: problems during a game session are counted from the first session on",
                ReadingsView.DuringGames(rows, sessions) is { During: 2, Outside: 4 } && ReadingsView.StabilityLine(rows, sessions, zone)!.Contains("2 of 6 problems")
                && ReadingsView.StabilityLine(rows, sessions, zone)!.EndsWith("not why."));
            Check("stability: with no sessions there is nothing to say", ReadingsView.StabilityLine(rows, [], zone) is null && ReadingsView.DuringGames([], sessions) is null);

            var sessionRows = ReadingsView.SessionRows(sessions, zone);
            var merged = ReadingsView.WithSessions(rows, sessionRows);
            Check("timeline: each game session is a row of its own, at the time it started", sessionRows.Count == 6 && sessionRows.All(r => r.IsSession && r.KindWord == "Game"
                && r.Category == ReadingsView.SessionCategory) && sessionRows.Select(r => r.TimeUtc).SequenceEqual(sessions.Select(s => s.StartUtc).OrderByDescending(t => t)));
            Check("timeline: a session row says what ran, for how long, and that gamestats recorded it",
                sessionRows.All(r => r.Title.StartsWith("\"Example Game\" ran for ") && r.Detail!.StartsWith("Recorded by gamestats, until ") && r.Detail.Contains("On average: ") && r.Detail.Contains("Highest: ")));
            Check("timeline: without an imported name it is only \"a game\"", ReadingsView.SessionRows([sessions[0] with { Name = null }], zone)[0].Title.StartsWith("A game ran for "));
            Check("timeline: sessions are slotted in by time, newest first, and no own row is lost",
                merged.Count == rows.Count + 6 && merged.Zip(merged.Skip(1)).All(p => p.First.TimeUtc >= p.Second.TimeUtc) && rows.All(merged.Contains));
            Check("timeline: session rows can't be mistaken for stored entries", sessionRows.All(r => r.Ids is [var id] && id.StartsWith("session:") && !rows.Any(o => o.Ids.Contains(id))));
            List<Row> Tick(bool problems, bool changes, bool notes, bool games) => Timeline.Ticked(rows, sessionRows, [], problems, changes, notes, games, power: false);
            Check("show: with every box ticked the timeline has everything, in order", Tick(true, true, true, true).SequenceEqual(merged));
            Check("show: with none ticked it is empty", Tick(false, false, false, false).Count == 0);
            Check("show: each box brings exactly its own kind",
                Tick(true, false, false, false).SequenceEqual(rows.Where(r => r.Kind == EntryKind.Problem))
                && Tick(false, true, false, false).SequenceEqual(rows.Where(r => r.Kind == EntryKind.Change && !r.IsNote))
                && Tick(false, false, true, false).SequenceEqual(rows.Where(r => r.IsNote))
                && Tick(false, false, false, true).SequenceEqual(sessionRows)
                && new[] { Tick(true, false, false, false), Tick(false, true, false, false), Tick(false, false, true, false) }.All(t => t.Count > 0));
            Check("show: unticking one kind takes out only that kind",
                Tick(true, true, false, true).SequenceEqual(merged.Where(r => !r.IsNote)) && Tick(true, true, true, false).SequenceEqual(rows));

            var all = new ExportOptions(new DateTime(2025, 1, 1), new DateTime(2025, 3, 20), ExportFormat.Markdown);
            string Out(ExportOptions options, bool withNames, IReadOnlyDictionary<string, ProblemReadings>? from = null) =>
                Export.Build(rows, Demo.Pc, options, zone, Demo.NowUtc, ("EXAMPLE-PC", "example-user"), ReadingsExport.Texts(from ?? byProblem, zone, withNames));
            Check("export: readings are left out unless ticked", !all.Readings && !Out(all, withNames: true).Contains("gamestats"));
            var with = Out(all with { Readings = true }, withNames: false);
            Check("export: ticked, they say a game was running, and don't name it", with.Split("readings recorded by gamestats").Length == 3 && with.Contains("a game was running") && !with.Contains("Example Game"));
            Check("export: the name goes out only when its own switch is on", Out(all with { Readings = true }, withNames: true).Contains("\"Example Game\" was running"));
            Check("export: readings appear in a spreadsheet export as well", Out(all with { Readings = true, Format = ExportFormat.Csv }, false).Split("readings recorded by gamestats").Length == 3);

            var hostile = byProblem.ToDictionary(p => p.Key, p => p.Value with { Session = p.Value.Session with { Name = "=1+1 <b>*bold*</b> [link](http://example.invalid) on EXAMPLE-PC" } });
            var escaped = Out(all with { Readings = true }, withNames: true, hostile);
            Check("export: a hostile game name is escaped, not read as Markdown or HTML",
                escaped.Contains(@"\<b\>\*bold\*\</b\> \[link\](http://example.invalid)") && !escaped.Contains("<b>") && !escaped.Contains("[link]("));
            Check("export: the PC's name inside a game name is replaced like anywhere else", !escaped.Contains("EXAMPLE-PC") && escaped.Contains("on " + Export.PcNamePlaceholder.Replace("[", @"\[").Replace("]", @"\]")));
            var sheet = Out(all with { Readings = true, Format = ExportFormat.Csv }, true, hostile);
            Check("export: in a spreadsheet no cell starts with the hostile name's formula", !sheet.Split('\n').Any(l => l.Split(',').Any(c => c.TrimStart('"').StartsWith("=1+1"))));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
