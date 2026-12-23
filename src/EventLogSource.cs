using System.Diagnostics.Eventing.Reader;
using System.Xml;

namespace PcLogbook;

/// <summary>Reads events from Windows' logs. Read only: it opens a query and nothing else.</summary>
static class EventLogSource
{
    public const string SystemLog = "System";
    public const string DeviceConfigLog = "Microsoft-Windows-Kernel-PnP/Configuration";

    /// <summary>Everything the parsers want from the System log, in one query.</summary>
    public const string SystemQuery =
        "*[System[" +
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
        "(Provider[@Name='EventLog'] and EventID=6008) or " +
        "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
        "Provider[@Name='Microsoft-Windows-WHEA-Logger'] or " +
        "(Provider[@Name='Display'] and EventID=4101) or " +
        "(Provider[@Name='Microsoft-Windows-UserPnp'] and EventID=20003) or " +
        "(Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=19)" +
        "]]";

    public const string DeviceConfigQuery = "*[System[EventID=400]]";

    /// <summary>
    /// Returns the matching events, oldest first. If the log can't be read, returns what was
    /// read so far and says why in <paramref name="problem"/>; it never throws for that.
    /// </summary>
    public static List<RawEvent> Read(string log, string query, out string? problem)
    {
        var events = new List<RawEvent>();
        problem = null;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query));
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    try { events.Add(RawEvent.Parse(record.ToXml())); }
                    catch (Exception e) when (e is FormatException or XmlException) { /* skip one bad event */ }
                }
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
        {
            problem = Store.Shown(e.Message);
        }
        return events;
    }
}
