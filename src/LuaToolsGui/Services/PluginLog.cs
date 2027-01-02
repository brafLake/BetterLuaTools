using System.IO;

namespace LuaToolsGui.Services;

/// <summary>Tiny thread-safe file logger for the Steam-plugin HTTP backend, so we can diagnose the
/// add flow without a console. Writes to %AppData%\LuaToolsGui\plugin-backend.log.</summary>
public static class PluginLog
{
    private static readonly object _lock = new();

    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuaToolsGui", "plugin-backend.log");

    /// <summary>The program stays on for weeks: past this the log starts over, keeping the previous one.</summary>
    internal const long MaxBytes = 1024 * 1024;

    public static void Log(string msg) => Append(FilePath, msg);

    internal static void Append(string path, string msg)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= MaxBytes) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never throw */ }
    }
}
