using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace LuaToolsGui.Services;

/// <summary>Outcome of installing a downloaded artifact into Steam.</summary>
public record InstallResult(bool LuaInstalled, int ManifestCount, IReadOnlyList<string> Failed, string? Error)
{
    public bool AnyFailed => Failed.Count > 0 || Error is not null;
    public static InstallResult Fail(string error) => new(false, 0, [], error);
}

/// <summary>
/// Installs downloaded lua/manifest files into Steam: &lt;appid&gt;.lua → config\stplug-in,
/// *.manifest → depotcache. Best-effort per file (a locked file doesn't abort the rest).
///
/// Note the asymmetry, it is not a typo: stplug-in is under config (it is SteamTools'), depotcache is
/// NOT (it is Steam's own, a sibling of steamapps). See <c>SteamService.DepotCacheDir</c>.
///
/// When the "Auto Update Apps" setting is on (default), setManifestid() lines in the lua are
/// commented out so the app isn't pinned to a version and Steam keeps it updated. When off, the
/// lua is installed as-is (manifest pins intact). Manifest files are copied either way.
/// </summary>
public partial class LuaInstaller(SteamService steam, SettingsService settings, CacheService cache, LuaVault vault)
{
    private bool AutoUpdate => settings.AutoUpdateApps;

    /// <summary>Raised (with the appid) whenever a lua is successfully installed, via any path (plugin,
    /// drag-drop, Add page, Fixes). The UI subscribes to refresh the library live. May fire on a
    /// background thread, so handlers must marshal to the UI thread.</summary>
    public event Action<long>? Installed;

    /// <summary>Raised (with the appid) when a game was taken out, from Steam or from the Manage page. Same
    /// threading as <see cref="Installed"/>.</summary>
    public event Action<long>? Removed;

    /// <summary>Take a game out: its lua, a switched-off copy of it, and its "recently added" entry. Steam
    /// notices by itself. Returns the files deleted; throws when one cannot be.</summary>
    public IReadOnlyList<string> Remove(long appId)
    {
        try { cache.RemoveLoadedAppId(appId); } catch { /* the notification is cosmetic */ }
        // A build-named lua left there would keep the game in Steam. Its build stays in the vault.
        IReadOnlyList<string> loose;
        try { loose = vault.StoreLooseBuildLuas(appId); } catch { loose = []; /* the vault is a convenience */ }
        IReadOnlyList<string> deleted = steam.StPlugInDir is { } dir ? [.. loose, .. DeleteLuas(dir, appId)] : [];
        if (deleted.Count > 0)
            try { Removed?.Invoke(appId); } catch { /* a subscriber must not undo a removal */ }
        return deleted;
    }

