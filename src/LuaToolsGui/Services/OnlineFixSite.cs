using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace LuaToolsGui.Services;

/// <summary>
/// The fixes online-fix.me publishes itself, beside those of lua.tools and Ryuu. No account and no daily limit.
/// </summary>
/// <remarks>
/// Every game has a public folder with a "Fix Repair" subfolder that holds only the fix. There is no list of
/// games, so the folder is asked for by the game's name; when it has another name, the site's own search finds
/// it. The archives are RAR files with one public password, turned into a ZIP here so that applying and
/// reverting them is the same as for any other fix.
/// </remarks>
public sealed partial class OnlineFixSite
{
    public const string IdPrefix = "onlinefix:";
    public const string Label = "Online-Fix.me";

    private const string Uploads = "https://uploads.online-fix.me:2053/uploads/";
    private const string SearchUrl = "https://online-fix.me/index.php?do=search&subaction=search&story=";
    private const string ArchivePassword = "online-fix.me";
    private const long MaxArchiveBytes = 2L << 30, MaxUnpackedBytes = 8L << 30;

    /// <summary>Before asking again a site that failed.</summary>
    internal TimeSpan Pause { private get; init; } = TimeSpan.FromSeconds(1);

    private readonly HttpClient _http;
    private readonly object _gate = new();
    private readonly Dictionary<string, (long At, Task<List<DenuvoFix>?> Fixes)> _lookups = [];

    public OnlineFixSite() : this(AppHttp.Create(TimeSpan.FromSeconds(15))) { }

    internal OnlineFixSite(HttpClient http)
    {
        _http = http;
        _http.MaxResponseContentBufferSize = 4 << 20; // pages only: an archive is streamed
    }

    public static bool IsOnlineFix(string? fixId) =>
        fixId?.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>What a person reads for a fix the site no longer lists.</summary>
    internal static string TitleOf(string fixId) => Path.GetFileNameWithoutExtension(fixId[(fixId.LastIndexOf('/') + 1)..]);

    // ── Lookup ───────────────────────────────────────────────────────

    /// <summary>The game's fixes, empty when the site has none or fails. Null when it takes longer than
    /// <paramref name="patience"/>: the lookup goes on, and a later call gets its answer.</summary>
    public async Task<List<DenuvoFix>?> FindAsync(string? gameName, TimeSpan patience)
    {
        var folders = FolderNames(gameName);
        if (folders.Count == 0) return [];
        Task<List<DenuvoFix>?> lookup;
        lock (_gate)
        {
            // An answer holds for 10 minutes, and "none" for 2; a site that is down is not asked again for one.
            if (!_lookups.TryGetValue(folders[0], out var known) || Environment.TickCount64 - known.At >
                (!known.Fixes.IsCompletedSuccessfully || known.Fixes.Result is { Count: > 0 } ? 600_000 : known.Fixes.Result is null ? 60_000 : 120_000))
                _lookups[folders[0]] = known = (Environment.TickCount64, Task.Run(async () =>
                {
                    // One bad answer is not the site being down.
                    if (await LookUpAsync(folders) is { } first) return first;
                    await Task.Delay(Pause);
                    return await LookUpAsync(folders);
                }));
            lookup = known.Fixes;
        }
        return await Task.WhenAny(lookup, Task.Delay(patience)) == lookup ? await lookup ?? [] : null;
    }

