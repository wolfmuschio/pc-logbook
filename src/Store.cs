using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcLogbook;

/// <summary>The PC's details at one moment.</summary>
sealed record Snapshot(DateTime TakenUtc, List<StateItem> Items);

/// <summary>
/// The data folder. Plain text files that can be read without the app:
///   entries-YYYY-MM.jsonl   the timeline, one entry per line, one file per month (UTC)
///   snapshot.json           the PC's details at the last snapshot
/// Every write makes a new file and renames it into place, so a crash or power cut mid-write
/// (the very thing being recorded) leaves the old file whole. Lines already in a file are never
/// rewritten or reordered; new entries are added at the end.
/// </summary>
sealed class Store(string folder)
{
    public string Folder { get; } = Path.GetFullPath(folder);

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcLogbook");

    /// <summary>
    /// Text that may hold a path, made fit to show: the start of a path inside the user's own
    /// folders is replaced by the name Windows has for it. A path there holds the Windows user
    /// name, and what the app shows or prints gets pasted into forum posts and screenshots.
    /// The result still works when pasted into Explorer's address bar.
    /// </summary>
    public static string Shown(string text) => Shown(text,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string Shown(string text, string localAppData, string appData, string userProfile)
    {
        // Longest first: the first two lie inside the third.
        foreach (var (path, name) in new[] { (localAppData, "%LOCALAPPDATA%"), (appData, "%APPDATA%"), (userProfile, "%USERPROFILE%") })
        {
            var start = path.TrimEnd('\\');
            if (start.Length < 4) continue; // not set, or a bare drive: nothing to hide
            text = text.Replace(start, name, StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    /// <summary>Lines in the entry files that couldn't be read at the last load. They are left in place.</summary>
    public int UnreadableLines { get; private set; }

    string SnapshotPath => Path.Combine(Folder, "snapshot.json");

    static readonly JsonSerializerOptions LineFormat = new()
    {
        // Keep text such as "&" and "'" as written, so the files stay readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    static readonly JsonSerializerOptions PageFormat = new(LineFormat) { WriteIndented = true };

    sealed class StoredEntry
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("time")] public string? Time { get; set; }
        [JsonPropertyName("kind")] public string? Kind { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("detail")] public string? Detail { get; set; }
        [JsonPropertyName("notBefore")] public string? NotBefore { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("count")] public int? Count { get; set; }
    }

    sealed class StoredSnapshot
    {
        [JsonPropertyName("taken")] public string? Taken { get; set; }
        [JsonPropertyName("items")] public List<StoredItem>? Items { get; set; }
    }

    sealed class StoredItem
    {
        [JsonPropertyName("group")] public string? Group { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("value")] public string? Value { get; set; }
    }

    // ---- Entries ------------------------------------------------------------------------------

    /// <summary>
    /// What makes two entries the same entry. A change found by comparing snapshots has no exact
    /// time, so it is known by what changed and the snapshot it changed after; everything else by
    /// its time and what it says. The detail text isn't part of it, so rewording never duplicates.
    /// </summary>
    public static string Key(Entry e)
    {
        // Hardware error reports are kept one per hour, device and kind (they can come in floods),
        // so that is what makes one of them the same entry; its detail names the device.
        var basis = e.NotBeforeUtc is { } after ? $"after|{after.Ticks}|{e.Category}|{e.Title}"
            : Parsers.IsHardwareError(e.Category) ? $"hour|{Parsers.Hour(e.TimeUtc).Ticks}|{e.Category}|{e.Title}|{e.Detail}"
            : $"{e.TimeUtc.Ticks}|{e.Kind}|{e.Category}|{e.Title}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)), 0, 8).ToLowerInvariant();
    }

    public List<Entry> LoadEntries() => Load().Select(x => x.Entry).OrderByDescending(e => e.TimeUtc).ToList();

    /// <summary>The entries with the IDs they are stored under, which hiding and attached notes refer to.</summary>
    public List<(string Id, Entry Entry)> LoadEntriesWithIds() => Load();

    List<(string Id, Entry Entry)> Load()
    {
        var all = new List<(string Id, Entry Entry)>();
        var place = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        UnreadableLines = 0;
        if (!Directory.Exists(Folder)) return all;
        foreach (var file in Directory.EnumerateFiles(Folder, "entries-*.jsonl").Order(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var line in File.ReadLines(file, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (FromLine(line) is not { } entry) { UnreadableLines++; continue; }
                // A later line with the same id is a newer version of the entry (a higher count).
                if (place.TryGetValue(entry.Id, out var at)) all[at] = entry;
                else { place[entry.Id] = all.Count; all.Add(entry); }
            }
        }
        return all;
    }

    /// <summary>Adds the entries that aren't stored yet. Returns the ones that were added.</summary>
    public List<Entry> AddEntries(IEnumerable<Entry> entries)
    {
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (knownId, entry) in Load()) known[knownId] = entry.Count;
        var added = new List<Entry>();
        foreach (var month in entries.OrderBy(e => e.TimeUtc).GroupBy(e => e.TimeUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture)))
        {
            var lines = new StringBuilder();
            foreach (var e in month)
            {
                var id = Key(e);
                if (known.TryGetValue(id, out var count))
                {
                    // Known already. Only a count that has gone up is worth a new line; it is
                    // the same entry, so it isn't reported as added.
                    if (e.Count <= count) continue;
                    known[id] = e.Count;
                    lines.Append(ToLine(id, e)).Append('\n');
                    continue;
                }
                known[id] = e.Count;
                lines.Append(ToLine(id, e)).Append('\n');
                added.Add(e);
            }
            if (lines.Length == 0) continue;

            var path = Path.Combine(Folder, $"entries-{month.Key}.jsonl");
            var existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
            if (existing.Length > 0 && !existing.EndsWith('\n')) existing += "\n";
            WriteSafely(path, existing + lines);
        }
        return added;
    }

    static string ToLine(string id, Entry e) => JsonSerializer.Serialize(new StoredEntry
    {
        Id = id,
        Time = Iso(e.TimeUtc),
        Kind = e.Kind == EntryKind.Problem ? "problem" : "change",
        Category = e.Category,
        Title = e.Title,
        Detail = e.Detail,
        NotBefore = e.NotBeforeUtc is { } t ? Iso(t) : null,
        Source = "auto",
        Count = e.Count > 1 ? e.Count : null,
    }, LineFormat);

    static (string Id, Entry Entry)? FromLine(string line)
    {
        try
        {
            var s = JsonSerializer.Deserialize<StoredEntry>(line, LineFormat);
            if (s?.Time is null || s.Title is null || s.Category is null || ParseTime(s.Time) is not { } time) return null;
            var kind = s.Kind == "problem" ? EntryKind.Problem : s.Kind == "change" ? EntryKind.Change : (EntryKind?)null;
            if (kind is null) return null;
            var entry = new Entry(time, kind.Value, s.Category, s.Title, s.Detail, s.NotBefore is null ? null : ParseTime(s.NotBefore),
                s.Count is > 1 and var count ? count : 1);
            return (s.Id ?? Key(entry), entry);
        }
        catch (JsonException) { return null; }
    }

    // ---- Notes --------------------------------------------------------------------------------
    //
    // notes.jsonl holds everything the user wrote or decided: notes, edits to them, deletions,
    // hidden entries and attached notes. Like the entry files, lines are only ever added. An
    // edit is a new line with the same id, a deletion is a line saying so, and the last line
    // for an id is the one that counts. So the file is also a history, and nothing typed is
    // lost to a bad write.

    string NotesPath => Path.Combine(Folder, "notes.jsonl");

    /// <summary>Lines in the notes file that couldn't be read at the last load. They are left in place.</summary>
    public int UnreadableNoteLines { get; private set; }

    sealed class StoredNoteLine
    {
        [JsonPropertyName("type")] public string? Type { get; set; }       // "note" or "mark"
        [JsonPropertyName("id")] public string? Id { get; set; }           // note: its id
        [JsonPropertyName("target")] public string? Target { get; set; }   // mark: the entry it is about
        [JsonPropertyName("time")] public string? Time { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("text")] public string? Text { get; set; }
        [JsonPropertyName("noteKind")] public string? NoteKind { get; set; }
        [JsonPropertyName("group")] public string? Group { get; set; }
        [JsonPropertyName("deleted")] public bool? Deleted { get; set; }
        [JsonPropertyName("hidden")] public bool? Hidden { get; set; }
        [JsonPropertyName("saved")] public string? Saved { get; set; }
    }

    public (List<Note> Notes, Dictionary<string, Mark> Marks) LoadNotes()
    {
        var notes = new Dictionary<string, Note?>(StringComparer.Ordinal);
        var marks = new Dictionary<string, Mark>(StringComparer.OrdinalIgnoreCase);
        UnreadableNoteLines = 0;
        if (File.Exists(NotesPath))
        {
            foreach (var line in File.ReadLines(NotesPath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                StoredNoteLine? s = null;
                try { s = JsonSerializer.Deserialize<StoredNoteLine>(line, LineFormat); } catch (JsonException) { }

                if (s is { Type: "note", Id: not null, Deleted: true })
                    notes[s.Id] = null;
                else if (s is { Type: "note", Id: not null, Title: not null, Time: not null } && ParseTime(s.Time) is { } time)
                    notes[s.Id] = new Note(s.Id, time, s.Title, s.Text, s.NoteKind ?? NoteKinds.Other, s.Group);
                else if (s is { Type: "mark", Target: not null })
                    marks[s.Target] = new Mark(s.Target, s.Hidden ?? false, s.Text);
                else
                    UnreadableNoteLines++;
            }
        }
        return (notes.Values.OfType<Note>().ToList(), marks);
    }

    /// <summary>Saves new notes, or new versions of existing ones (same id). One write for all of them.</summary>
    public void SaveNotes(IEnumerable<Note> notes) => AppendNoteLines(notes.Select(n => new StoredNoteLine
    {
        Type = "note", Id = n.Id, Time = Iso(n.TimeUtc), Title = n.Title,
        Text = string.IsNullOrWhiteSpace(n.Text) ? null : n.Text, NoteKind = n.Kind, Group = n.GroupId,
    }));

    public void DeleteNote(string id) => AppendNoteLines([new StoredNoteLine { Type = "note", Id = id, Deleted = true }]);

    public void SaveMarks(IEnumerable<Mark> marks) => AppendNoteLines(marks.Select(m => new StoredNoteLine
    {
        Type = "mark", Target = m.TargetId, Hidden = m.Hidden, Text = string.IsNullOrWhiteSpace(m.Text) ? null : m.Text,
    }));

    void AppendNoteLines(IEnumerable<StoredNoteLine> lines)
    {
        var saved = Iso(DateTime.UtcNow);
        var text = new StringBuilder(File.Exists(NotesPath) ? File.ReadAllText(NotesPath, Encoding.UTF8) : "");
        if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
        var before = text.Length;
        foreach (var line in lines)
        {
            line.Saved = saved;
            text.Append(JsonSerializer.Serialize(line, LineFormat)).Append('\n');
        }
        if (text.Length > before) WriteSafely(NotesPath, text.ToString());
    }

    // ---- Snapshot -----------------------------------------------------------------------------

    public Snapshot? LoadSnapshot()
    {
        if (!File.Exists(SnapshotPath)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<StoredSnapshot>(File.ReadAllText(SnapshotPath, Encoding.UTF8), PageFormat);
            if (s?.Taken is null || s.Items is null || ParseTime(s.Taken) is not { } taken) return null;
            var items = s.Items.Where(i => i is { Group: not null, Name: not null, Value: not null })
                               .Select(i => new StateItem(i.Group!, i.Name!, i.Value!)).ToList();
            return new Snapshot(taken, items);
        }
        catch (JsonException) { return null; }
    }

    public void SaveSnapshot(Snapshot snapshot) => WriteSafely(SnapshotPath, JsonSerializer.Serialize(new StoredSnapshot
    {
        Taken = Iso(snapshot.TakenUtc),
        Items = snapshot.Items.Select(i => new StoredItem { Group = i.Group, Name = i.Name, Value = i.Value }).ToList(),
    }, PageFormat) + "\n");

    // ---- Files --------------------------------------------------------------------------------

    /// <summary>Writes a new file beside the old one, makes sure it's on the disk, then swaps it in.</summary>
    internal void WriteSafely(string path, string content)
    {
        Directory.CreateDirectory(Folder);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(new UTF8Encoding(false).GetBytes(content));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Keeps two copies of the app (the sign-in snapshot and an open window, say) from writing
    /// at once. Waits a few seconds for the other to finish, then gives up with an IOException.
    /// </summary>
    public IDisposable Lock(int attempts = 20)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, "lock");
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt + 1 < attempts) { Thread.Sleep(250); }
        }
    }

    static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    static DateTime? ParseTime(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
}
