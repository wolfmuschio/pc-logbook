namespace PcLogbook;

/// <summary>
/// A change the user wrote down, because no log would show it: a cable, a BIOS setting, a moved
/// PC. Notes added together share a <paramref name="GroupId"/>, and the app keeps them together.
/// </summary>
sealed record Note(string Id, DateTime TimeUtc, string Title, string? Text, string Kind, string? GroupId)
{
    public static string NewId() => "n-" + Guid.NewGuid().ToString("N");
    public static string NewGroupId() => "g-" + Guid.NewGuid().ToString("N");
}

/// <summary>What the user did to an automatic entry: hid it, or attached a note to it. Such entries can't be edited.</summary>
sealed record Mark(string TargetId, bool Hidden, string? Text);

static class NoteKinds
{
    public const string Hardware = "Hardware";
    public const string BiosSetting = "BIOS setting";
    public const string WindowsSetting = "Windows setting";
    public const string Software = "Software";
    public const string Other = "Other";

    public static readonly string[] All = [Hardware, BiosSetting, WindowsSetting, Software, Other];
}