    /// <summary>Null when the site failed.</summary>
    private async Task<List<DenuvoFix>?> LookUpAsync(IReadOnlyList<string> folders)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        try
        {
            List<DenuvoFix>? found = null;
            foreach (string folder in folders)
                if ((found = await ListAsync(folder, ct)) is not null) break;
            if (found is null && await SearchFolderAsync(folders, ct) is { } other) found = await ListAsync(other, ct);
            return found ?? [];
        }
        catch (Exception ex)
        {
            PluginLog.Log($"{Label}: lookup failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>The folder names a game may have: the site drops the colon, and sometimes the apostrophe.</summary>
    internal static IReadOnlyList<string> FolderNames(string? gameName)
    {
        // No folder has the emoji some games carry in their name ("Pizza House Simulator\U0001F355").
        string name = Tidy(string.Concat(MarksRegex().Replace(gameName ?? "", "").Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
            is not (UnicodeCategory.OtherSymbol or UnicodeCategory.Surrogate or UnicodeCategory.Format) && c != '\uFE0F'))), plain = Tidy(name.Replace(':', ' '));
        return new[] { name, plain, Tidy(plain.Replace("'", "").Replace("\u2019", "")) }
            .Where(IsSegment).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static string Tidy(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>One folder or file name, never a path.</summary>
    private static bool IsSegment(string s) =>
        s.Length is > 0 and <= 150 && s is not "." and not ".." && s.IndexOfAny(['/', '\\', '?', '#']) < 0 && !s.Any(char.IsControl);

    private static string FolderUrl(string folder) => $"{Uploads}{Uri.EscapeDataString(folder)}/Fix%20Repair/";

    /// <summary>The Steam fixes in a game's folder; null when there is no such folder (the site answers 401).</summary>
    private async Task<List<DenuvoFix>?> ListAsync(string folder, CancellationToken ct)
    {
        using var res = await _http.SendAsync(Request(FolderUrl(folder)), ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return Parse(folder, await PageAsync(res, ct));
    }

    internal static List<DenuvoFix> Parse(string folder, string html)
    {
        var fixes = new List<DenuvoFix>();
        foreach (Match m in EntryRegex().Matches(html))
        {
            string name = Uri.UnescapeDataString(m.Groups[1].Value);
            if (!IsSteamFix(name)) continue;
            var about = new List<string>();
            if (m.Groups[3].Value.TrimEnd('M') is { Length: > 0 } mb && mb.All(char.IsAsciiDigit)) about.Add(mb + " MB");
            if (DateTime.TryParseExact(m.Groups[2].Value, "dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                about.Add(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            string title = Path.GetFileNameWithoutExtension(name);
            fixes.Add(new DenuvoFix
            {
                Id = $"{IdPrefix}{folder}/{name}",
                Title = title,
                Description = string.Join(" \u00b7 ", about),
                HasFix = true,
                FixFilename = title + ".zip",
                Tags = [RyuuFixes.ToTag("Online", null)],
            });
        }
        return fixes;
    }

    /// <summary>A whole archive with a fix for the Steam version. The site also has fixes for the Xbox app (GDK)
    /// and for other stores, which do not fit a Steam game.</summary>
    internal static bool IsSteamFix(string name)
    {
        if (!IsSegment(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (!name.Contains("fix", StringComparison.OrdinalIgnoreCase) || !ArchiveRegex().IsMatch(name) || PartRegex().IsMatch(name)) return false;
        var words = name.Split('_', '.', '-', ' ');
        return words.Contains("steam", StringComparer.OrdinalIgnoreCase)
            || !words.Any(w => w.ToLowerInvariant() is "gdk" or "xbox" or "uwp" or "egs" or "epic" or "gog");
    }

    /// <summary>Find the folder through the site's search. Only a page with exactly the game's name counts: the
    /// search for "Hollow Knight" returns Silksong.</summary>
    private async Task<string?> SearchFolderAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        var wanted = names.Select(Plain).Where(n => n.Length > 0).ToHashSet();
        if (wanted.Count == 0) return null;
        using var res = await _http.SendAsync(Request(SearchUrl + Uri.EscapeDataString(names[^1])), ct);
        res.EnsureSuccessStatusCode();
        foreach (Match m in ResultRegex().Matches(await PageAsync(res, ct)))
        {
            string title = WebUtility.HtmlDecode(m.Groups[2].Value);
            if (!wanted.Contains(Plain(title)) && !wanted.Contains(Plain(BracketsRegex().Replace(title, "")))) continue;
            using var page = await _http.SendAsync(Request(m.Groups[1].Value), ct);
            page.EnsureSuccessStatusCode();
            var link = FolderRegex().Match(await PageAsync(page, ct));
            string folder = link.Success ? Uri.UnescapeDataString(link.Groups[1].Value) : "";
            return IsSegment(folder) ? folder : null;
        }
        return null;
    }

    /// <summary>Only ASCII letters and digits: titles end in Russian ("... по сети").</summary>
    private static string Plain(string s) => string.Concat(s.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();

    /// <summary>The pages are windows-1251, which .NET does not know by itself; everything read here is ASCII.</summary>
    private static async Task<string> PageAsync(HttpResponseMessage res, CancellationToken ct) =>
        Encoding.Latin1.GetString(await res.Content.ReadAsByteArrayAsync(ct));

    private static HttpRequestMessage Request(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("BetterLuaTools");
        return req;
    }

    // ── Download ─────────────────────────────────────────────────────

    /// <summary>Download a fix as a ZIP. The site gives a file only to who comes from its folder, so that is
    /// opened first, as a browser does; its anonymous cookie is kept by the shared HTTP handler.</summary>
    public async Task<DownloadedFile> DownloadAsync(string fixId, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        try { return await FetchAsync(fixId, progress, ct); }
        // No network, a timeout or a stall is the site failing too: the copy of an earlier download stands
        // in only for an ApiException.
        catch (Exception ex) when (ex is not ApiException && !ct.IsCancellationRequested) { throw Failed(ex.Message); }
    }

    private async Task<DownloadedFile> FetchAsync(string fixId, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        int slash = fixId.LastIndexOf('/');
        string folder = slash > IdPrefix.Length ? fixId[IdPrefix.Length..slash] : "", name = fixId[(slash + 1)..];
        if (!IsOnlineFix(fixId) || !IsSegment(folder) || !IsSteamFix(name)) throw Failed("invalid fix");
        if (await ListAsync(folder, ct) is not { } listed || !listed.Any(f => f.Id == fixId)) throw Failed("not listed");

        using var req = Request(FolderUrl(folder) + Uri.EscapeDataString(name));
        req.Headers.Referrer = new Uri(FolderUrl(folder));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode) throw Failed($"HTTP {(int)res.StatusCode}");
        if (res.RequestMessage?.RequestUri?.Host != req.Headers.Referrer.Host) throw Failed("sent to another site");
        if (res.Content.Headers.ContentLength > MaxArchiveBytes) throw Failed("file too large");
        res.Content.Headers.ContentDisposition = null; // the name is the one that was listed
        var archive = await HttpFileDownloader.SaveResponseAsync(res, name, progress, ct);
        string zip = Path.ChangeExtension(archive.FilePath, ".fix.zip");
        bool done = false;
        try
        {
            await Task.Run(() => ToZip(archive.FilePath, zip, ct), ct);
            done = true;
            return new DownloadedFile(zip, Path.GetFileNameWithoutExtension(name) + ".zip");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Failed(ex.Message);
        }
        finally
        {
            try { File.Delete(archive.FilePath); } catch { /* swept later */ }
            if (!done) HttpFileDownloader.DeleteStaged(zip); // half a repack, up to gigabytes
        }
    }

    private static ApiException Failed(string detail)
    {
        PluginLog.Log($"{Label}: download failed: {detail}");
        return new ApiException($"{Label}: {Resources.Strings.Fixes_Toast_DownloadFailed_Body}");
    }

    /// <summary>Repack as ZIP. Where the files may go is decided when the fix is applied, as for every ZIP.</summary>
    internal static void ToZip(string archivePath, string zipPath, CancellationToken ct = default)
    {
        using var input = File.OpenRead(archivePath);
        using var archive = ArchiveFactory.OpenArchive(input, new ReaderOptions { Password = ArchivePassword, LeaveStreamOpen = true });
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        long total = 0;
        int files = 0;
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry()) Add(reader.Entry, reader.OpenEntryStream);
        }
        else
        {
            foreach (var entry in archive.Entries) Add(entry, entry.OpenEntryStream);
        }
        if (files == 0) throw new InvalidDataException("the archive is empty");

        void Add(IEntry entry, Func<Stream> open)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory) return;
            if (string.IsNullOrEmpty(entry.Key) || entry.IsSplitAfter || !string.IsNullOrEmpty(entry.LinkTarget))
                throw new InvalidDataException("the archive is incomplete or has links");
            using var source = open();
            using var target = zip.CreateEntry(entry.Key.Replace('\\', '/'), CompressionLevel.Fastest).Open();
            var buffer = new byte[81920];
            long size = 0;
            for (int read; (read = source.Read(buffer)) > 0; size += read)
            {
                ct.ThrowIfCancellationRequested();
                if ((total += read) > MaxUnpackedBytes) throw new InvalidDataException("the archive is too large");
                target.Write(buffer, 0, read);
            }
            if (size != entry.Size) throw new InvalidDataException("the archive is damaged");
            files++;
        }
    }

    [GeneratedRegex("[\u2122\u00ae\u00a9]")]
    private static partial Regex MarksRegex();

    // <a href="Name.rar">Name.rar</a>      15-Dec-2026 23:40     21M
    [GeneratedRegex("<a href=\"([^\"]+)\">[^<]*</a>[ \\t]*([^ \\t\\r\\n<]+ [^ \\t\\r\\n<]+)?[ \\t]*([^ \\t\\r\\n<]*)")]
    private static partial Regex EntryRegex();

    [GeneratedRegex("\\.(rar|zip|7z)$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveRegex();

    [GeneratedRegex("\\.part\\d+\\.", RegexOptions.IgnoreCase)]
    private static partial Regex PartRegex();

    [GeneratedRegex("<a[^>]+href=\"(https://online-fix\\.me/games/[^\"?#]+\\.html)\"[^>]*>\\s*<h2[^>]*>([^<]+)")]
    private static partial Regex ResultRegex();

    [GeneratedRegex("[(\\[][^)\\]]*[)\\]]")]
    private static partial Regex BracketsRegex();

    [GeneratedRegex("https://uploads\\.online-fix\\.me:2053/uploads/([^\"'/ <]+)/")]
    private static partial Regex FolderRegex();
}
