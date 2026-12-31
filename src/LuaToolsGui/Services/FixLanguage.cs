using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LuaToolsGui.Models;

namespace LuaToolsGui.Services;

/// <summary>
/// The language in <c>OnlineFix.ini</c>. An online fix answers the game's question for Steam's language by
/// itself, from its <c>Language=</c> line, and some fixes come with english there: the game then opens in
/// English whatever Steam is set to. A line that is commented out is left alone: that fix does not decide it.
/// </summary>
internal static partial class FixLanguage
{
    internal const string FileName = "OnlineFix.ini";

    // The first Language= inside [Main]. Comments start with # and do not match.
    [GeneratedRegex(@"(?<=^\s*\[Main\][^\n]*\n(?:(?!\s*\[)[^\n]*\n)*?[ \t]*Language[ \t]*=[ \t]*)[A-Za-z]+(?=[ \t]*\r?(?:\n|\z))",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Line();

    internal static string? In(string ini) => Line().Match(ini) is { Success: true } m ? m.Value.ToLowerInvariant() : null;

    internal static string With(string ini, string language) => Line().Replace(ini, language, 1);

    /// <summary>What to write, or null to leave the file as it is.</summary>
    /// <param name="now">What the file says.</param>
    /// <param name="ours">What we wrote last, null when we never did.</param>
    /// <param name="fresh">The fix was applied just now, so nobody has edited the file yet.</param>
    internal static string? Wanted(string? now, string? ours, string steam, bool fresh)
    {
        if (now is null || now == steam && ours == steam) return null;
        // Anything but our last word, or the english it came with, is the person's own choice.
        return fresh || now == steam || now == (ours ?? "english") ? steam : null;
    }

    /// <summary>Set the language of one applied fix. True when the file or its record changed.</summary>
    internal static async Task<bool> SyncAsync(string installDir, string recordPath, string steam, bool fresh,
        Func<long, Task<IReadOnlyCollection<string>?>> languagesOf)
    {
        var record = Downloads.ManifestJobFactory.ReadFixRecord(recordPath);
        if (record is null || record.PendingId is not null) return false;
        var entry = record.Files.FirstOrDefault(f => Path.GetFileName(f.RelativePath).Equals(FileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || Downloads.ManifestJobFactory.ResolveInside(installDir, entry.RelativePath) is not { } path || !File.Exists(path)) return false;

        // Byte for byte, whatever its encoding is.
        string ini = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        string? now = In(ini);
        if (Wanted(now, record.Language, steam, fresh) is not { } wanted) return false;
        // Not every game has every language, and what a game does with one it lacks is anybody's guess.
        if (await languagesOf(record.AppId) is not { } has || !has.Contains(wanted, StringComparer.OrdinalIgnoreCase)) return false;

        // The answer can take seconds, and the fix may have been reverted meanwhile: writing then would bring
        // back the file and a record without its backups.
        string applied = record.AppliedAt;
        record = Downloads.ManifestJobFactory.ReadFixRecord(recordPath);
        if (record is null || record.PendingId is not null || record.AppliedAt != applied || !File.Exists(path)
            || Encoding.Latin1.GetString(File.ReadAllBytes(path)) != ini
            || record.Files.FirstOrDefault(f => f.RelativePath == entry.RelativePath) is not { } current) return false;
        entry = current;

        if (now != wanted)
        {
            bool untouched = entry.HashAfter is not null && FileHash.Matches(path, entry.HashAfter);
            AtomicFile.WriteAllBytes(path, Encoding.Latin1.GetBytes(With(ini, wanted)));
            if (untouched) entry.HashAfter = FileHash.Sha256(path); // still ours, so a revert takes it back
        }
        record.Language = wanted;
        Downloads.ManifestJobFactory.WriteFixRecord(recordPath, record);
        return true;
    }
}