    internal static IReadOnlyList<string> DeleteLuas(string stPlugInDir, long appId)
    {
        var deleted = new List<string>();
        if (!Directory.Exists(stPlugInDir)) return deleted;
        // By number, not by name: a hand-named 0220.lua is game 220 too, for Steam and for every list here.
        foreach (string path in Directory.GetFiles(stPlugInDir, "*.lua*"))
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name[..^9];
            if (!name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
                || !long.TryParse(name[..^4], out long id) || id != appId) continue;
            AtomicFile.AllowReplace(path);
            File.Delete(path);
            deleted.Add(path);
        }
        return deleted;
    }

    // "386940_18234567.lua" → "18234567". A plain "386940.lua" has no build id → null.
    [GeneratedRegex(@"^\s*\d+_(\d+)\s*$")]
    private static partial Regex BuildIdRegex();

    /// <summary>
    /// The Steam build id a lua file name declares (&lt;appid&gt;_&lt;buildid&gt;.lua), or null for a plain
    /// &lt;appid&gt;.lua. This is the ONLY place build identity comes from. The file name, whether that's a
    /// staged download (which keeps the server's Content-Disposition name) or an entry inside a zip.
    /// </summary>
    public static string? BuildIdFromFileName(string path)
    {
        var m = BuildIdRegex().Match(Path.GetFileNameWithoutExtension(path));
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// A lua named &lt;appid&gt;_&lt;buildid&gt;.lua must keep its manifest pins, even with "Auto Update Apps"
    /// on. Those pins ARE the build. Installing it de-pinned would hand the user whatever version Steam
    /// ships today while calling it the build they picked. Same reasoning as a Denuvo fix's forceLocked.
    /// </summary>
    private static bool KeepPinsFor(string? buildId, bool forceLocked) => forceLocked || buildId is not null;

    /// <summary>
    /// Store what was just written to stplug-in. Called with the INSTALLED file (not the staged source) so
    /// the stored bytes are exactly what Steam reads, which is what makes this variant resolve as the
    /// active one.
    ///
    /// <para>
    /// A build lua (<c>&lt;appid&gt;_&lt;buildid&gt;.lua</c>) is captured as its own variant. Those
    /// accumulate, that's the point of the switcher. A plain lua instead re-points the single Default slot
    /// via <see cref="LuaVault.SyncDefaultFromLive"/>: capturing it would append a second "default" row
    /// every time a game was re-added from a different generator, which is exactly the bug this replaced.
    /// </para>
    /// </summary>
    private void CaptureInstalled(long appId, string installedPath, string? buildId, string? source)
    {
        try
        {
            // The file an unsaved edit lived in was just replaced: nothing is left to save back.
            vault.SetEditBase(appId, null);
            vault.StoreLooseBuildLuas(appId); // beside the new lua, its pins would win
            if (buildId is not null)
                vault.Capture(appId, installedPath, LuaVariantKind.Build, buildId, source);
            else
                vault.SyncDefaultFromLive(appId);
        }
        catch { /* the vault is a convenience. A hiccup here must never fail an install */ }
    }

    /// <summary>Record a just-installed appid in the "recently added" list (cache.json's LoadedAppIds), so
    /// the store-page plugin can surface it in the "games added since last Steam restart" popup. Best-effort.
    /// A caching hiccup must never fail an install. Also fires <see cref="Installed"/> so the app's own
    /// Home/Manage library views refresh (this is the single chokepoint every lua install passes through).</summary>
    private void RecordLoaded(long appId)
    {
        try { cache.AddLoadedAppId(appId); }
        catch { /* the notification is cosmetic */ }
        // Big Picture mod: the appinfo shard the running client cached around this add makes Steam's
        // BuildDepotDependency return 0 depots at the next start ("Invalid content configuration").
        // Drop it so the restarted client refetches fresh appinfo (see SteamAppInfoCache).
        try { SteamAppInfoShardCache.Invalidate(steam.EffectivePath, appId); }
        catch { /* cache invalidation is best-effort */ }
        try { Installed?.Invoke(appId); }
        catch { /* a subscriber blowing up must never fail an install */ }
    }

    /// <summary>Post-install bookkeeping for a lua written outside <see cref="InstallLua"/> (e.g. a luavault
    /// fallback copied straight into stplug-in): records the appid for the popup, invalidates the appinfo
    /// shard and raises <see cref="Installed"/>.</summary>
    public void NotifyExternalLuaInstalled(long appId)
    {
        try { vault.SetEditBase(appId, null); } catch { /* the vault is a convenience */ }
        RecordLoaded(appId);
    }

    // setManifestid(depot, "manifestid", ...). Pins a depot to a fixed version. Commenting it out
    // (and skipping the .manifest) lets Steam fetch the latest, so the app auto-updates.
    [GeneratedRegex(@"^(\s*)(setManifestid\s*\()", RegexOptions.IgnoreCase)]
    private static partial Regex SetManifestLineRegex();

    /// <summary>Comment out every (uncommented) setManifestid line so the app isn't version-pinned.</summary>
    private static string CommentOutManifestPins(string lua)
    {
        var lines = lua.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("--")) continue; // already commented
            // Preserve the original leading whitespace, insert "-- " before setManifestid.
            lines[i] = SetManifestLineRegex().Replace(lines[i], "$1-- $2");
        }
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Write a lua to <paramref name="dest"/>. Comments out manifest pins when AutoUpdate is on, UNLESS
    /// <paramref name="forceLocked"/> is set (Denuvo fixes must stay version-pinned → keep setManifestid).
    /// </summary>
    private void WriteLua(string sourceLuaPath, string dest, bool forceLocked = false)
    {
        AtomicFile.AllowReplace(dest);
        if (AutoUpdate && !forceLocked)
        {
            bool ansi = LuaEditor.IsAnsi(File.ReadAllBytes(sourceLuaPath));
            string lua = LuaEditor.ReadText(sourceLuaPath);
            AtomicFile.WriteAllBytes(dest, LuaEditor.ToBytes(CommentOutManifestPins(lua), ansi));
        }
        else
        {
            AtomicFile.Copy(sourceLuaPath, dest);
        }
        StampNow(dest);
    }

    /// <summary>Path of the already-installed &lt;appid&gt;.lua in stplug-in, or null.</summary>
    public string? LuaPath(long appId) =>
        steam.StPlugInDir is { } dir ? Path.Combine(dir, $"{appId}.lua") : null;

    /// <summary>The live lua went back to an earlier content. Not a new add: no "recently added" entry.</summary>
    public void NotifyLuaRestored(long appId)
    {
        try { SteamAppInfoShardCache.Invalidate(steam.EffectivePath, appId); } catch { /* best-effort */ }
        try { Installed?.Invoke(appId); } catch { /* a subscriber must not undo a restore */ }
    }

    public string? ReadInstalledLua(long appId)
    {
        string? dir = steam.StPlugInDir;
        if (dir is null) return null;
        string path = Path.Combine(dir, $"{appId}.lua");
        return File.Exists(path) ? path : null;
    }

    /// <summary>Copy a bare &lt;appid&gt;.lua into stplug-in (overwrites). Used for DLC unlocks.
    /// <paramref name="forceLocked"/> keeps manifest pins (for Denuvo fixes). The build id is read from
    /// <paramref name="luaPath"/>'s own name, so a &lt;appid&gt;_&lt;buildid&gt;.lua is vaulted as that build.</summary>
    public InstallResult InstallLua(string luaPath, long appId, bool forceLocked = false, string? source = null)
    {
        string? dir = steam.StPlugInDir;
        if (dir is null) return InstallResult.Fail(Resources.Strings.Err_SteamNotFound);

        try
        {
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, $"{appId}.lua");
            string? buildId = BuildIdFromFileName(luaPath);
            if (IsWebAnswer(luaPath))
                return InstallResult.Fail(string.Format(Resources.Strings.Err_OpenDownloadFailed, Path.GetFileName(dest)));

            WriteLua(luaPath, dest, KeepPinsFor(buildId, forceLocked));
            CaptureInstalled(appId, dest, buildId, source); // exactly what Steam now reads → the active build
            RecordLoaded(appId);
            return new InstallResult(LuaInstalled: true, ManifestCount: 0, Failed: [], Error: null);
        }
        catch (Exception ex)
        {
            return InstallResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Stamp a freshly-installed file's timestamps to "now". File.Copy/extract carries the source's
    /// timestamps (and NTFS tunneling can preserve an old CreationTime when overwriting), so without
    /// this a just-added lua can show a months-old "Added" date. Best-effort.
    /// </summary>
    private static void StampNow(string path)
    {
        try
        {
            // A copy of a read-only file is read-only too, and could not be updated or removed.
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            var now = DateTime.Now;
            File.SetCreationTime(path, now);
            File.SetLastWriteTime(path, now);
        }
        catch { /* timestamp is cosmetic, never fail an install over it */ }
    }

    /// <summary>
    /// Every installed game lua in stplug-in, as (appid, full path). Skips non-numeric names
    /// (Steamtools.lua etc.). Shared by the Manage and Builds pages so the scan rule lives in one place.
    /// </summary>
    public static IEnumerable<(long AppId, string Path)> EnumerateInstalled(string stPlugInDir)
    {
        if (!Directory.Exists(stPlugInDir)) yield break;
        foreach (string path in Directory.EnumerateFiles(stPlugInDir, "*.lua"))
            if (long.TryParse(Path.GetFileNameWithoutExtension(path), out long appId))
                yield return (appId, path);
    }

    /// <summary>True if the path is a file type we know how to install (.lua, .manifest, .zip).</summary>
    public static bool IsInstallable(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".lua", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".manifest", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The appid a dropped .lua/.zip represents, taken from the leading digits of its file name.
    /// Tolerates the browser's duplicate suffix and similar, e.g. "3768760 (1).lua" → 3768760.
    /// </summary>
    public static long? AppIdFromFileName(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var m = Regex.Match(stem, @"^\s*(\d+)");
        return m.Success && long.TryParse(m.Groups[1].Value, out long id) ? id : null;
    }

    /// <summary>
    /// Resolve the appid for a dropped .zip: the zip's own filename if numeric, else the numeric name
    /// of the .lua entry inside it (e.g. a zip containing 480.lua). Null if neither yields an appid.
    /// </summary>
    public static long? AppIdForZip(string zipPath)
    {
        if (AppIdFromFileName(zipPath) is { } fromName) return fromName;
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
                // AppIdFromFileName (leading digits) rather than a whole-name parse, so a build-named
                // entry like "386940_18234567.lua" still resolves to 386940.
                if (entry.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) &&
                    AppIdFromFileName(entry.Name) is { } id)
                    return id;
        }
        catch { /* unreadable zip. Caller handles null */ }
        return null;
    }

    /// <summary>
    /// Install a loose .lua file by its filename appid (&lt;appid&gt;.lua → stplug-in). The .lua at
    /// <paramref name="luaPath"/> may have any name; it's copied as &lt;appid&gt;.lua.
    /// </summary>
    public InstallResult InstallLuaFile(string luaPath, long appId, bool forceLocked = false, string? source = null) =>
        InstallLua(luaPath, appId, forceLocked, source);

    /// <summary>Copy a loose .manifest into depotcache, keeping its (depot_manifest).manifest name.</summary>
    public InstallResult InstallManifestFile(string manifestPath)
    {
        string? dir = steam.DepotCacheDir;
        if (dir is null) return InstallResult.Fail(Resources.Strings.Err_SteamNotFound);
        try
        {
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, Path.GetFileName(manifestPath));
            // Content-addressed name → identical bytes if it already exists. Skip (counts as installed)
            // rather than overwrite, which would needlessly fail when Steam has the file open.
            if (!File.Exists(dest))
            {
                AtomicFile.Copy(manifestPath, dest);
                StampNow(dest);
            }
            return new InstallResult(LuaInstalled: false, ManifestCount: 1, Failed: [], Error: null);
        }
        catch (Exception ex)
        {
            return InstallResult.Fail(ex.Message);
        }
    }

    /// <summary>The luas of an archive that belong to a game: the ones named after it, or a freely named one
    /// when there is no doubt about it.</summary>
    internal static IReadOnlyList<ZipArchiveEntry> LuasFor(ZipArchive archive, long appId)
    {
        var all = archive.Entries.Where(e => e.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
        var own = all.Where(e => AppIdFromFileName(e.Name) == appId).ToList();
        if (own.Count > 0 || all.Count == 1) return own.Count > 0 ? own : all;
        // Several, none named after the game: only one that adds it can be the right one.
        var adds = all.Where(e =>
        {
            try
            {
                using var reader = new StreamReader(e.Open());
                return Regex.IsMatch(reader.ReadToEnd(), $@"^\s*addappid\s*\(\s*{appId}\s*[,)]",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException) { return false; } // damaged
        }).ToList();
        return adds.Count == 1 ? adds : [];
    }

    /// <summary>An error page or a JSON answer sent in place of the file. No lua starts like that.</summary>
    internal static bool IsWebAnswer(string path)
    {
        using var reader = new StreamReader(path);
        int c;
        while ((c = reader.Read()) >= 0)
            if (!char.IsWhiteSpace((char)c)) return c is '<' or '{';
        return true; // nothing at all
    }

    /// <summary>
    /// Extract a manifest zip into Steam: the .lua → stplug-in (renamed to &lt;appid&gt;.lua),
    /// every *.manifest → depotcache. Zips may carry no manifests. That's fine. Best-effort.
    /// <paramref name="forceLocked"/> keeps manifest pins (for Denuvo fixes).
    /// </summary>
    public InstallResult InstallZip(string zipPath, long appId, bool forceLocked = false, string? source = null)
    {
        string? plugDir = steam.StPlugInDir;
        string? depotDir = steam.DepotCacheDir;
        if (plugDir is null || depotDir is null)
            return InstallResult.Fail(Resources.Strings.Err_SteamNotFound);

        ZipArchive archive;
        try { archive = ZipFile.OpenRead(zipPath); }
        catch (Exception ex) { return InstallResult.Fail(string.Format(Resources.Strings.Err_OpenDownloadFailed, ex.Message)); }

        bool luaInstalled = false;
        int manifestCount = 0;
        var failed = new List<string>();

        using (archive)
        {
            try { Directory.CreateDirectory(plugDir); } catch { /* reported per-file below */ }
            try { Directory.CreateDirectory(depotDir); } catch { }

            var luas = LuasFor(archive, appId);
            // Its manifests alone would be reported as an added game that never shows up.
            if (luas.Count == 0 && archive.Entries.Any(e => e.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)))
                return InstallResult.Fail(Resources.Strings.Add_Err_Download);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // skip directory entries

                string name = entry.Name;
                bool isLua = name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
                bool isManifest = name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase);
                if (!isLua && !isManifest) continue; // ignore anything else
                if (isLua && !luas.Contains(entry)) continue; // another game's: it would replace this one's

                // The lua is forced to <appid>.lua; manifests keep their (depot_manifest) name.
                string dest = isLua
                    ? Path.Combine(plugDir, $"{appId}.lua")
                    : Path.Combine(depotDir, name);

                // Manifest filenames are content-addressed (the id is a hash of the content), so an
                // existing complete one is byte-identical. Skip it. Avoids needless work and, importantly,
                // the "file in use" failure when Steam is running and already has that manifest open.
                // Another length means a damaged extraction left it there: replace it.
                if (isManifest && File.Exists(dest) && new FileInfo(dest).Length == entry.Length)
                {
                    manifestCount++;
                    continue;
                }

                try
                {
                    if (isLua)
                    {
                        // Extract to a temp file, then write the (possibly manifest-stripped) lua.
                        string tmp = Path.Combine(Path.GetTempPath(), $"luatools_{Guid.NewGuid():N}.lua");
                        try
                        {
                            entry.ExtractToFile(tmp, overwrite: true);
                            // The ENTRY name is what carries the build id ("386940_18234567.lua"); `dest`
                            // has already been flattened to <appid>.lua above, so it can't be read from there.
                            string? buildId = BuildIdFromFileName(name);

                            WriteLua(tmp, dest, KeepPinsFor(buildId, forceLocked));
                            CaptureInstalled(appId, dest, buildId, source);
                            luaInstalled = true;
                            RecordLoaded(appId);
                        }
                        finally { try { File.Delete(tmp); } catch { /* best effort */ } }
                    }
                    else
                    {
                        // Beside the destination first: a bad archive or a full disk must not leave half
                        // a manifest under the real name.
                        string staged = Path.Combine(depotDir, $".luatools-{Guid.NewGuid():N}.tmp");
                        try
                        {
                            entry.ExtractToFile(staged);
                            if (new FileInfo(staged).Length != entry.Length)
                                throw new InvalidDataException("ZIP entry is shorter or longer than declared.");
                            AtomicFile.Replace(staged, dest);
                        }
                        finally { try { File.Delete(staged); } catch { /* best effort */ } }
                        StampNow(dest);
                        manifestCount++;
                    }
                }
                catch
                {
                    failed.Add(name); // e.g. file locked because Steam is running
                }
            }
        }

        return new InstallResult(luaInstalled, manifestCount, failed, Error: null);
    }
}
