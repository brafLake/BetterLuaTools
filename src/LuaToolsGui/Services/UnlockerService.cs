using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaToolsGui.Models;

namespace LuaToolsGui.Services;

/// <summary>
/// Manages the mutually-exclusive Steam unlockers (BetterSteamTools / Custom). Only one is active at a
/// time. BST resolves its build from its update manifest, verifies files by sha256, and installs into
/// the Steam root; Custom downloads and verifies nothing, since the user owns those files. The active
/// mode persists in settings. (OpenSteamTools was retired; see <see cref="MigrateLegacyOstAsync"/>.)
/// </summary>
public class UnlockerService(SteamService steam, SettingsService settings, CacheService cache, GithubProxy gh)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // Cache of the update manifest / CloudRedirect release so re-opening the page doesn't refetch
    // (unauthenticated GitHub allows only 60 req/hr per IP). The "Check for updates" button forces a
    // fresh fetch (30s cooldown) for anyone who wants certainty sooner.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly Dictionary<UnlockerMode, (UpdateManifest manifest, DateTime fetchedAt)> _manifestCache = new();

    /// <summary>BetterSteamTools publishes its version + payload hash here instead of via the releases
    /// API. See <see cref="FetchUpdateManifestAsync"/>.</summary>
    private const string BstManifestUrl =
        "https://raw.githubusercontent.com/madoiscool/BetterSteamTools/refs/heads/updates/opensteamtool/latest.toml";

    public IReadOnlyList<ModeDefinition> Modes { get; } =
    [
        // Our fork of OpenSteamTool. The dll/zip identifiers stay the upstream "OpenSteamTool" names.
        // They're real download and file targets inherited from the fork, and renaming them breaks
        // install. Only the mode's DisplayName is the new brand.
        new(UnlockerMode.Bst, "BetterSteamTools",
            Description: Resources.Strings.Mode_Desc_Bst,
            Kind: ModeKind.Zip,
            Owner: "madoiscool", Repo: "BetterSteamTools",
            FixedTag: null,
            PlaceFiles: ["dwmapi.dll", "xinput1_4.dll", "OpenSteamTool.dll"],
            ZipAssetPattern: "OpenSteamTool-{version}-Release.zip",
            UpdateManifestUrl: BstManifestUrl),

        // Opt-out: the user installs and updates their own unlocker, and we place/verify nothing.
        new(UnlockerMode.Custom, Resources.Strings.Mode_Name_Custom,
            Description: Resources.Strings.Mode_Desc_Custom,
            Kind: ModeKind.Manual,
            Owner: "", Repo: "",
            FixedTag: null,
            PlaceFiles: [],
            ZipAssetPattern: null),
    ];

    private ModeDefinition Def(UnlockerMode mode) => Modes.First(m => m.Mode == mode);

    /// <summary>The currently-active mode (the last one installed/selected), or null if none yet. With no
    /// choice stored, our DLL in Steam is the answer: we put it there without asking. It is not written to
    /// the settings, which the original LuaTools reads too: after uninstalling, that DLL is gone.</summary>
    public UnlockerMode? SelectedMode =>
        Enum.TryParse(settings.SelectedMode, out UnlockerMode m) ? m
        : BetterLuaToolsBootstrap.IsPatchedBstInstalled(steam.EffectivePath) ? UnlockerMode.Bst
        : null;

    /// <summary>Short display name of the active mode for status UI; null if none selected/detected yet.</summary>
    public string? SelectedModeDisplayName =>
        SelectedMode is { } m ? Def(m).DisplayName : null;

    /// <summary>
    /// Make sure the active BST install is watching <c>config/stplug-in</c>, so luas written there
    /// hot-reload instead of needing a Steam restart.
    /// </summary>
    /// <remarks>
    /// The app no longer tells users to restart Steam after a lua change, because BST re-reads any
    /// directory listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c>. That makes this registration
    /// load-bearing rather than a nicety: previously it ran only inside <see cref="InstallAsync"/>, so a
    /// user who set their unlocker up outside this app got neither hot-reload nor restart advice.
    ///
    /// Safe to call repeatedly — the underlying edit is targeted, comment-preserving and append-only, and
    /// no-ops when the path is already present. Skipped for <c>Custom</c>, whose unlocker we know nothing
    /// about, and when no mode is selected — unless the DLL in Steam is ours: then somebody who came from a
    /// retired mode keeps their library without having to choose anything first.
    /// </remarks>
    public void EnsureLuaPathRegistered()
    {
        if (steam.EffectivePath is not { } root) return;
        if (SelectedMode is not UnlockerMode.Bst && !BetterLuaToolsBootstrap.IsPatchedBstInstalled(root)) return;
        try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }
    }

    // ── State query ─────────────────────────────────────────────────

    /// <summary>Query GitHub + local files → this mode's status. Returns Unknown on any failure/offline.
    /// Cached briefly unless <paramref name="forceRefresh"/>.</summary>
    public async Task<ModeState> GetStateAsync(UnlockerMode mode, bool forceRefresh = false, CancellationToken ct = default)
    {
        var def = Def(mode);
        bool active = SelectedMode == mode;

        // Custom: the user owns their files. Nothing to fetch, nothing to compare.
        if (def.Kind == ModeKind.Manual)
            return new ModeState(mode, ModeStatus.UserManaged, active, null);

        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return new ModeState(mode, ModeStatus.Unknown, active, null);

        // BST publishes version + payload hash in a raw-hosted manifest, no releases API call.
        var manifest = await FetchUpdateManifestAsync(def, forceRefresh, ct);
        if (manifest is null) return new ModeState(mode, ModeStatus.Unknown, active, null);
        // BetterLuaTools ships its own patched BetterSteamTools (v1.1.1-btl, hot-add). The upstream
        // manifest hash will never match that build; reporting UpdateAvailable here would offer to
        // overwrite the patched DLLs with the official release. Treat our build as current.
        if (mode == UnlockerMode.Bst && BetterLuaToolsBootstrap.IsPatchedBstInstalled(root))
            return new ModeState(mode, ModeStatus.UpToDate, active, manifest.Version);
        return new ModeState(mode, ManifestStatus(manifest, root), active, manifest.Version);
    }

    /// <summary>
    /// Status for a manifest-backed mode: the manifest names one payload file and its hash (for BST,
    /// OpenSteamTool.dll: the real change indicator; dwmapi/xinput are loaders that rarely move, so
    /// they're placed but not compared).
    /// </summary>
    private static ModeStatus ManifestStatus(UpdateManifest manifest, string root)
    {
        string local = Path.Combine(root, manifest.File);
        if (!File.Exists(local)) return ModeStatus.NotInstalled;
        return AssetHash.OfFile(local).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)
            ? ModeStatus.UpToDate
            : ModeStatus.UpdateAvailable;
    }

    // ── Install / switch ─────────────────────────────────────────────

    /// <summary>Download + verify a mode's files, place them in the Steam root, remove the other mode's
    /// unique files, and persist the selection. Best-effort per file (locked files land in Failed).</summary>
    public async Task<ModeInstallResult> InstallAsync(
        UnlockerMode mode, IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _installing);
        try { return await InstallCoreAsync(mode, progress, ct); }
        finally { Interlocked.Decrement(ref _installing); }
    }

    private int _installing;

    /// <summary>A mode is being installed. Restarting now could leave its files half placed.</summary>
    public bool IsWorking => Volatile.Read(ref _installing) > 0;

    private async Task<ModeInstallResult> InstallCoreAsync(
        UnlockerMode mode, IProgress<double?>? progress, CancellationToken ct)
    {
        var def = Def(mode);

        // Custom: selecting it is the whole operation. Nothing is downloaded, nothing is written to
        // the Steam root, and whatever the user has installed is left exactly as it is.
        if (def.Kind == ModeKind.Manual)
        {
            settings.SelectedMode = mode.ToString();
            return ModeInstallResult.Ok();
        }

        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(Resources.Strings.Err_SteamNotFound);

        // BetterLuaTools: when the patched BetterSteamTools build is already in Steam (applied by the
        // packaging bootstrap), selecting/re-applying BST must NOT download the official release over
        // it. Persist the mode and keep our patched DLLs.
        if (mode == UnlockerMode.Bst && BetterLuaToolsBootstrap.IsPatchedBstInstalled(root))
        {
            settings.SelectedMode = mode.ToString();
            try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }
            return ModeInstallResult.Ok();
        }

        // BST names its own version and payload hash in its update manifest.
        var manifest = await FetchUpdateManifestAsync(def, forceRefresh: false, ct);
        if (manifest is null)
            return ModeInstallResult.Fail(Resources.Strings.Err_UpdateServerUnreachable);

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "mode", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);

            // 1. Stage + verify into temp. The zip URL is built from the version the manifest reports.
            string zipName = (def.ZipAssetPattern ?? "").Replace("{version}", manifest.Version);
            string zipUrl = $"https://github.com/{def.Owner}/{def.Repo}/releases/download/{manifest.Version}/{zipName}";
            string zipPath = Path.Combine(staging, zipName);
            await DownloadToFileAsync(zipUrl, zipPath, progress, ct);
            string zipDigest = AssetHash.OfFile(zipPath);

            var staged = ExtractWanted(zipPath, def.PlaceFiles, staging); // filename → staged path
            var missing = def.PlaceFiles.Where(f => !staged.ContainsKey(f)).ToList();
            if (missing.Count > 0)
                return ModeInstallResult.Fail(string.Format(Resources.Strings.Err_DownloadMissingFiles, string.Join(", ", missing)));

            // No zip digest is published, so verify the payload file the manifest DOES vouch for, once
            // it's out of the archive.
            if (staged.TryGetValue(manifest.File, out string? payload)
                && !AssetHash.OfFile(payload).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                return ModeInstallResult.Fail(string.Format(Resources.Strings.Err_VerifyFailedFile, manifest.File));

            // 2. Swap verified files into the Steam root. InstallLoadedDll works even while Steam has them
            // loaded (the startup OST migration relies on that); the new ones load on the next Steam start.
            var failed = new List<string>();
            foreach (string file in def.PlaceFiles)
            {
                try { InstallLoadedDll(staged[file], Path.Combine(root, file)); }
                catch { failed.Add(file); }
            }

            // 3. This mode is now the active one.
            settings.SelectedMode = mode.ToString();

            // Record the installed zip digest/version for reference (the up-to-date check uses the
            // manifest's payload hash, not this), and point BST's config at stplug-in.
            cache.OpenSteamToolsInstalledZipDigest = zipDigest;
            cache.OpenSteamToolsInstalledVersion = manifest.Version;
            try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }

            return failed.Count > 0
                ? new ModeInstallResult(false, string.Format(Resources.Strings.Err_WriteFailedCount, failed.Count), failed)
                : ModeInstallResult.Ok();
        }
        catch (OperationCanceledException)
        {
            return ModeInstallResult.Fail(Resources.Strings.Err_Cancelled);
        }
        catch (Exception ex)
        {
            return ModeInstallResult.Fail(ex.Message);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
        }
    }

    // ── First-run auto-detect ────────────────────────────────────────

    /// <summary>
    /// One-time detection of an already-installed BST when no mode is selected yet: OpenSteamTool.dll
    /// vs the BST update manifest's sha256.
    ///
    /// Requires an EXACT hash match. Do not relax this to "the file exists": SteamTools and OST shipped
    /// the same filenames, so a presence check would silently claim those users as BST. They get
    /// onboarding instead. Never auto-selects <see cref="UnlockerMode.Custom"/>; that's an explicit
    /// user choice.
    ///
    /// Persists the match as the active mode. Returns the detected mode, or null if nothing matched.
    /// </summary>
    public async Task<UnlockerMode?> DetectActiveModeAsync(CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid) return null;

        string ostDll = Path.Combine(root, "OpenSteamTool.dll");
        if (!File.Exists(ostDll)) return null;

        // Our patched BetterSteamTools (v1.1.1-btl) is also a valid BST install.
        if (BetterLuaToolsBootstrap.IsPatchedBstInstalled(root))
        {
            settings.SelectedMode = UnlockerMode.Bst.ToString();
            return UnlockerMode.Bst;
        }

        var bstManifest = await FetchUpdateManifestAsync(Def(UnlockerMode.Bst), forceRefresh: false, ct);
        if (bstManifest is null
            || !bstManifest.File.Equals("OpenSteamTool.dll", StringComparison.OrdinalIgnoreCase)
            || !AssetHash.OfFile(ostDll).Equals(bstManifest.Sha256, StringComparison.OrdinalIgnoreCase))
            return null;

        settings.SelectedMode = UnlockerMode.Bst.ToString();
        return UnlockerMode.Bst;
    }

    /// <summary>
    /// Startup migration for users who were on the retired OpenSteamTools mode. Their stored mode was
    /// already rewritten to Bst (<see cref="ModeMigration"/>), which set
    /// <see cref="CacheService.OstMigrationPending"/>; this installs BST's files over the OST ones.
    /// Works with Steam running (the new dlls load on the next Steam start). Silent; a failure is
    /// logged and retried on the next startup.
    /// </summary>
    public async Task MigrateLegacyOstAsync(CancellationToken ct = default)
    {
        if (!cache.OstMigrationPending) return;
        if (SelectedMode != UnlockerMode.Bst) { cache.OstMigrationPending = false; return; } // user moved on

        var result = await InstallAsync(UnlockerMode.Bst, progress: null, ct);
        if (result.Success) cache.OstMigrationPending = false;
        PluginLog.Log(result.Success
            ? "OpenSteamTools: replaced with BetterSteamTools (loads on next Steam start)"
            : $"OpenSteamTools: migration to BetterSteamTools failed: {result.Error}");
    }

    /// <summary>Digest (hex, no prefix) of a release's same-named asset, or null if absent.</summary>
    private static string? AssetDigest(GithubRelease r, string assetName) =>
        AssetHash.ParseDigest(r.Assets.FirstOrDefault(a => a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase))?.Digest);

    /// <summary>The same-named asset, or null if this release doesn't have it.</summary>
    private static GithubAsset? FindAsset(GithubRelease r, string assetName) =>
        r.Assets.FirstOrDefault(a => a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase));

    // ── OpenSteamTool config ─────────────────────────────────────────

    private const string OstLuaPath = "config/stplug-in";

    /// <summary>
    /// Ensure &lt;Steam&gt;/opensteamtool.toml's [lua] paths array contains "config/stplug-in" so our luas
    /// are loaded. Creates the file/section/array if missing; everything the person wrote stays.
    /// </summary>
    internal static void EnsureOpenSteamToolLuaPath(string steamRoot)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        string text = File.Exists(tomlPath) ? File.ReadAllText(tomlPath) : "";
        if (WithLuaPath(text) is { } changed) AtomicFile.WriteAllText(tomlPath, changed);
    }

    /// <summary>The file with our folder in [lua] paths, or null when there is nothing to do. Also null when
    /// the array cannot be followed: one bad character makes the DLL ignore the whole file, the person's own
    /// folders included, while config/stplug-in is loaded by the DLL in any case.</summary>
    internal static string? WithLuaPath(string text)
    {
        string nl = text.Contains("\r\n") || text.Length == 0 && Environment.NewLine == "\r\n" ? "\r\n" : "\n";
        string entry = $"\"{OstLuaPath}\"";
        var lines = text.Split('\n').ToList(); // a \r stays at the end of its line

        // lua = { paths = [...] } or lua.paths = [...]: a [lua] section on top of that is an error.
        if (lines.TakeWhile(l => !IsActiveAnyTableHeader(l)).Any(l => Regex.IsMatch(l, @"^\s*lua\s*[.=]"))) return null;

        int header = lines.FindIndex(l => IsActiveTableHeader(l, "lua"));
        if (header < 0)
        {
            string gap = text.Length == 0 ? "" : text.EndsWith('\n') ? nl : nl + nl;
            return $"{text}{gap}[lua]{nl}paths = [{entry}]{nl}";
        }

        int end = lines.FindIndex(header + 1, IsActiveAnyTableHeader);
        if (end < 0) end = lines.Count;
        int key = lines.FindIndex(header + 1, end - header - 1, l => Regex.IsMatch(l, @"^\s*paths\s*="));
        if (key < 0)
        {
            if (header == lines.Count - 1) lines[header] += nl == "\r\n" ? "\r" : ""; // the header ended the file
            lines.Insert(header + 1, $"paths = [{entry}]" + (nl == "\r\n" ? "\r" : ""));
            return string.Join("\n", lines);
        }

        int start = lines.Take(key).Sum(l => l.Length + 1);
        return WithArrayEntry(text, text.IndexOf('=', start) + 1, OstLuaPath);
    }

    /// <summary>Add a string to the array that starts at <paramref name="at"/>. Null when it is there
    /// already or this is not an array of strings that is closed.</summary>
    private static string? WithArrayEntry(string text, int at, string value)
    {
        static string Normal(string path) => path.Replace('\\', '/').Replace("//", "/").Trim().Trim('/');

        bool comma = false, any = false;
        int open = -1; // right after the bracket
        for (int i = at; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) continue;
            if (open < 0)
            {
                if (c != '[') return null;
                open = i + 1;
                comma = true; // nothing before the first entry
            }
            else if (c == '#')
            {
                i = text.IndexOf('\n', i);
                if (i < 0) return null;
            }
            else if (c == ',') comma = true;
            else if (c == ']')
            {
                // First in the list, so a comma or a comment after the last entry does not matter.
                return text.Insert(open, any ? $"\"{value}\", " : $"\"{value}\"");
            }
            else if (c is '"' or '\'')
            {
                int close = i + 1;
                while (close < text.Length && text[close] != c && text[close] != '\n')
                    close += c == '"' && text[close] == '\\' ? 2 : 1;
                if (close >= text.Length || text[close] != c || !comma) return null;
                if (Normal(text[(i + 1)..close]).Equals(value, StringComparison.OrdinalIgnoreCase)) return null;
                i = close;
                any = true;
                comma = false;
            }
            else return null;
        }
        return null;
    }

    /// <summary>True if the line is an active (uncommented) [name] table header.</summary>
    private static bool IsActiveTableHeader(string line, string name)
    {
        string t = line.TrimStart();
        return !t.StartsWith('#') && Regex.IsMatch(t, $@"^\[\s*{Regex.Escape(name)}\s*\]");
    }

    /// <summary>True if the line is any active (uncommented) [..] table header.</summary>
    private static bool IsActiveAnyTableHeader(string line)
    {
        string t = line.TrimStart();
        return !t.StartsWith('#') && Regex.IsMatch(t, @"^\[[^\[].*\]");
    }

    // ── CloudRedirect add-on (a feature of the BST build) ──────────
    // Not a mutually-exclusive mode: it drops cloud_redirect.dll into the Steam root and toggles
    // [cloud] enabled in opensteamtool.toml (parallel to how BST install writes [lua] paths). Only
    // meaningful when BST is active.

    private const string CloudRedirectDll = "cloud_redirect.dll";
    private (GithubRelease release, DateTime fetchedAt)? _crReleaseCache;

    private async Task<GithubRelease?> FetchCloudRedirectReleaseAsync(bool forceRefresh, CancellationToken ct)
    {
        if (!forceRefresh && _crReleaseCache is { } c && DateTime.UtcNow - c.fetchedAt < CacheTtl)
            return c.release;

        string url = $"https://api.github.com/repos/{AppConfig.CloudRedirectRepo}/releases/latest";
        try
        {
            using var res = await gh.SendAsync(url, ct);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct), JsonOpts);
            if (release is not null) _crReleaseCache = (release, DateTime.UtcNow);
            return release;
        }
        catch { return null; }
    }

    /// <summary>Add-on state from disk (dll present + [cloud] enabled) plus, when <paramref name="checkUpdate"/>
    /// and installed, whether a newer cloud_redirect.dll is published.</summary>
    public async Task<CloudRedirectAddonState> GetCloudRedirectStateAsync(
        bool checkUpdate, bool forceRefresh = false, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return new CloudRedirectAddonState(false, false, false, null);

        string dll = Path.Combine(root, CloudRedirectDll);
        bool installed = File.Exists(dll);
        bool enabled = ReadOpenSteamToolCloudEnabled(root);

        bool updateAvailable = false;
        string? latest = null;
        if (checkUpdate && installed)
        {
            var release = await FetchCloudRedirectReleaseAsync(forceRefresh, ct);
            if (release is not null)
            {
                latest = release.TagName;
                string? wanted = AssetDigest(release, CloudRedirectDll);
                if (wanted is not null && !AssetHash.OfFile(dll).Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    updateAvailable = true;
            }
        }
        return new CloudRedirectAddonState(installed, enabled, updateAvailable, latest);
    }

    /// <summary>Enable: download cloud_redirect.dll if missing (verified), then set [cloud] enabled = true.
    /// Takes effect on the next Steam launch.</summary>
    public async Task<ModeInstallResult> EnableCloudRedirectAsync(IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(Resources.Strings.Err_SteamNotFound);

        if (!File.Exists(Path.Combine(root, CloudRedirectDll)))
        {
            var dl = await DownloadCloudRedirectDllAsync(root, progress, ct);
            if (!dl.Success) return dl;
        }
        try { SetOpenSteamToolCloudEnabled(root, true); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
        // Startup leaves it alone while it is off. Best effort: the next startup tries again.
        try { await MigrateLegacyCloudRedirectAsync(ct); }
        catch (Exception ex) { PluginLog.Log($"CloudRedirect: migration failed: {ex.Message}"); }
        return ModeInstallResult.Ok();
    }

    /// <summary>Disable: flip [cloud] enabled = false (keeps the dll on disk).</summary>
    public ModeInstallResult DisableCloudRedirect()
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(Resources.Strings.Err_SteamNotFound);
        try { SetOpenSteamToolCloudEnabled(root, false); return ModeInstallResult.Ok(); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
    }

    /// <summary>Update: replace cloud_redirect.dll with the latest (verified). Works while Steam has the dll
    /// loaded; the new one takes effect on the next Steam launch.</summary>
    public async Task<ModeInstallResult> UpdateCloudRedirectAsync(IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(Resources.Strings.Err_SteamNotFound);
        return await DownloadCloudRedirectDllAsync(root, progress, ct);
    }

    private async Task<ModeInstallResult> DownloadCloudRedirectDllAsync(string root, IProgress<double?>? progress, CancellationToken ct)
    {
        var release = await FetchCloudRedirectReleaseAsync(forceRefresh: true, ct);
        if (release is null) return ModeInstallResult.Fail(Resources.Strings.Err_GithubUnreachable);
        var asset = FindAsset(release, CloudRedirectDll);
        if (asset is null) return ModeInstallResult.Fail(string.Format(Resources.Strings.Err_ReleaseMissingFile, CloudRedirectDll));

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "cloud", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            string tmp = Path.Combine(staging, CloudRedirectDll);
            await DownloadToFileAsync(asset.DownloadUrl, tmp, progress, ct);
            if (AssetHash.ParseDigest(asset.Digest) is { } want && !AssetHash.OfFile(tmp).Equals(want, StringComparison.OrdinalIgnoreCase))
                return ModeInstallResult.Fail(string.Format(Resources.Strings.Err_VerifyFailedFile, CloudRedirectDll));

            try { InstallLoadedDll(tmp, Path.Combine(root, CloudRedirectDll)); }
            catch
            {
                // Rare: the swap itself failed (e.g. permissions). Surface the same write-failed message.
                return ModeInstallResult.Fail(string.Format(Resources.Strings.Err_WriteFailedFile, CloudRedirectDll));
            }
            return ModeInstallResult.Ok();
        }
        catch (OperationCanceledException) { return ModeInstallResult.Fail(Resources.Strings.Err_Cancelled); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
        finally { try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ } }
    }

    /// <summary>Put <paramref name="src"/> at <paramref name="dest"/> even while Steam has dest loaded.
    /// Windows refuses to overwrite a loaded dll but allows renaming it, so the live copy moves aside
    /// (Steam keeps using it until it restarts) and the new one takes its name, loading on the next
    /// launch. The same swap CloudRedirect's own updater does.</summary>
    private static void InstallLoadedDll(string src, string dest)
    {
        string staged = dest + ".new";
        string old = dest + ".old";
        // A .old still loaded from an earlier swap can't be replaced; park this one under a unique name.
        try { if (File.Exists(old)) File.Delete(old); }
        catch { old = $"{dest}.old.{Guid.NewGuid():N}"; }

        File.Copy(src, staged, overwrite: true);
        bool movedAside = false;
        try
        {
            if (File.Exists(dest)) { File.Move(dest, old); movedAside = true; }
            File.Move(staged, dest);
        }
        catch
        {
            if (movedAside && !File.Exists(dest)) File.Move(old, dest); // put the working dll back
            try { File.Delete(staged); } catch { /* best effort */ }
            throw;
        }
        StampNow(dest);
    }

    /// <summary>True for builds of <see cref="AppConfig.CloudRedirectRepo"/>: they embed its releases URL
    /// (UTF-16, as passed to WinHttp) for their own auto-updater. Upstream builds point at upstream.</summary>
    internal static bool IsForkBuild(byte[] dll) =>
        dll.AsSpan().IndexOf(Encoding.Unicode.GetBytes($"/repos/{AppConfig.CloudRedirectRepo}/releases")) >= 0;

    private static readonly string[] RetiredCloudRedirectRepos = ["crghofficial/cloudredirect", "Selectively11/CloudRedirect"];

    /// <summary>True for a build that updates itself from a repository that is neither
    /// <see cref="AppConfig.CloudRedirectRepo"/> nor a retired upstream: somebody chose it, so it stays. Builds
    /// without an address are old ones.</summary>
    internal static bool IsThirdPartyBuild(byte[] dll) =>
        // One char per byte, so the wide string is found at odd offsets too.
        Regex.Matches(Encoding.Latin1.GetString(dll),
                "/\0r\0e\0p\0o\0s\0/\0((?:[A-Za-z0-9_.-]\0)+/\0(?:[A-Za-z0-9_.-]\0)+)/\0r\0e\0l\0e\0a\0s\0e\0s\0")
            .Select(m => m.Groups[1].Value.Replace("\0", ""))
            .Any(repo => !repo.Equals(AppConfig.CloudRedirectRepo, StringComparison.OrdinalIgnoreCase)
                && !RetiredCloudRedirectRepos.Contains(repo, StringComparer.OrdinalIgnoreCase));

    internal static bool IsRetiredBuild(byte[] dll) => !IsForkBuild(dll) && !IsThirdPartyBuild(dll);

    /// <summary>Whether startup replaces this Steam folder's cloud_redirect.dll. Never while the add-on is
    /// turned off.</summary>
    internal static async Task<bool> NeedsCloudRedirectMigrationAsync(string steamRoot, CancellationToken ct = default)
    {
        string dll = Path.Combine(steamRoot, CloudRedirectDll);
        return File.Exists(dll) && ReadOpenSteamToolCloudEnabled(steamRoot) && IsRetiredBuild(await File.ReadAllBytesAsync(dll, ct));
    }

    /// <summary>Startup migration: replace a retired cloud_redirect.dll with the fork's latest
    /// release. Upstream builds only ever update from upstream, which doesn't sync on current Steam, so this
    /// is the only way to move those installs over. Works with Steam running (the new dll loads on the next
    /// Steam start). Fork builds are left alone: they update themselves, and a newer local build must never
    /// be downgraded. Silent; a failure is logged and retried on the next startup.</summary>
    public async Task MigrateLegacyCloudRedirectAsync(CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid) return;

        if (!await NeedsCloudRedirectMigrationAsync(root, ct)) return;

        var result = await DownloadCloudRedirectDllAsync(root, progress: null, ct);
        PluginLog.Log(result.Success
            ? $"CloudRedirect: replaced a non-{AppConfig.CloudRedirectRepo} build with its latest release (loads on next Steam start)"
            : $"CloudRedirect: migration to {AppConfig.CloudRedirectRepo} failed: {result.Error}");
    }

    /// <summary>Ensure opensteamtool.toml has an active [cloud] section with enabled = true|false. Mirrors
    /// EnsureOpenSteamToolLuaPath's targeted, comment-preserving editing.</summary>
    private static void SetOpenSteamToolCloudEnabled(string steamRoot, bool enabled)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        string val = enabled ? "true" : "false";

        if (!File.Exists(tomlPath))
        {
            File.WriteAllText(tomlPath, $"[cloud]\nenabled = {val}\n");
            return;
        }

        var lines = File.ReadAllLines(tomlPath).ToList();

        int header = lines.FindIndex(l => IsActiveTableHeader(l, "cloud"));
        if (header < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[cloud]");
            lines.Add($"enabled = {val}");
            File.WriteAllLines(tomlPath, lines);
            return;
        }

        int sectionEnd = lines.FindIndex(header + 1, IsActiveAnyTableHeader);
        if (sectionEnd < 0) sectionEnd = lines.Count;

        for (int i = header + 1; i < sectionEnd; i++)
        {
            string t = lines[i].TrimStart();
            if (t.StartsWith('#')) continue;                       // commented → ignore
            if (Regex.IsMatch(t, @"^enabled\s*="))
            {
                string indent = lines[i][..(lines[i].Length - lines[i].TrimStart().Length)];
                lines[i] = $"{indent}enabled = {val}";
                File.WriteAllLines(tomlPath, lines);
                return;
            }
        }

        // [cloud] exists but no active enabled key → insert one under the header.
        lines.Insert(header + 1, $"enabled = {val}");
        File.WriteAllLines(tomlPath, lines);
    }

    /// <summary>Read opensteamtool.toml's active [cloud] enabled value (false if the file/section/key is
    /// absent).</summary>
    private static bool ReadOpenSteamToolCloudEnabled(string steamRoot)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        if (!File.Exists(tomlPath)) return false;

        var lines = File.ReadAllLines(tomlPath);
        int header = Array.FindIndex(lines, l => IsActiveTableHeader(l, "cloud"));
        if (header < 0) return false;

        for (int i = header + 1; i < lines.Length; i++)
        {
            if (IsActiveAnyTableHeader(lines[i])) break;            // next section → done
            string t = lines[i].TrimStart();
            if (t.StartsWith('#')) continue;                       // commented → ignore
            var m = Regex.Match(t, @"^enabled\s*=\s*(\w+)");
            if (m.Success) return m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    // ── Helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// Fetch a mode's <c>latest.toml</c> update manifest. Version + payload filename + sha256.
    ///
    /// This is deliberately NOT an api.github.com call: it's a raw-hosted file, so a manifest-backed
    /// mode never spends any of the 60 req/hr unauthenticated GitHub API budget. It also gives a real
    /// per-file hash, which is the problem the "ost-" mirror repo exists to work around for the
    /// release-API modes. Routed through GithubProxy all the same. IsGithub covers
    /// raw.githubusercontent.com, so blocked regions still fall through to the mirrors.
    ///
    /// Shares the release cache's TTL, keyed by mode.
    /// </summary>
    private async Task<UpdateManifest?> FetchUpdateManifestAsync(ModeDefinition def, bool forceRefresh, CancellationToken ct)
    {
        if (def.UpdateManifestUrl is null) return null;
        if (!forceRefresh
            && _manifestCache.TryGetValue(def.Mode, out var cached)
            && DateTime.UtcNow - cached.fetchedAt < CacheTtl)
            return cached.manifest;

        try
        {
            using var res = await gh.SendAsync(def.UpdateManifestUrl, ct);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var manifest = ParseUpdateManifest(await res.Content.ReadAsStringAsync(ct));
            if (manifest is not null) _manifestCache[def.Mode] = (manifest, DateTime.UtcNow);
            return manifest;
        }
        catch
        {
            return null; // offline / parse error → caller maps to Unknown
        }
    }

    /// <summary>
    /// Read the three keys we care about out of a flat <c>key = "value"</c> TOML. Hand-rolled on
    /// purpose. The file has no tables, arrays or nesting, so a TOML package would be a dependency
    /// bought for three lines of parsing.
    /// </summary>
    private static UpdateManifest? ParseUpdateManifest(string toml)
    {
        string? version = null, path = null, sha = null;
        foreach (string raw in toml.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('"');
            switch (key)
            {
                case "version": version = value; break;
                case "path": path = value; break;
                case "sha256": sha = value; break;
            }
        }

        if (version is null or "" || path is null or "" || sha is null or "") return null;
        // `path` is repo-relative ("opensteamtool/v1.0.0/OpenSteamTool.dll"); only the filename matters
        // to us, since that's what gets compared in the Steam root.
        return new UpdateManifest(version, Path.GetFileName(path), sha.ToLowerInvariant());
    }

    /// <summary>Extract just the wanted files from a zip into <paramref name="destDir"/> (flattened).</summary>
    private static Dictionary<string, string> ExtractWanted(string zipPath, string[] wanted, string destDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
            string? match = wanted.FirstOrDefault(w => w.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
            if (match is null || result.ContainsKey(match)) continue;
            string dest = Path.Combine(destDir, match);
            entry.ExtractToFile(dest, overwrite: true);
            result[match] = dest;
        }
        return result;
    }

    // Asset download routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
    private Task DownloadToFileAsync(string url, string destPath, IProgress<double?>? progress, CancellationToken ct) =>
        gh.DownloadAsync(url, destPath, progress, ct);

    private static void StampNow(string path)
    {
        try
        {
            var now = DateTime.Now;
            File.SetCreationTime(path, now);
            File.SetLastWriteTime(path, now);
        }
        catch { /* cosmetic */ }
    }
}
