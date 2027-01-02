using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace LuaToolsGui.Services;

/// <summary>The line of a lua that carries a game's access code, in a bare lua or in the archive it came in.</summary>
internal static partial class AccessCode
{
    [GeneratedRegex(@"^[ \t\uFEFF]*addtoken\s*\(\s*(\d+)\s*,\s*""(\d+)""\s*\)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex LineRegex();

    /// <summary>The line written anew from its two numbers, so nothing else of the other file comes along.</summary>
    public static string? LineIn(string lua, long appId) =>
        LineRegex().Matches(lua).FirstOrDefault(m => m.Groups[1].Value == appId.ToString() && m.Groups[2].Value.Trim('0').Length > 0) is { } found
            ? $"addtoken({appId},\"{found.Groups[2].Value}\")" : null;

    /// <summary>The game's lua, or null when the file has none.</summary>
    public static string? ReadLua(string file, long appId)
    {
        if (!IsZip(file)) return LuaEditor.ReadText(file);
        using var zip = ZipFile.OpenRead(file);
        if (Entry(zip, appId) is not { } entry) return null;
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Adds the line at the end. What was there stays byte for byte.</summary>
    public static void Append(string file, long appId, string line)
    {
        byte[] added = Encoding.ASCII.GetBytes("\r\n" + line + "\r\n");
        if (!IsZip(file))
        {
            using var lua = new FileStream(file, FileMode.Append, FileAccess.Write);
            lua.Write(added);
            return;
        }
        using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
        using var stream = Entry(zip, appId)!.Open();
        stream.Seek(0, SeekOrigin.End);
        stream.Write(added);
    }

    private static ZipArchiveEntry? Entry(ZipArchive zip, long appId)
    {
        var luas = zip.Entries.Where(e => e.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
        return luas.FirstOrDefault(e => e.Name.Equals($"{appId}.lua", StringComparison.OrdinalIgnoreCase)) ?? (luas.Count == 1 ? luas[0] : null);
    }

    private static bool IsZip(string file)
    {
        using var s = File.OpenRead(file);
        return s.ReadByte() == 'P' && s.ReadByte() == 'K';
    }
}
