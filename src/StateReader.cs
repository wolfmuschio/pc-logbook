using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PcLogbook;

/// <summary>
/// Reads the PC's current details. Everything is opened for reading only, needs no admin rights,
/// and no serial number or name of the PC or its user is read.
/// </summary>
static class StateReader
{
    public static List<StateItem> Read(List<string> notes)
    {
        var items = new List<StateItem>();
        Try("BIOS and motherboard", notes, () => Firmware(items));
        Try("Processor", notes, () => Processor(items));
        Try("Windows version", notes, () => Windows(items));
        Try("Memory", notes, () => Memory(items, Smbios.ReadMemory()));
        Try("Graphics", notes, () => Graphics(items));
        Try("Disks", notes, () => Disks(items));
        return items;
    }

    static void Try(string what, List<string> notes, Action read)
    {
        try { read(); }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException
                                      or IOException or ExternalException or EntryPointNotFoundException or DllNotFoundException)
        {
            notes.Add($"{what}: couldn't be read ({Store.Shown(e.Message)})");
        }
    }

    // ---- Registry -----------------------------------------------------------------------------

    static void Firmware(List<StateItem> items)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (key is null) return;
        Add(items, "BIOS", "Version", key.GetValue("BIOSVersion"));
        Add(items, "BIOS", "Date", key.GetValue("BIOSReleaseDate"));
        Add(items, "Motherboard", "Maker", key.GetValue("BaseBoardManufacturer"));
        Add(items, "Motherboard", "Model", key.GetValue("BaseBoardProduct"));
    }

    static void Processor(List<StateItem> items)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        Add(items, "Processor", "Model", key?.GetValue("ProcessorNameString"));
    }

    static void Windows(List<StateItem> items)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (key is null) return;
        var build = key.GetValue("CurrentBuild")?.ToString() ?? "";
        // The registry's product name still says "Windows 10" on Windows 11; the build number is what tells them apart.
        var name = int.TryParse(build, out var b) && b >= 22000 ? "Windows 11" : "Windows 10";
        Add(items, "Windows", "Version", $"{name} {key.GetValue("DisplayVersion")}".Trim());
        Add(items, "Windows", "Build", key.GetValue("UBR") is { } ubr ? $"{build}.{ubr}" : build);
    }

    static void Add(List<StateItem> items, string group, string name, object? value)
    {
        var text = value?.ToString()?.Trim();
        if (!string.IsNullOrEmpty(text)) items.Add(new StateItem(group, name, text));
    }

    // ---- Memory -------------------------------------------------------------------------------

    public static void Memory(List<StateItem> items, List<MemoryStick> sticks)
    {
        if (sticks.Count == 0) return;
        Add(items, "Memory", "Total", Smbios.Gb(sticks.Sum(s => s.SizeMb)));
        Add(items, "Memory", "Sticks", sticks.Count.ToString(CultureInfo.InvariantCulture));
        // The speed the memory is running at. A memory profile (EXPO, XMP) being switched on or off shows here.
        Add(items, "Memory", "Running speed", string.Join(", ", sticks.Select(s => s.ConfiguredMhz).Distinct().Select(m => m + " MHz")));
        Add(items, "Memory", "Rated speed", string.Join(", ", sticks.Select(s => s.RatedMhz).Distinct().Select(m => m + " MHz")));
        var n = 0;
        foreach (var s in sticks)
        {
            n++;
            var slot = s.Slot.Length > 0 ? s.Slot : "Slot " + n;
            Add(items, "Memory", slot, $"{Smbios.Gb(s.SizeMb)} {s.Type} {s.PartNumber}".Trim());
        }
    }

    // ---- Graphics cards (present ones only) ---------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    struct DevInfoData { public uint Size; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DevInfoData data, uint property,
        out uint type, byte[] buffer, uint size, out uint required);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    const uint PresentOnly = 0x2;     // DIGCF_PRESENT
    const uint DriverKeyProperty = 9; // SPDRP_DRIVER: the device's key under Control\Class
    const uint EnumeratorProperty = 0x16; // SPDRP_ENUMERATOR_NAME: what the device is connected through (PCI, USB, ROOT...)
    static readonly IntPtr Invalid = new(-1);

    static void Graphics(List<StateItem> items)
    {
        var displayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        var set = SetupDiGetClassDevsW(ref displayClass, null, IntPtr.Zero, PresentOnly);
        if (set == Invalid) return;
        try
        {
            var data = new DevInfoData { Size = (uint)Marshal.SizeOf<DevInfoData>() };
            var buffer = new byte[1024];
            var cards = 0;
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                if (!SetupDiGetDeviceRegistryPropertyW(set, ref data, DriverKeyProperty, out _, buffer, (uint)buffer.Length, out var used))
                    continue;
                var driverKey = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length)).TrimEnd('\0');
                if (SetupDiGetDeviceRegistryPropertyW(set, ref data, EnumeratorProperty, out _, buffer, (uint)buffer.Length, out used)
                    && IsPassingAdapter(Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length)).TrimEnd('\0')))
                    continue;
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKey);
                if (key is null) continue;

                // Each card is known by its model, not by its place in Windows' list, so removing
                // one card doesn't make the others look changed.
                cards++;
                var model = key.GetValue("DriverDesc")?.ToString()?.Trim() is { Length: > 0 } m ? m : "Unknown model";
                var group = $"Graphics ({model})";
                for (var copy = 2; items.Any(x => x.Group == group); copy++) group = $"Graphics ({model} #{copy})";
                Add(items, group, "Driver version", key.GetValue("DriverVersion"));
                Add(items, group, "Driver date", key.GetValue("DriverDate"));
                var memory = key.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long q => q,
                    byte[] { Length: 8 } bytes => BitConverter.ToInt64(bytes),
                    _ => 0L,
                };
                if (memory > 0) Add(items, group, "Memory", Smbios.Gb(memory / (1024 * 1024)));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    // ---- Disks --------------------------------------------------------------------------------

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, uint inputSize,
        byte[] output, uint outputSize, out uint returned, IntPtr overlapped);

    const uint QueryProperty = 0x002D1400; // IOCTL_STORAGE_QUERY_PROPERTY
    const uint GetGeometry = 0x000700A0;   // IOCTL_DISK_GET_DRIVE_GEOMETRY_EX

    static void Disks(List<StateItem> items)
    {
        var found = 0;
        for (var n = 0; n < 32; n++)
        {
            // Access 0 asks only for the right to query the device, not to read or write the disk.
            // That is all a normal user is allowed, and all this needs.
            using var disk = CreateFileW($@"\\.\PhysicalDrive{n}", 0, 3 /* share read+write */, IntPtr.Zero,
                3 /* open existing */, 0, IntPtr.Zero);
            if (disk.IsInvalid) continue;

            var output = new byte[1024];
            if (!DeviceIoControl(disk, QueryProperty, new byte[12], 12, output, (uint)output.Length, out var got, IntPtr.Zero) || got < 32)
                continue;
            if (output[10] != 0) continue; // removable media (a USB stick or card reader), not a lasting disk
            if (ComesAndGoes(BitConverter.ToInt32(output, 28))) continue;

            // The descriptor gives offsets to the maker and model text. Its serial number offset (at 24) is never read.
            var model = $"{TextAt(output, BitConverter.ToInt32(output, 12))} {TextAt(output, BitConverter.ToInt32(output, 16))}".Trim();
            if (model.Length == 0) model = "Unknown model";

            var size = "";
            var geometry = new byte[256];
            if (DeviceIoControl(disk, GetGeometry, null, 0, geometry, (uint)geometry.Length, out got, IntPtr.Zero) && got >= 32)
                size = $" ({BitConverter.ToInt64(geometry, 24) / 1e9:0} GB)";

            found++;
            Add(items, "Disks", "Disk " + found, model + size);
        }
    }

    /// <summary>
    /// Disks that are plugged in and taken away as a matter of course, or aren't hardware at all:
    /// USB (7), memory cards (12, 13) and virtual disks (14, 15), by Windows' bus type numbers.
    /// Recording them would put "disk added" and "disk removed" on the timeline for every backup
    /// drive, where they'd be listed among the changes before a problem.
    /// </summary>
    public static bool ComesAndGoes(int busType) => busType is 7 or 12 or 13 or 14 or 15;

    /// <summary>
    /// Display adapters that are software, or come and go with a dock or a remote session: those
    /// Windows makes up itself (ROOT, SWD) and USB ones.
    /// </summary>
    public static bool IsPassingAdapter(string enumerator) =>
        enumerator.Equals("ROOT", StringComparison.OrdinalIgnoreCase)
        || enumerator.Equals("SWD", StringComparison.OrdinalIgnoreCase)
        || enumerator.Equals("USB", StringComparison.OrdinalIgnoreCase);

    static string TextAt(byte[] buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length) return "";
        var end = Array.IndexOf(buffer, (byte)0, offset);
        if (end < 0) end = buffer.Length;
        return Encoding.ASCII.GetString(buffer, offset, end - offset).Trim();
    }
}
