using System.IO;
using Microsoft.Win32;

namespace LuaToolsGui.Services;

/// <summary>The "start with Windows" entry (HKCU ...\Run). The original LuaTools uses the same name and the
/// same setting.</summary>
internal static class AutostartEntry
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LuaTools";

    // --minimized: start silently in the tray on sign-in so it just serves the local backend
    // (127.0.0.1:6767) for the Steam plugin without stealing focus.
    private static string Command(string exe) => $"\"{exe}\" --minimized";

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null || Environment.ProcessPath is not { } exe) return;
            if (on) key.SetValue(ValueName, Command(exe));
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* registry write blocked. Setting is still saved, just not applied this run */ }
    }

    /// <summary>An entry made by the original LuaTools, or by a portable copy that was moved, starts that one
    /// although Settings shows this program's switch on. An entry the person removed is not made again, and a
    /// portable copy being tried does not take it from an installed program.</summary>
    public static void PointHere()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is string now && Environment.ProcessPath is { } exe && Redirected(now, exe) is { } command
                && ProtocolService.ShouldRegister(exe, $"\"{ExeOf(now)}\"", ProtocolService.IsPortableCopy(exe), File.Exists))
                key.SetValue(ValueName, command);
        }
        catch { /* registry write blocked */ }
    }

    /// <summary>Uninstalling: the entry would point at a program that is gone.</summary>
    public static void RemoveIfOurs()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is string now && Environment.ProcessPath is { } exe && Points(now, exe))
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* registry write blocked */ }
    }

    /// <summary>The command this entry should have, or null when it is fine or is not a LuaTools.</summary>
    internal static string? Redirected(string now, string exe) =>
        !Points(now, exe) && Path.GetFileName(ExeOf(now)).Equals("LuaTools.exe", StringComparison.OrdinalIgnoreCase)
            ? Command(exe) : null;

    internal static bool Points(string command, string exe) => ExeOf(command).Equals(exe, StringComparison.OrdinalIgnoreCase);

    private static string ExeOf(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"')) return command[1..].Split('"')[0];
        int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? command : command[..(end + 4)];
    }
}
