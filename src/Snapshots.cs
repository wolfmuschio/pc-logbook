namespace PcLogbook;

/// <summary>
/// Finds what changed between two snapshots of the PC's details. Pure: it reads nothing from the
/// PC or the disk, so the self-test can run it on made-up snapshots.
/// </summary>
static class Snapshots
{
    public const string Hardware = "Hardware";
    public const string Bios = "BIOS";
    public const string Windows = "Windows";

    /// <summary>The kinds of detail every PC has. One of them missing means it couldn't be read, not that it's gone.</summary>
    static readonly string[] Families = ["BIOS", "Motherboard", "Processor", "Windows", "Memory", "Graphics", "Disks"];

    static string Family(string group) => group.Split(" (")[0];

    /// <summary>
    /// If a whole kind of detail (all memory, all disks...) was there before and is missing now,
    /// the read failed; a PC doesn't lose all its memory and keep running. The earlier details
    /// are carried over, so the failure isn't recorded as a change now and again as a change
    /// back at the next snapshot.
    /// </summary>
    public static Snapshot CarryOverUnread(Snapshot? before, Snapshot now, List<string> notes)
    {
        if (before is null) return now;
        var items = now.Items.ToList();
        foreach (var family in Families)
        {
            if (items.Any(i => Family(i.Group) == family)) continue;
            var earlier = before.Items.Where(i => Family(i.Group) == family).ToList();
            if (earlier.Count == 0) continue;
            items.AddRange(earlier);
            notes.Add($"{family}: couldn't be read this time; the details from the last snapshot were kept.");
        }
        return now with { Items = items };
    }

    /// <summary>
    /// Returns a change entry for each difference. <paramref name="known"/> is the timeline so
    /// far: if a log entry already records the same change, it isn't listed twice; if a log entry
    /// dates it, that date is used; otherwise the change is marked as having happened some time
    /// between the two snapshots.
    /// </summary>
    public static List<Entry> Compare(Snapshot before, Snapshot after, IEnumerable<Entry> known)
    {
        var between = known.Where(e => e.TimeUtc > before.TakenUtc && e.TimeUtc <= after.TakenUtc).ToList();
        var changes = new List<Entry>();
        void Undated(string category, string title, string? detail = null) =>
            changes.Add(new Entry(after.TakenUtc, EntryKind.Change, category, title, detail, before.TakenUtc));

        // Disks have no fixed name to go by, so they are compared as a list: which are gone, which are new.
        var disksBefore = before.Items.Where(i => i.Group == "Disks").Select(i => i.Value).ToList();
        var disksAfter = after.Items.Where(i => i.Group == "Disks").Select(i => i.Value).ToList();
        foreach (var gone in Without(disksBefore, disksAfter)) Undated(Hardware, "Disk removed: " + gone);
        foreach (var added in Without(disksAfter, disksBefore)) Undated(Hardware, "Disk added: " + added);

        // A graphics card that is gone or new is one change, not one per detail.
        var cardsBefore = before.Items.Select(i => i.Group).Where(IsCard).Distinct().ToList();
        var cardsAfter = after.Items.Select(i => i.Group).Where(IsCard).Distinct().ToList();
        foreach (var gone in cardsBefore.Except(cardsAfter)) Undated(Hardware, "Graphics card removed: " + Model(gone));
        foreach (var added in cardsAfter.Except(cardsBefore)) Undated(Hardware, "Graphics card added: " + Model(added));

        var was = Keyed(before, cardsBefore.Intersect(cardsAfter));
        var now = Keyed(after, cardsBefore.Intersect(cardsAfter));

        foreach (var (key, oldValue) in was)
        {
            var slot = IsMemorySlot(key);
            if (!now.TryGetValue(key, out var newValue))
            {
                Undated(Hardware, slot ? $"Memory stick removed from {key.Name}: {oldValue}" : $"{Label(key)}: no longer reported (was {oldValue})");
                continue;
            }
            if (newValue == oldValue) continue;

            var title = slot ? $"Memory stick in {key.Name}: from {oldValue} to {newValue}" : $"{Label(key)}: from {oldValue} to {newValue}";
            if (IsCard(key.Group) && key.Name == "Driver version")
            {
                // Already on the timeline with both versions? Then this is the same change.
                if (between.Any(e => e.Category == Parsers.Driver && (e.Title.EndsWith(" to " + newValue) || e.Title.Contains($" to {newValue} (")))) continue;
                // Otherwise an install entry for this maker's card dates it.
                var install = between.Where(e => e.Category == Parsers.Driver && e.Title.StartsWith("Driver installed:") && SameMaker(key.Group, e.Detail))
                                     .OrderByDescending(e => e.TimeUtc).FirstOrDefault();
                if (install is not null)
                    changes.Add(new Entry(install.TimeUtc, EntryKind.Change, Parsers.Driver, title, "dated by the driver install Windows recorded at this time"));
                else
                    Undated(Parsers.Driver, title);
            }
            else if (key.Group == "Windows")
            {
                // A Windows update entry that names the new build is the same change.
                if (key.Name == "Build" && between.Any(e => e.Category == Parsers.WindowsUpdate && e.Title.Contains(newValue))) continue;
                Undated(Windows, title);
            }
            else if (key is ("Memory", "Running speed"))
            {
                Undated(Hardware, title, "usually a memory profile (EXPO or XMP) switched on or off in the BIOS");
            }
            else
            {
                Undated(key.Group == "BIOS" ? Bios : Hardware, title);
            }
        }

        foreach (var (key, value) in now)
        {
            if (was.ContainsKey(key)) continue;
            Undated(Hardware, IsMemorySlot(key) ? $"Memory stick added in {key.Name}: {value}" : $"{Label(key)}: now {value} (not reported before)");
        }
        return changes;
    }

