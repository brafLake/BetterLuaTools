using System.Text;
using System.Text.RegularExpressions;

namespace LuaToolsGui.Services;

/// <summary>
/// Adds to a game's lua what a newer copy has and it lacks. The old bytes are kept as they are and the new
/// lines go at the end, so ids only the old file had, switched-off lines and version pins cannot be lost.
/// </summary>
internal static partial class DlcLuaMerge
{
    [GeneratedRegex(@"^(--[-\s]*)?(addappid|addtoken|setManifestid)\s*\(\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex LineRegex();

    [GeneratedRegex(@"^(\uFEFF?\s*)--[-\s]*(?=addappid\s*\(\s*(\d+))", RegexOptions.IgnoreCase)]
    private static partial Regex SwitchedOffRegex();

    /// <summary>Uncomment the addappid lines of <paramref name="ids"/>. Every other byte stays.</summary>
    public static byte[] SwitchOn(byte[] old, IReadOnlySet<long> ids)
    {
        if (ids.Count == 0) return old;
        bool ansi = LuaEditor.IsAnsi(old);
        var lines = (ansi ? Encoding.Latin1 : Encoding.UTF8).GetString(old).Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (SwitchedOffRegex().Match(lines[i]) is { Success: true } m
                && long.TryParse(m.Groups[2].Value, out long id) && ids.Contains(id)
                && LuaEditor.IsCode(lines[i][m.Length..]))
                lines[i] = m.Groups[1].Value + lines[i][m.Length..];
        return LuaEditor.ToBytes(string.Join('\n', lines), ansi);
    }

    /// <param name="old">The live file, byte for byte.</param>
    /// <param name="newText">The text of the copy just downloaded.</param>
    /// <param name="newLua">The same copy, parsed.</param>
    /// <param name="oldLua">The live file, parsed.</param>
    /// <param name="wanted">The DLC ids that are missing. Without at least one of them nothing changes.</param>
    /// <param name="skip">Ids never to add (depots of a DLC the person switched off).</param>
    /// <param name="commentPins">Comment out the pins of the added lines, as an install with auto-update does.</param>
    /// <returns>The new file and how many of the wanted DLCs it gained; null and 0 when it gains none.</returns>
    public static (byte[]? Bytes, int Added) Merge(
        byte[] old, LuaContents oldLua, string newText, LuaContents newLua,
        IReadOnlySet<long> wanted, IReadOnlySet<long> skip, bool commentPins)
    {
        var known = oldLua.Entries.Concat(oldLua.DisabledEntries).Select(e => e.Id).ToHashSet();
        var fresh = newLua.Entries.Select(e => e.Id).Where(id => !known.Contains(id) && !skip.Contains(id)).ToHashSet();
        int added = fresh.Count(wanted.Contains);
        if (added == 0) return (null, 0);

        var lines = new List<string>();
        foreach (string raw in newText.Split('\n'))
        {
            string line = raw.Trim();
            var m = LineRegex().Match(line);
            if (!m.Success || !long.TryParse(m.Groups[3].Value, out long id) || !fresh.Contains(id)) continue;
            bool commented = m.Groups[1].Success;
            bool isPin = m.Groups[2].Value.Equals("setManifestid", StringComparison.OrdinalIgnoreCase);
            if (commented && !isPin) continue; // the source itself switched it off
            lines.Add(!commented && isPin && commentPins ? "-- " + line : line);
        }

        string newline = Array.IndexOf(old, (byte)'\r') >= 0 ? "\r\n" : "\n";
        var tail = new StringBuilder();
        if (old.Length > 0 && old[^1] != (byte)'\n') tail.Append(newline);
        foreach (string line in lines) tail.Append(line).Append(newline);
        return ([.. old, .. Encoding.UTF8.GetBytes(tail.ToString())], added);
    }
}
