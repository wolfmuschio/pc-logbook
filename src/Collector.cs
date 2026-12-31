namespace PcLogbook;

/// <summary>What one snapshot found.</summary>
sealed record SnapshotResult(
    Snapshot Snapshot,
    Snapshot? Previous,
    List<Entry> NewFromLogs,
    List<Entry> NewFromComparing,
    List<string> Notes);

/// <summary>Takes a snapshot: reads the PC, works out what is new, and saves it.</summary>
static class Collector
{
    /// <summary>Reads the PC's details and logs. Saves nothing.</summary>
    public static (Snapshot Now, List<Entry> FromLogs, List<string> Notes) ReadPc()
    {
        var notes = new List<string>();
        var now = new Snapshot(DateTime.UtcNow, StateReader.Read(notes));
        var system = EventLogSource.Read(EventLogSource.SystemLog, EventLogSource.SystemQuery, out var systemProblem);
        var devices = EventLogSource.Read(EventLogSource.DeviceConfigLog, EventLogSource.DeviceConfigQuery, out var deviceProblem);
        if (systemProblem is not null) notes.Add("System log: " + systemProblem);
        if (deviceProblem is not null) notes.Add("Device configuration log: " + deviceProblem);
        return (now, Parsers.All(system, devices), notes);
    }

    public static SnapshotResult TakeSnapshot(Store store)
    {
        SnapshotResult result;
        using (store.Lock())
        {
            var (now, fromLogs, notes) = ReadPc();
            result = Save(store, now, fromLogs, notes);
        }
        // After the timeline is saved, so that the problems just found can be matched to sessions,
        // and after the lock is let go: reading another program's folder can take a while, and
        // must not keep a second copy of the app waiting. The import locks only while it stores.
        ReadingsImport.AtSnapshot(store, result.Notes);
        // Starts and shutdowns, only if the owner turned them on. Also outside the lock, which it takes to store.
        PowerLog.Run(store, result.Notes);
        return result;
    }

    /// <summary>
    /// Adds what is new to the data folder. Separate from reading the PC so the self-test can
    /// run it on made-up snapshots and entries.
    ///
    /// The entries are saved before the snapshot. If the PC stops in between, the next snapshot
    /// compares against the same earlier one and finds the same changes, which are recognised as
    /// already saved, so nothing is lost and nothing is doubled.
    /// </summary>
    public static SnapshotResult Save(Store store, Snapshot now, List<Entry> fromLogs, List<string> notes)
    {
        var previous = store.LoadSnapshot();
        now = Snapshots.CarryOverUnread(previous, now, notes);

        var newFromLogs = store.AddEntries(fromLogs);
        var newFromComparing = new List<Entry>();
        if (previous is not null)
            newFromComparing = store.AddEntries(Snapshots.Compare(previous, now, store.LoadEntries()));

        store.SaveSnapshot(now);
        if (store.UnreadableLines > 0)
            notes.Add($"{store.UnreadableLines} line(s) in the data folder couldn't be read. They were left as they are.");
        return new SnapshotResult(now, previous, newFromLogs, newFromComparing, notes);
    }
}