    /// <summary>The details that are compared one by one, by group and name.</summary>
    static Dictionary<(string Group, string Name), string> Keyed(Snapshot snapshot, IEnumerable<string> cardsInBoth)
    {
        var cards = cardsInBoth.ToHashSet();
        var keyed = new Dictionary<(string, string), string>();
        foreach (var i in snapshot.Items)
        {
            if (i.Group == "Disks") continue;                      // compared as a list, above
            if (IsCard(i.Group) && !cards.Contains(i.Group)) continue; // a whole card gone or new, above
            if (i.Name is "Driver date" or "Date") continue;       // changes with the version; one entry is enough
            keyed.TryAdd((i.Group, i.Name), i.Value);
        }
        return keyed;
    }

    static bool IsCard(string group) => group.StartsWith("Graphics (", StringComparison.Ordinal);
    static string Model(string cardGroup) => cardGroup["Graphics (".Length..^1];

    static bool IsMemorySlot((string Group, string Name) key) =>
        key.Group == "Memory" && key.Name is not ("Total" or "Sticks" or "Running speed" or "Rated speed");

    /// <summary>"BIOS" + "Version" reads as "BIOS version".</summary>
    static string Label((string Group, string Name) key) =>
        $"{(IsCard(key.Group) ? Model(key.Group) : key.Group)} {char.ToLowerInvariant(key.Name[0])}{key.Name[1..]}";

    /// <summary>
    /// A driver install entry names its device by maker ID, not by name. These three makers
    /// cover graphics cards; for any other, the change simply stays undated.
    /// </summary>
    static bool SameMaker(string cardGroup, string? installDetail)
    {
        if (installDetail is null) return false;
        var model = Model(cardGroup);
        bool Has(string word) => model.Contains(word, StringComparison.OrdinalIgnoreCase);
        return (Has("NVIDIA") && installDetail.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
            || ((Has("AMD") || Has("Radeon")) && installDetail.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase))
            || (Has("Intel") && installDetail.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The values in <paramref name="from"/> that <paramref name="other"/> doesn't have, counting repeats.</summary>
    static List<string> Without(List<string> from, List<string> other)
    {
        var rest = other.ToList();
        var result = new List<string>();
        foreach (var value in from)
            if (!rest.Remove(value)) result.Add(value);
        return result;
    }
}
