using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PcLogbook;

/// <summary>One memory stick, as the PC's firmware describes it. No serial number is read.</summary>
sealed record MemoryStick(string Slot, long SizeMb, string Type, string PartNumber, int RatedMhz, int ConfiguredMhz);

/// <summary>
/// Reads memory details from the firmware's own tables (SMBIOS), which Windows hands to any
/// program on request. This is how the app sees memory speed without the WMI package.
/// </summary>
static class Smbios
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[]? buffer, uint size);

    const uint Rsmb = 0x52534D42; // 'RSMB'

    public static List<MemoryStick> ReadMemory()
    {
        var size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size == 0) return [];
        var buffer = new byte[size];
        if (GetSystemFirmwareTable(Rsmb, 0, buffer, size) != size) return [];
        // Windows puts an 8-byte header in front of the table data.
        return buffer.Length > 8 ? ParseMemory(buffer.AsSpan(8)) : [];
    }

    /// <summary>
    /// Walks the table and returns the fitted memory sticks (structure type 17). Each structure
    /// is a fixed part (type, length, handle, fields) followed by its text strings, ending in
    /// two zero bytes. Pure, so the self-test can feed it a made-up table.
    /// </summary>
    public static List<MemoryStick> ParseMemory(ReadOnlySpan<byte> table)
    {
        var sticks = new List<MemoryStick>();
        var pos = 0;
        while (pos + 4 <= table.Length)
        {
            int type = table[pos], length = table[pos + 1];
            if (length < 4 || pos + length > table.Length) break;
            var fields = table.Slice(pos, length);

            // The strings follow the fixed part; find where they end.
            var strings = new List<string>();
            var s = pos + length;
            while (s < table.Length && table[s] != 0)
            {
                var end = s;
                while (end < table.Length && table[end] != 0) end++;
                strings.Add(Encoding.ASCII.GetString(table[s..end]).Trim());
                s = end + 1;
            }
            // No strings: the structure ends in two zeros. With strings: the last string's zero, then one more.
            var next = strings.Count == 0 ? s + 2 : s + 1;

            if (type == 17 && Stick(fields, strings) is { } stick) sticks.Add(stick);
            if (type == 127) break; // end-of-table marker
            pos = next;
        }
        return sticks;
    }

    static MemoryStick? Stick(ReadOnlySpan<byte> f, List<string> strings)
    {
        if (f.Length < 0x17) return null;
        int Word(ReadOnlySpan<byte> b, int at) => at + 2 <= b.Length ? b[at] | (b[at + 1] << 8) : 0;
        long Dword(ReadOnlySpan<byte> b, int at) => at + 4 <= b.Length ? BitConverter.ToUInt32(b.Slice(at, 4)) : 0;
        string Text(ReadOnlySpan<byte> b, int at) =>
            at < b.Length && b[at] >= 1 && b[at] <= strings.Count ? strings[b[at] - 1] : "";

        long sizeMb;
        var size = Word(f, 0x0C);
        if (size == 0 || size == 0xFFFF) return null;                 // empty slot, or size unknown
        if (size == 0x7FFF) sizeMb = Dword(f, 0x1C) & 0x7FFFFFFF;     // 32 GB or more: the real size is further on
        else if ((size & 0x8000) != 0) sizeMb = (size & 0x7FFF) / 1024; // given in KB
        else sizeMb = size;

        var rated = Word(f, 0x15);
        if (rated == 0xFFFF) rated = (int)Dword(f, 0x54);
        var configured = Word(f, 0x20);
        if (configured == 0xFFFF) configured = (int)Dword(f, 0x58);

        var type = f[0x12] switch
        {
            0x18 => "DDR3",
            0x1A => "DDR4",
            0x1E => "LPDDR4",
            0x22 => "DDR5",
            0x23 => "LPDDR5",
            _ => "memory",
        };
        return new MemoryStick(Text(f, 0x10), sizeMb, type, Text(f, 0x1A), rated, configured);
    }

    public static string Gb(long mb) => (mb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
}
