using System.IO;

namespace LuaToolsGui.Services;

/// <summary>
/// Writes a file whole or not at all: the bytes go to a temp file beside it, which then takes its place.
/// A crash or a full disk halfway leaves the previous file untouched instead of a torn one. The temp name
/// is unique, so two writers cannot tear each other's either.
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string text) =>
        Write(path, tmp => File.WriteAllText(tmp, text));

    public static void WriteAllBytes(string path, byte[] bytes) =>
        Write(path, tmp => File.WriteAllBytes(tmp, bytes));

    public static void Copy(string source, string path) =>
        Write(path, tmp => File.Copy(source, tmp));

    /// <summary>Drop the read-only mark of a file that is ours to replace or delete. Windows refuses both.</summary>
    public static void AllowReplace(string path)
    {
        try
        {
            if (File.Exists(path) && File.GetAttributes(path) is var a && a.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
        }
        catch { /* the write that follows says why */ }
    }

    /// <summary>Move a finished file from the same folder over <paramref name="path"/>.</summary>
    public static void Replace(string tmp, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            // An antivirus or a backup may hold the file for a moment.
            catch (Exception ex) when (attempt < 6 && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    private static void Write(string path, Action<string> fill)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            fill(tmp);
            Replace(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* the original error matters more */ }
            throw;
        }
    }
}
