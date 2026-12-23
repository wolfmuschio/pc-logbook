using System.Globalization;
using System.Xml.Linq;

namespace PcLogbook;

enum EntryKind { Change, Problem }

/// <summary>
/// One line on the timeline: something that changed, or something that went wrong.
/// <paramref name="NotBeforeUtc"/> is set for a change found by comparing two snapshots when no
/// log entry dates it: it happened some time after that moment and no later than TimeUtc.
/// </summary>
sealed record Entry(DateTime TimeUtc, EntryKind Kind, string Category, string Title, string? Detail = null,
    DateTime? NotBeforeUtc = null, int Count = 1);

/// <summary>One detail of the PC's current state, e.g. ("BIOS", "Version", "1.23").</summary>
sealed record StateItem(string Group, string Name, string Value);

/// <summary>
/// One Windows event, reduced to the fields the parsers use. The computer name and the user ID
/// that the XML also carries are never read, so they can't reach the timeline or an export.
/// </summary>
sealed class RawEvent
{
    static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    public required string Provider { get; init; }
    public required int Id { get; init; }
    /// <summary>1 critical, 2 error, 3 warning, 4 information.</summary>
    public required int Level { get; init; }
    public required DateTime TimeUtc { get; init; }
    public required IReadOnlyDictionary<string, string> Named { get; init; }
    public required IReadOnlyList<string> Data { get; init; }
    public required byte[] Binary { get; init; }

    public string Get(string name) => Named.TryGetValue(name, out var v) ? v : "";

    /// <summary>Parses one &lt;Event&gt; element as Windows prints it.</summary>
    public static RawEvent Parse(string xml) => Parse(XElement.Parse(xml));

    public static RawEvent Parse(XElement ev)
    {
        var sys = ev.Element(Ns + "System") ?? throw new FormatException("Event has no System element.");
        var time = sys.Element(Ns + "TimeCreated")?.Attribute("SystemTime")?.Value
                   ?? throw new FormatException("Event has no TimeCreated.");

        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var data = new List<string>();
        var binary = Array.Empty<byte>();
        if (ev.Element(Ns + "EventData") is { } eventData)
        {
            foreach (var d in eventData.Elements(Ns + "Data"))
            {
                data.Add(d.Value);
                if (d.Attribute("Name")?.Value is { Length: > 0 } name) named[name] = d.Value;
            }
            var hex = eventData.Element(Ns + "Binary")?.Value.Trim();
            if (!string.IsNullOrEmpty(hex) && hex.Length % 2 == 0)
            {
                try { binary = Convert.FromHexString(hex); } catch (FormatException) { }
            }
        }

        // Some entries keep their fields under UserData, inside one wrapper element, instead.
        if (ev.Element(Ns + "UserData")?.Elements().FirstOrDefault() is { } userData)
        {
            foreach (var d in userData.Elements())
            {
                data.Add(d.Value);
                named[d.Name.LocalName] = d.Value;
            }
        }

        return new RawEvent
        {
            Provider = sys.Element(Ns + "Provider")?.Attribute("Name")?.Value ?? "",
            Id = int.Parse(sys.Element(Ns + "EventID")?.Value ?? "0", CultureInfo.InvariantCulture),
            Level = int.Parse(sys.Element(Ns + "Level")?.Value ?? "0", CultureInfo.InvariantCulture),
            TimeUtc = DateTime.Parse(time, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
            Named = named,
            Data = data,
            Binary = binary,
        };
    }

    /// <summary>Parses a file holding one &lt;Event&gt;, or several inside an &lt;Events&gt; element.</summary>
    public static List<RawEvent> ParseMany(string xml)
    {
        var root = XElement.Parse(xml);
        return root.Name.LocalName == "Events"
            ? root.Elements(Ns + "Event").Select(Parse).ToList()
            : [Parse(root)];
    }
}
