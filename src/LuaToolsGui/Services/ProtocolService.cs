using System.IO;
using Microsoft.Win32;

namespace LuaToolsGui.Services;

public static class ProtocolService
{
    private const string ProtocolName = "luatools";
    private const string CommandKey = $@"Software\Classes\{ProtocolName}\shell\open\command";

    // One file per link. A single shared file lost the first of two links opened close together.
    private static readonly string PendingDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuaToolsGui", "protocol-links");

    /// <summary>A link nobody picked up in this long belongs to a click the user has forgotten about.</summary>
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private static long _sequence;

    /// <summary>Where the original LuaTools leaves a link when it is started for one and finds us running.</summary>
    private static readonly string OriginalPendingFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "protocol_url.tmp");

    /// <summary>The original LuaTools, which most people already have installed.</summary>
    internal static readonly string OriginalExe = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuaTools", "current", "LuaTools.exe");

    /// <summary>Called again while running: the original LuaTools takes the links back every time it is
    /// started, even when it finds us open and leaves at once.</summary>
    public static void Register()
    {
        try
        {
            string exePath = Environment.ProcessPath ?? "";
            string? current;
            using (var existing = Registry.CurrentUser.OpenSubKey(CommandKey))
                current = existing?.GetValue("") as string;
            if (!ShouldRegister(exePath, current, IsPortableCopy(exePath), File.Exists)) return;
            if (current != CommandFor(exePath)) SetHandler(exePath);
        }
        catch { }
    }

    private static void SetHandler(string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(CommandKey);
        key.SetValue("", CommandFor(exePath));

        using var protoKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProtocolName}");
        protoKey.SetValue("", "URL:LuaTools Protocol");
        protoKey.SetValue("URL Protocol", "");
    }

    /// <summary>On uninstall: links must not keep pointing at a program that is gone, so they go back to the
    /// original LuaTools when it is installed. Leaves the handler alone when another copy owns it.</summary>
    public static void Unregister()
    {
        try
        {
            string? current;
            using (var existing = Registry.CurrentUser.OpenSubKey(CommandKey))
                current = existing?.GetValue("") as string;
            if (!SamePath(ExeOf(current), Environment.ProcessPath)) return;
            if (File.Exists(OriginalExe)) SetHandler(OriginalExe);
            else
                Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProtocolName}", throwOnMissingSubKey: false);
        }
        catch { }
    }

    internal static string CommandFor(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>
    /// An installed copy always takes the links. A portable one takes them only when nobody else that
    /// still exists has them: trying the zip out must not take the links away from the installed program,
    /// which would leave them broken once the extracted folder is deleted.
    /// </summary>
    internal static bool ShouldRegister(string exePath, string? currentCommand, bool portable, Func<string, bool> exists)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        if (!portable) return true;
        return ExeOf(currentCommand) is not { } owner || SamePath(owner, exePath) || !exists(owner);
    }

    /// <summary>The program in a registered open command: the quoted part, or the first word.</summary>
    internal static string? ExeOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string text = command.Trim();
        if (text[0] == '"')
        {
            int end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        int space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }

    private static bool SamePath(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The portable zip carries a ".portable" marker in the folder above "current".</summary>
    internal static bool IsPortableCopy(string exePath)
    {
        string? dir = Path.GetDirectoryName(exePath);
        string? parent = dir is null ? null : Path.GetDirectoryName(dir);
        return (dir is not null && File.Exists(Path.Combine(dir, ".portable")))
            || (parent is not null && File.Exists(Path.Combine(parent, ".portable")));
    }

    public static (string? Action, long? AppId, bool Silent) Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return (null, null, false);
        Uri uri;
        try { uri = new Uri(url); }
        catch { return (null, null, false); }

        if (!uri.Scheme.Equals(ProtocolName, StringComparison.OrdinalIgnoreCase))
            return (null, null, false);

        string action = uri.Authority.ToLowerInvariant();
        if (action is not ("game" or "install" or "manage" or "fix"))
            return (null, null, false);

        // Browsers may add a trailing slash.
        string id = uri.AbsolutePath.Trim('/');

        // luatools://install/silent/<appid> → run the install headless (tray only + a balloon when done).
        bool silent = false;
        if (action == "install" && id.StartsWith("silent/", StringComparison.OrdinalIgnoreCase))
        {
            silent = true;
            id = id["silent/".Length..];
        }

        if (!SteamAppId.TryParse(id, out long appId)) return (null, null, false);

        return (action, appId, silent);
    }

    /// <summary>Leave a link for the running instance. Every call keeps its own file.</summary>
    public static void WritePending(string url) => WritePending(url, PendingDir, DateTime.UtcNow);

    /// <summary>Links left by other instances, oldest first. Each one is handed out once.</summary>
    public static IReadOnlyList<string> TakePending() =>
        [.. TakePending(PendingDir, DateTime.UtcNow), .. TakeFromOriginal(OriginalPendingFile, DateTime.UtcNow)];

    internal static IReadOnlyList<string> TakeFromOriginal(string file, DateTime utcNow)
    {
        try
        {
            if (!File.Exists(file)) return [];
            bool stale = utcNow - File.GetLastWriteTimeUtc(file) > PendingLifetime;
            string url = File.ReadAllText(file).Trim();
            File.Delete(file);
            return stale || url.Length == 0 ? [] : [url];
        }
        catch { return []; }
    }

    internal static void WritePending(string url, string dir, DateTime utcNow)
    {
        try
        {
            Directory.CreateDirectory(dir);
            // The name carries the order; pid and counter keep simultaneous writers apart.
            string name = $"{utcNow.Ticks:D20}-{Environment.ProcessId}-{Interlocked.Increment(ref _sequence):D6}";
            string tmp = Path.Combine(dir, name + ".tmp");
            File.WriteAllText(tmp, url);
            File.Move(tmp, Path.Combine(dir, name + ".url")); // appears whole or not at all
        }
        catch { }
    }

    internal static IReadOnlyList<string> TakePending(string dir, DateTime utcNow)
    {
        var links = new List<string>();
        try
        {
            if (!Directory.Exists(dir)) return links;
            foreach (string path in Directory.GetFiles(dir, "*.url").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                try
                {
                    string url = File.ReadAllText(path).Trim();
                    File.Delete(path); // only a link that is gone from disk is handed out, so none runs twice
                    if (url.Length == 0 || IsStale(path, utcNow)) continue;
                    links.Add(url);
                }
                catch { /* in use: the next signal or start picks it up */ }
            }
        }
        catch { }
        return links;
    }

    private static bool IsStale(string path, DateTime utcNow) =>
        long.TryParse(Path.GetFileName(path).Split('-')[0], out long ticks)
        && utcNow.Ticks - ticks > PendingLifetime.Ticks;
}
