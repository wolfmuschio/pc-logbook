using Microsoft.Win32;

namespace PcLogbook;

/// <summary>
/// The sign-in entry: one line in the current user's own list of programs Windows starts at
/// sign-in, which runs a snapshot and exits. It is the one thing the app ever writes outside its
/// data folder, and only when asked to (<c>--signin on</c>). It needs no admin rights, affects
/// no other user, and <c>--signin off</c> removes it.
/// </summary>
static class SignIn
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "PcLogbook";

    /// <summary>The command Windows will run. A data folder is named only if it isn't the usual one.</summary>
    public static string Command(string exePath, string? dataFolder)
    {
        var command = $"\"{exePath}\" --snapshot";
        if (dataFolder is not null)
            command += $" --data \"{dataFolder.TrimEnd('\\', '/')}\""; // a backslash before the closing quote would swallow it
        return command;
    }

    public static string? Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) as string;
    }

    public static void On(string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    public static bool Off()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is null) return false;
        key.DeleteValue(ValueName, throwOnMissingValue: false);
        return true;
    }
}
