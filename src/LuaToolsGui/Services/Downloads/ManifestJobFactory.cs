using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using LuaToolsGui.Models;

namespace LuaToolsGui.Services.Downloads;

/// <summary>
/// Builds the <see cref="DownloadJob"/>s for every in-scope download: game manifests, DLC generation
/// and Denuvo fixes.
/// </summary>
/// <remarks>
/// This is the convergence point for what used to be three separate download+install implementations:
/// <c>DownloadViewModel.DownloadFromSourceAsync</c>, <c>PluginAddService.DownloadAsync</c> and
/// <c>HttpServerService.DownloadAndInstallAsync</c>. The Hubcap-vs-lua.tools branch, the ZIP byte
/// sniff (previously copy-pasted into three files) and the staged-file cleanup now exist exactly once.
/// </remarks>
public class ManifestJobFactory(
    LuaToolsApiClient api,
    HubcapService hubcap,
    SettingsService settings,
    LuaInstaller installer,
    SteamLibraryService library,
    CoverCache covers,
    ToastService toast,
    DepotDownloaderService depotTool,
    SteamDepotInfo depotInfo,
    SteamAutoCrackService sac,
    AppliedFixIndexService fixIndex,
    LuaVault vault,
    OnlineFixSite? onlineFix = null,
    BetterOnlineFix? betterOnline = null)
{
    // ── Job builders ─────────────────────────────────────────────────

    /// <summary>A base-game manifest from a named source (Hubcap uses the user's own key).</summary>
    public DownloadJob CreateManifestJob(
        long appId, string? gameName, string sourceName, bool needsKey,
        Func<DownloadedFile, DownloadItem, CancellationToken, Task<bool>>? confirm = null,
        Action<DownloadItem, JobResult?>? onFinished = null,
        Action? onReveal = null,
        Func<DownloadedFile, CancellationToken, JobResult>? install = null)
    {
        string title = gameName ?? appId.ToString();
        return new DownloadJob(
            DownloadKind.Manifest,
            $"manifest:{appId}",
            appId,
            title,
            SourceMeta.Get(sourceName).DisplayName ?? sourceName,
            covers.GetLocalPath(appId),
            async (_, progress, ct) => await WithAccessCodeAsync(appId, needsKey
                ? await hubcap.DownloadManifestAsync(appId.ToString(), settings.HubcapApiKey ?? "", progress, ct)
                : await DownloadManifestWithFallbackAsync(appId, sourceName, gameName, progress, ct), ct),
            (file, _, ct) =>
            {
                if (install is null) return Task.FromResult(InstallManifest(file, appId, title));
                try { return Task.FromResult(install(file, ct)); }
                finally { DeleteStaged(file.FilePath); }
            },
            confirm,
            onFinished,
            onReveal);
    }

    /// <summary>DLC unlock lua. Installed silently: it's an unlock, so there's nothing to confirm.</summary>
    public DownloadJob CreateDlcJob(
        long appId, string baseAppId, string? gameName,
        Action<DownloadItem, JobResult?>? onFinished = null,
        Action? onReveal = null)
    {
        string title = gameName ?? appId.ToString();
        return new DownloadJob(
            DownloadKind.Dlc,
            $"dlc:{appId}",
            appId,
            title,
            Resources.Strings.Downloads_Kind_Dlc,
            covers.GetLocalPath(appId),
            (_, progress, ct) => api.GenerateDlcAsync(appId.ToString(), baseAppId, gameName, progress, ct),
            (file, _, _) => Task.FromResult(InstallManifest(file, appId, title)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            OnReveal: onReveal);
    }

    /// <summary>
    /// A Denuvo fix slot. "manifest" installs force-locked into Steam (fixes must stay version-pinned);
    /// "fix" extracts the zip into the game's install folder. Neither restarts Steam.
    /// </summary>
    public DownloadJob CreateDenuvoJob(
        string fixId, string slot, string fallbackName,
        long appId, string gameName, string fixTitle,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        bool isManifestSlot = slot == "manifest";
        fallbackName = FileNameOnly(fallbackName);
        return new DownloadJob(
            isManifestSlot ? DownloadKind.DenuvoManifest : DownloadKind.DenuvoFix,
            // appId is part of the key: a fixId shared between games must not make the second game
            // reuse the first one's active queue item (and its files).
            $"denuvo:{appId}:{fixId}:{slot}",
            appId,
            gameName,
            fixTitle,
            covers.GetLocalPath(appId),
            (_, progress, ct) =>
            {
                // Verify the game is on disk BEFORE the request. /api/denuvo/download spends a slot of
                // the server-side daily limit and the fix zip is game binaries, so discovering "not
                // installed" in the install phase (where ApplyDenuvoFix still checks, as a backstop)
                // costs a slot and a full download for nothing. The Fixes page disables the button for
                // uninstalled games, but a queued fix can outlive that check if the user uninstalls
                // while it waits its turn.
                if (!isManifestSlot && library.GetInstallDir(appId) is null)
                    throw new DownloadAbortedException(
                        string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, gameName));
                // The three sources hand out the same online fix: a second one would only cost a download.
                if (!isManifestSlot && (OnlineFixSite.IsOnlineFix(fixId) || BetterOnlineFix.Is(fixId) || fixId.StartsWith("online-fix:", StringComparison.OrdinalIgnoreCase))
                    && OtherOnlineFixApplied(appId, library.GetInstallDir(appId), fixId))
                    throw new DownloadAbortedException(Resources.Strings.Fixes_Applied_Hint);
                // Ryuu's Manifest fixes (ids prefixed "ryuu:") come from generator.ryuu.lol/fixes with the
                // user's auth_key, those of online-fix.me from the site itself; everything else uses the
                // lua.tools Denuvo fix endpoint + fallbacks.
                if (BetterOnlineFix.Is(fixId))
                    return betterOnline!.BuildAsync(appId, library.GetInstallDir(appId)!, progress, ct);
                if (OnlineFixSite.IsOnlineFix(fixId)) return DownloadOnlineFixAsync(fixId, appId, fallbackName, progress, ct);
                return fixId.StartsWith("ryuu:", StringComparison.OrdinalIgnoreCase)
                    ? DownloadRyuuFixWithFallbackAsync(fixId, appId, fallbackName, progress, ct)
                    : DownloadDenuvoWithFallbackAsync(fixId, slot, fallbackName, appId, fixTitle, progress, ct);
            },
            async (file, item, ct) =>
            {
                if (isManifestSlot) return InstallDenuvoManifest(file, appId, gameName, fixId);
                var result = ApplyDenuvoFix(file, appId, fixId, gameName, ct);
                if (result.Ok) await SyncFixLanguagesAsync(appId, fixId);
                return result;
            },
            ConfirmAsync: null,
            OnFinished: onFinished);
    }

    // ── Offline fallbacks (lua.tools daily limit / network) ────────────────────
    // When the lua.tools API refuses a download (e.g. "Daily limit reached (25/day)") the add/fix
    // still works from what this machine already has: the game lua / pinned build lua in the local
    // luavault, and fix zips/manifests from the local fixcache (filled by every successful download).
    // No server request is attempted in the fallback path.

    private static string FixCachePath(long appId, string fixId, string slot, string fallbackName)
    {
        // Per (appid, fixId): two games sharing a fixId (generic fixes) must not share cache files.
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LuaToolsGui", "fixcache", appId.ToString(), SafeFixKey(fixId));
        string ext = Path.GetExtension(fallbackName);
        if (string.IsNullOrEmpty(ext)) ext = ".bin";
        return Path.Combine(root, slot + ext);
    }

    /// <summary>The name comes from a server, and becomes part of the path of a staged file.</summary>
    internal static string FileNameOnly(string? name)
    {
        string only = Path.GetFileName(name ?? "").Trim();
        return only.Trim('.').Length == 0 ? "fix.zip" : only;
    }

    /// <summary>Marker for a fix that only has the "manifest" slot (version-pinning lua): records that
    /// it was applied so /fixes and the Fixes page stop offering it again.</summary>
    private static string ManifestMarkerPath(long appId, string fixId, string? root = null) => Path.Combine(
        root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui"),
        "fixstate", appId.ToString(), SafeFixKey(fixId) + ".json");

    /// <summary>Make the applied online fixes open their games in Steam's language. Runs after one is applied
    /// (<paramref name="appId"/>) and every time Steam opens, which is when a new language takes effect.</summary>
    internal async Task SyncFixLanguagesAsync(long? appId = null, string? fixId = null)
    {
        try
        {
            if (SteamService.SteamLanguage is not { } language || AppUpdateWatcher.GameRunning()) return;
            foreach (var e in await fixIndex.ListAsync())
            {
                if (appId is not null && (e.AppId != appId || e.FixId != fixId)) continue;
                try
                {
                    if (await FixLanguage.SyncAsync(e.InstallDir, GetFixRecordPath(e.InstallDir, e.FixId), language,
                            fresh: appId is not null, async id => (await depotInfo.GetAsync(id))?.Languages))
                        PluginLog.Log($"Fix language: {e.AppId} set to {language}");
                }
                catch (Exception ex) { PluginLog.Log($"Fix language: {e.AppId} left as it is: {ex.Message}"); }
            }
        }
        catch (Exception ex) { PluginLog.Log("Fix language: " + ex.Message); }
    }

    internal static void WriteFixRecord(string path, DenuvoFixRecord record) => AtomicFile.WriteAllText(path, SerializeRecord(record));

    /// <summary>The fixes with a readable revert record in this game's folder.</summary>
    internal static IReadOnlyList<DenuvoFixRecord> RecordedFixes(long appId, string? installDir)
    {
        if (installDir is null) return [];
        try
        {
            string dir = Path.Combine(installDir, FixRecordDir);
            if (!Directory.Exists(dir)) return [];
            return Directory.GetFiles(dir, "*.json").Select(ReadFixRecord)
                .OfType<DenuvoFixRecord>()
                .Where(r => r.FixId.Length > 0 && (r.AppId == appId || r.AppId == 0))
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>Where in the install folder the game is: "" or a subfolder with a trailing slash. The site's
    /// archives start at the game itself, which some games keep one or two folders down. It is the only folder
    /// that has a file the fix replaces.</summary>
    internal static string GameRoot(string installDir, ZipArchive archive)
    {
        var files = archive.Entries.Where(e => e.Name.Length > 0).Select(e => e.FullName).ToList();
        bool IsRoot(string dir) => files.Any(f => ResolveInside(dir, f) is { } path && File.Exists(path));
        if (IsRoot(installDir)) return "";
        string[] level = [installDir];
        for (int depth = 0; depth < 2; depth++)
        {
            level = level.SelectMany(Directory.GetDirectories).Where(d => Path.GetFileName(d) != FixRecordDir).ToArray();
            var roots = level.Where(IsRoot).ToList();
            if (roots.Count > 0)
                return roots.Count == 1 ? Path.GetRelativePath(installDir, roots[0]).Replace('\\', '/') + "/" : "";
        }
        return "";
    }

    /// <summary>A file of the kind every fix by online-fix.me has, whoever hands it out, or ours.</summary>
    internal static bool IsOnlineFixFile(string path) =>
        Path.GetFileName(path).StartsWith("OnlineFix", StringComparison.OrdinalIgnoreCase) || BetterOnlineFix.IsOurFile(path);

    /// <summary>True when another online fix is in the game. Two on top of each other cannot be undone: each
    /// one's backups are the other's files.</summary>
    private static bool OtherOnlineFixApplied(long appId, string? installDir, string fixId) =>
        RecordedFixes(appId, installDir).Any(r => !string.Equals(r.FixId, fixId, StringComparison.OrdinalIgnoreCase)
            && r.Files.Any(f => IsOnlineFixFile(f.RelativePath)));

    /// <summary>Add the applied fixes no source lists now (provider off, offline, taken down), so both the
    /// app and the page in Steam can still revert them.</summary>
    internal static void AddUnlisted(List<DenuvoFix> listed, IReadOnlyList<DenuvoFixRecord> recorded)
    {
        foreach (var record in recorded)
            if (!listed.Any(f => string.Equals(f?.Id, record.FixId, StringComparison.OrdinalIgnoreCase)))
                listed.Add(new DenuvoFix
                {
                    Id = record.FixId,
                    // A lua.tools id says nothing to a person: the generic name is used instead.
                    Title = OnlineFixSite.IsOnlineFix(record.FixId) ? OnlineFixSite.TitleOf(record.FixId)
                        : RyuuFixes.IsRyuu(record.FixId) ? Path.GetFileNameWithoutExtension(record.FixId[RyuuFixes.IdPrefix.Length..]) : "",
                    HasFix = true,
                });
    }

    /// <summary>A manifest-only fix is its lua: once the game is removed or added again, it is gone.</summary>
    private static bool MarkerStillHolds(string marker, long appId, string? luaDir)
    {
        if (!File.Exists(marker)) return false;
        var record = System.Text.Json.JsonSerializer.Deserialize<DenuvoFixRecord>(File.ReadAllText(marker), JsonOpts);
        if (record?.LuaPath is { } lua) return File.Exists(lua) && FileHash.Matches(lua, record.LuaHash);
        // Older markers did not note the lua: only a game with no lua at all is certainly not applied.
        return luaDir is null || File.Exists(Path.Combine(luaDir, $"{appId}.lua"));
    }

    /// <summary>
    /// True when an applied fix holds this game's version, so its lua must not be refreshed: the fix's own
    /// lua is still the live one, or the fix's files are in the game and the lua pins depots.
    /// </summary>
    internal static bool FixPinsVersion(long appId, string? installDir, string luaPath, string stateRoot)
    {
        string dir = Path.Combine(stateRoot, "fixstate", appId.ToString());
        try
        {
            if (Directory.Exists(dir))
                foreach (string marker in Directory.GetFiles(dir, "*.json"))
                    try { if (MarkerStillHolds(marker, appId, Path.GetDirectoryName(luaPath))) return true; }
                    catch (System.Text.Json.JsonException) { /* a damaged marker says nothing */ }
        }
        catch { return true; } // cannot tell: leave the game alone
        return RecordedFixes(appId, installDir).Count > 0
            && LuaFileParser.Parse(luaPath, appId)?.HasActivePins != false;
    }

    /// <summary>True when this fix is already applied: the revert record written by the "fix" slot, or
    /// (for manifest-only fixes) the manifest-applied marker.</summary>
    internal static bool IsFixApplied(long appId, string? installDir, DenuvoFix fix, string? stateRoot = null, string? luaDir = null)
    {
        if (installDir is not null)
        {
            try { if (File.Exists(GetFixRecordPath(installDir, fix.Id))) return true; } catch { }
        }
        if (!fix.HasFix && fix.HasManifest)
        {
            try { return MarkerStillHolds(ManifestMarkerPath(appId, fix.Id, stateRoot), appId, luaDir); } catch { }
        }
        return false;
    }

    /// <summary>See <see cref="FixPinGuard"/>. Null when Steam is not located.</summary>
    internal FixPinGuard? GuardPin(long appId)
    {
        try { return installer.LuaPath(appId) is { } path ? new FixPinGuard(path) : null; }
        catch (Exception ex) { PluginLog.Log($"fix pin guard appid={appId}: {ex.Message}"); return null; }
    }

    internal void UndoPin(FixPinGuard? pin, long appId, string fixId)
    {
        try
        {
            if (pin?.Rollback() != true) return;
            try { File.Delete(ManifestMarkerPath(appId, fixId, fixIndex.Dir)); } catch { /* only a convenience marker */ }
            installer.NotifyLuaRestored(appId);
            PluginLog.Log($"fix {fixId} appid={appId}: files not applied, previous lua restored");
        }
        catch (Exception ex) { PluginLog.Log($"fix {fixId} appid={appId}: could not restore the previous lua ({ex.Message})"); }
    }

    internal void RedoPin(FixPinGuard? pin, long appId)
    {
        try { if (pin?.Reapply() == true) installer.NotifyLuaRestored(appId); }
        catch (Exception ex) { PluginLog.Log($"fix appid={appId}: could not pin the build again ({ex.Message})"); }
    }

    private static void SaveFixCache(string cachePath, string sourcePath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            File.Copy(sourcePath, cachePath, overwrite: true);
        }
        catch { /* cache is best-effort */ }
    }

    private static string StageTextFile(string fileName, string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "downloads");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + "_" + fileName);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>
    /// Which stored lua may stand in for a failed download: the exact pinned build when one is asked for,
    /// else ONLY the plain "default" variant. A "build" or preset variant is never a substitute for a normal
    /// add: it is version-pinned, so installing it would silently put the user on an old build. Same rule as
    /// <c>PluginAddService.TryApplyVaultLua</c>.
    /// </summary>
    internal static LuaVariant? PickFallbackVariant(IReadOnlyList<LuaVariant> variants, string? buildId) =>
        string.IsNullOrWhiteSpace(buildId)
            ? variants.FirstOrDefault(v => v.Kind == LuaVariantKind.Default)
            : variants.FirstOrDefault(v => v.Kind == LuaVariantKind.Build && v.BuildId == buildId);

    /// <summary>Local luavault text for this app (see <see cref="PickFallbackVariant"/>). Null when the
    /// vault has nothing usable.</summary>
    private string? TryGetVaultLua(long appId, string? buildId = null)
    {
        try
        {
            LuaVariant? pick = PickFallbackVariant(vault.GetVariants(appId), buildId);
            if (pick is null) return null;
            string text = vault.ReadText(appId, pick.Hash);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch { return null; }
    }

    /// <summary>Whether Steam needs an access code for a game; false when it cannot be told. Tests replace it.</summary>
    internal Func<long, CancellationToken, Task<bool>> NeedsAccessCode { get; init; } = async (appId, ct) =>
    {
        if (depotInfo is null) return false;
        var info = depotInfo.GetAsync(appId, ct);
        return await Task.WhenAny(info, Task.Delay(TimeSpan.FromSeconds(8), ct)) == info && await info is { NeedsAccessCode: true };
    };

    /// <summary>
    /// A few games cannot be installed without the line <c>addtoken(appid, "code")</c>: Steam gives no folder for
    /// them and stops at "Invalid install path". A lua that came without it gets the line from another copy of the
    /// game's lua. When no copy has it nothing is added, and the message says why.
    /// </summary>
    private async Task<DownloadedFile> WithAccessCodeAsync(long appId, DownloadedFile file, CancellationToken ct)
    {
        try
        {
            // Only a clear yes stops an add: a file this cannot read goes on to the install, which judges it.
            bool missing;
            try
            {
                missing = AccessCode.ReadLua(file.FilePath, appId) is { } lua && AccessCode.LineIn(lua, appId) is null && await NeedsAccessCode(appId, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                PluginLog.Log($"ManifestDownload appid={appId}: access code not checked ({ex.Message})");
                return file;
            }
            if (!missing) return file;

            string? live = installer?.ReadInstalledLua(appId);
            string? line = live is null ? null : AccessCode.LineIn(File.ReadAllText(live), appId);
            string from = "the lua in use";
            if (line is null && vault is not null)
            {
                from = "a saved copy";
                line = vault.GetVariants(appId).Select(v => AccessCode.LineIn(vault.ReadText(appId, v.Hash), appId)).FirstOrDefault(l => l is not null);
            }
            if (line is null && file.Provider?.StartsWith("Ryuu", StringComparison.OrdinalIgnoreCase) != true
                && settings.RyuuAuthKey is { } key && !string.IsNullOrWhiteSpace(key)
                && !string.Equals(settings.RyuuMode, "off", StringComparison.OrdinalIgnoreCase))
            {
                from = "Ryuu's Manifest";
                string? other = null;
                try
                {
                    other = (await api.DownloadRyuuLuaAsync(appId.ToString(), key, null, ct)).FilePath;
                    line = AccessCode.ReadLua(other, appId) is { } text ? AccessCode.LineIn(text, appId) : null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    PluginLog.Log($"ManifestDownload appid={appId}: no access code from Ryuu's Manifest ({ex.Message})");
                }
                finally { if (other is not null) DeleteStaged(other); }
            }
            if (line is not null)
            {
                AccessCode.Append(file.FilePath, appId, line);
                PluginLog.Log($"ManifestDownload appid={appId}: access code added from {from}");
                return file;
            }
            // Steam already knows an installed game: its update goes on as before.
            if (live is not null && library?.GetInstallDir(appId) is not null) return file;
            PluginLog.Log($"ManifestDownload appid={appId}: Steam needs an access code and no source has it");
        }
        catch { DeleteStaged(file.FilePath); throw; }
        DeleteStaged(file.FilePath);
        throw new ApiException(Resources.Strings.Add_Err_AccessCode);
    }

    private async Task<DownloadedFile> DownloadManifestWithFallbackAsync(
        long appId, string sourceName, string? gameName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string mode = settings.RyuuMode; // "fallback" (default) | "primary" | "off"
        string? ryuuKey = settings.RyuuAuthKey;
        bool ryuuEnabled = !string.IsNullOrWhiteSpace(ryuuKey) && !string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase);
        bool ryuuFirst = ryuuEnabled && string.Equals(mode, "primary", StringComparison.OrdinalIgnoreCase);
        string? ryuuFirstError = null;

        // Provider option: "Ryuu's Manifest first" (uses Ryuu's own quota; lua.tools and luavault remain
        // as fallbacks). With the default "fallback" mode lua.tools is tried first and Ryuu only kicks in
        // when lua.tools fails (quota/network) and there is no local copy.
        if (ryuuFirst)
        {
            try
            {
                var ryuu = await api.DownloadRyuuLuaAsync(appId.ToString(), ryuuKey!, progress, ct);
                PluginLog.Log($"ManifestDownload appid={appId}: using Ryuu's Manifest first (mode=primary, {ryuu.FileName})");
                return ryuu;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception rex)
            {
                ryuuFirstError = rex.Message;
                PluginLog.Log($"ManifestDownload appid={appId}: Ryuu's Manifest (primary) failed ({rex.Message}); falling back to lua.tools");
            }
        }

        try
        {
            var dl = await api.DownloadManifestAsync(appId.ToString(), sourceName, gameName, progress, ct);
            return dl with { Provider = SourceMeta.Get(sourceName).DisplayName ?? sourceName };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // 1) Local copy first: the luavault lua (no network, no quota anywhere).
            string? vaultText = TryGetVaultLua(appId);
            if (vaultText is not null)
            {
                PluginLog.Log($"ManifestDownload appid={appId}: server failed ({ex.Message}); using local luavault lua");
                string staged = StageTextFile($"{appId}.lua", vaultText);
                return new DownloadedFile(staged, $"{appId}.lua") { Provider = Resources.Strings.Provider_LocalCache };
            }
            // 2) Optional Ryuu's Manifest fallback (only when configured and not used first already).
            if (ryuuEnabled && !ryuuFirst)
            {
                try
                {
                    var ryuu = await api.DownloadRyuuLuaAsync(appId.ToString(), ryuuKey!, progress, ct);
                    PluginLog.Log($"ManifestDownload appid={appId}: server failed ({ex.Message}); using Ryuu's Manifest fallback ({ryuu.FileName})");
                    return ryuu;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ryyuEx)
                {
                    PluginLog.Log($"ManifestDownload appid={appId}: Ryuu's Manifest fallback failed ({ryyuEx.Message})");
                    throw BothProvidersFailed(ex, ryyuEx.Message);
                }
            }
            else if (ryuuFirst && !string.IsNullOrEmpty(ryuuFirstError))
            {
                PluginLog.Log($"ManifestDownload appid={appId}: lua.tools also failed ({ex.Message}); Ryuu error was: {ryuuFirstError}");
                throw BothProvidersFailed(ex, ryuuFirstError);
            }
            else if (!ryuuEnabled)
            {
                PluginLog.Log($"ManifestDownload appid={appId}: no local luavault copy; Ryuu's Manifest is not configured/enabled (Settings)");
            }
            throw;
        }
    }

    /// <summary>
    /// Name both failures. Showing only the lua.tools one ("Daily limit reached") hides what the user can
    /// fix: an expired Ryuu key or Ryuu's own limit.
    /// </summary>
    internal static ApiException BothProvidersFailed(Exception primary, string ryuuMessage)
    {
        const string prefix = "Ryuu's Manifest";
        string first = primary is ApiException or AuthException ? primary.Message : Resources.Strings.Add_Err_Download;
        string second = ryuuMessage.StartsWith(prefix, StringComparison.Ordinal) ? ryuuMessage : $"{prefix}: {ryuuMessage}";
        return new ApiException($"{first}\n{second}", (primary as ApiException)?.Status);
    }

    /// <summary>Download for a Ryuu's Manifest fix (id "ryuu:&lt;filename&gt;"): generator.ryuu.lol/fixes
    /// with the user's auth_key; falls back to the local fixcache when Ryuu fails (401/quota/network).</summary>
    private async Task<DownloadedFile> DownloadRyuuFixWithFallbackAsync(
        string fixId, long appId, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string cache = FixCachePath(appId, fixId, "fix", fallbackName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? fallbackName : fallbackName + ".zip");
        string fileName = fallbackName;
        string failure = Resources.Strings.Settings_RyuuKeyPlaceholder;
        string? ryuuKey = settings.RyuuAuthKey;
        if (!string.IsNullOrWhiteSpace(ryuuKey) && !string.Equals(settings.RyuuMode, "off", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string url = await api.ResolveRyuuFixUrlAsync(appId, fileName, ct);
                var file = await api.DownloadRyuuFixAsync(appId, fileName, url, ryuuKey, progress, ct);
                SaveFixCache(cache, file.FilePath);
                PluginLog.Log($"RyuuFixDownload appid={appId} fix={fixId}: downloaded {fileName}");
                return file;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                failure = ex.Message;
                PluginLog.Log($"RyuuFixDownload appid={appId} fix={fixId}: failed ({ex.Message}); trying local fixcache");
            }
        }
        // Replay from the local fixcache when Ryuu refuses/fails (e.g. 50/day limit or offline).
        if (File.Exists(cache) && new FileInfo(cache).Length > 0)
        {
            string dir = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "downloads");
            Directory.CreateDirectory(dir);
            string staged = Path.Combine(dir, Guid.NewGuid().ToString("N") + "_" + fileName);
            File.Copy(cache, staged, overwrite: true);
            PluginLog.Log($"RyuuFixDownload appid={appId} fix={fixId}: using local fixcache for {fileName}");
            return new DownloadedFile(staged, fileName);
        }
        throw new ApiException("Ryuu's Manifest: " + failure);
    }

    /// <summary>Download from online-fix.me; the copy of an earlier download serves when the site fails.</summary>
    private async Task<DownloadedFile> DownloadOnlineFixAsync(
        string fixId, long appId, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string cache = FixCachePath(appId, fixId, "fix", fallbackName);
        try
        {
            var file = await onlineFix!.DownloadAsync(fixId, progress, ct);
            SaveFixCache(cache, file.FilePath);
            return file;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && File.Exists(cache))
        {
            string dir = Path.Combine(HttpFileDownloader.StagingFolder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string staged = Path.Combine(dir, fallbackName);
            File.Copy(cache, staged);
            PluginLog.Log($"OnlineFixDownload appid={appId} fix={fixId}: using local fixcache ({ex.Message})");
            return new DownloadedFile(staged, fallbackName);
        }
    }

    private async Task<DownloadedFile> DownloadDenuvoWithFallbackAsync(
        string fixId, string slot, string fallbackName, long appId, string fixTitle,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string cache = FixCachePath(appId, fixId, slot, fallbackName);
        try
        {
            var file = await api.DownloadDenuvoAsync(fixId, slot, fallbackName, progress, ct);
            SaveFixCache(cache, file.FilePath);
            return file;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // 1) same slot downloaded successfully before: replay from the local fix cache.
            if (File.Exists(cache) && new FileInfo(cache).Length > 0)
            {
                string dir = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "downloads");
                Directory.CreateDirectory(dir);
                string staged = Path.Combine(dir, Guid.NewGuid().ToString("N") + "_" + fallbackName);
                File.Copy(cache, staged, overwrite: true);
                PluginLog.Log($"DenuvoDownload fix={fixId} slot={slot}: server failed ({ex.Message}); using local fix cache");
                return new DownloadedFile(staged, fallbackName);
            }
            // 2) manifest slot: the pinned build lua may already be in the luavault (captured when the
            //    fix was installed before). Match the build id in the filename ("<appid>_<buildid>.lua")
            //    or in the fix title (the API uses the build id as title).
            if (slot == "manifest")
            {
                // The build id may live in the server filename ("<appid>_<buildid>.lua") OR only in the
                // fix title (the API often uses the build id as title). Try the filename first, then
                // the title, then fall back to the other one when the first lookup misses the vault.
                var mf = Regex.Match(fallbackName ?? "", @"(\d{6,})(?!.*\d)");
                var mt = Regex.Match(fixTitle ?? "", @"(\d{6,})");
                string? vaultText = null;
                string? usedBuild = null;
                foreach (var cand in new[] { mf.Success ? mf.Groups[1].Value : null, mt.Success ? mt.Groups[1].Value : null })
                {
                    if (string.IsNullOrEmpty(cand)) continue;
                    vaultText = TryGetVaultLua(appId, cand);
                    if (vaultText is not null) { usedBuild = cand; break; }
                }
                if (vaultText is not null)
                {
                    PluginLog.Log($"DenuvoDownload fix={fixId} slot=manifest: server failed ({ex.Message}); using luavault build {usedBuild}");
                    string staged = StageTextFile(fallbackName ?? "manifest.lua", vaultText);
                    return new DownloadedFile(staged, fallbackName ?? "manifest.lua");
                }
            }
            throw;
        }
    }

    /// <summary>
    /// Raw depot content for a game. ONE queue item covers the whole selection; internally it runs the
    /// downloader once per depot, in list order.
    /// </summary>
    /// <remarks>
    /// Sequential by necessity, not preference: the tool's <c>-manifestfile</c> is a single value applied
    /// to every depot in its own loop, so a batched call would feed them all the same manifest.
    /// </remarks>
    public DownloadJob CreateDepotJob(
        long appId, string gameName, IReadOnlyList<DepotSelection> selections, string outDir,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.Depot,
            $"depot:{appId}",
            appId,
            gameName,
            Resources.Strings.Downloads_Kind_Depot,
            covers.GetLocalPath(appId),
            (item, progress, ct) => RunDepotsAsync(item, appId, gameName, selections, outDir, progress, ct),
            // Nothing to install: the depots were written straight to outDir.
            (_, _, _) => Task.FromResult(new JobResult(true,
                string.Format(Resources.Strings.Depot_Status_Done, selections.Count, outDir), outDir)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            OutputPath: outDir);
    }

    /// <summary>
    /// Fetch SteamAutoCrack (installing the .NET runtime it needs first) and open it.
    /// </summary>
    /// <remarks>
    /// Modelled as a queue job so the ~100 MB first run shows real progress and can be cancelled, rather
    /// than freezing a button. It only OPENS their GUI: the shipped release has no CLI and the GUI takes
    /// no arguments, so nothing about the actual crack can be driven from here.
    /// </remarks>
    /// <param name="launchWhenDone">
    /// False for the background-update path. Finishing an update must NOT open a second SteamAutoCrack
    /// window while the user already has one open.
    /// </param>
    public DownloadJob CreateSteamAutoCrackJob(
        bool launchWhenDone = true, Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.Tool,
            "tool:steamautocrack",
            0,
            "SteamAutoCrack", // a product name; deliberately not localized
            Resources.Strings.Downloads_Kind_Tool,
            null,
            async (item, progress, ct) =>
            {
                // Runtime BEFORE the 41 MB tool: no point paying for the download if the user declines
                // the elevation prompt.
                OnUi(() => item.Detail = Resources.Strings.Downloads_SAC_GettingRuntime);
                var runtimeProgress = new ProgressRelay<double?>(f =>
                {
                    if (f is { } v) progress.Report(new DownloadProgress((long)(v * 1000), 1000));
                });
                var prepared = await sac.EnsureRuntimeAsync(runtimeProgress, ct);
                if (prepared != SacPrepareResult.Ready)
                {
                    // Declining the prompt, and "installed but needs a reboot", are both outcomes where
                    // nothing went wrong — they settle as Cancelled so the row isn't dressed as an error.
                    bool notAFailure = prepared is SacPrepareResult.RuntimeDeclined
                                              or SacPrepareResult.RuntimeNeedsRestart;
                    throw new DownloadAbortedException(prepared switch
                    {
                        SacPrepareResult.RuntimeDeclined => Resources.Strings.Err_CancelledByUser,
                        SacPrepareResult.RuntimeNeedsRestart => Resources.Strings.Downloads_SAC_Err_Restart,
                        _ => Resources.Strings.Downloads_SAC_Err_Runtime,
                    }, isCancellation: notAFailure);
                }

                OnUi(() => item.Detail = Resources.Strings.Downloads_SAC_GettingTool);
                progress.Report(new DownloadProgress(0, null)); // hand the bar back before the real download
                // force when this job was queued by the background update probe: that probe already
                // recorded the check timestamp, so the throttle would otherwise skip this download.
                string? exe = await sac.EnsureToolAsync(progress, force: !launchWhenDone, ct)
                    ?? throw new DownloadAbortedException(Resources.Strings.Downloads_SAC_Err_Tool);

                OnUi(() => item.Detail = null);
                // Directory sentinel, same as CreateDepotJob: the queue's staged-file cleanup no-ops on it.
                return new DownloadedFile(Path.GetDirectoryName(exe)!, "SteamAutoCrack");
            },
            (_, _, _) => Task.FromResult(
                !launchWhenDone ? new JobResult(true, Resources.Strings.Downloads_SAC_Updated)
                : sac.Launch() ? new JobResult(true, Resources.Strings.Downloads_SAC_Launched)
                : new JobResult(false, Resources.Strings.Downloads_SAC_Err_Launch)),
            ConfirmAsync: null,
            OnFinished: onFinished);
    }

    private async Task<DownloadedFile> RunDepotsAsync(
        DownloadItem item, long appId, string gameName, IReadOnlyList<DepotSelection> selections,
        string outDir, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var keys = depotTool.ResolveKeys(appId);
        if (keys.Count == 0) throw new DownloadAbortedException(Resources.Strings.Depot_Err_NoKeys);

        // Sampled ONCE, before anything runs. Checking it inside the loop would be self-fulfilling:
        // the first depot creates outDir, so every later depot would see it and think a previous session
        // had written there. (Harmless in cost — a depot whose files don't exist yet validates nothing —
        // but the intent is "did an earlier run leave partial files here", which is only true up front.)
        bool outDirExisted = Directory.Exists(outDir);

        // ── Phase 0: the downloader itself ───────────────────────────────────────────────────────────
        // Hoisted out of the per-depot loop so the ~37 MB first fetch (and any update) happens once, with
        // visible progress. RunAsync still calls EnsureToolAsync per depot, but those hit its fast path.
        OnUi(() => item.Detail = Resources.Strings.Downloads_Depots_GettingTool);
        if (await depotTool.EnsureToolAsync(progress, ct) is null)
            throw new DownloadAbortedException(Resources.Strings.Depot_Err_Tool);

        // Hand the bar back. On a fresh install the step above just drove it to 100% against the tool's
        // own size; leaving it there would show a full bar through Phase 1 and then snap to 0% when the
        // depots start. A null total reads as indeterminate until Phase 2 knows the real one.
        progress.Report(new DownloadProgress(0, null));

        // ── Phase 1: resolve EVERYTHING before a single byte is written ──────────────────────────────
        // Sizes for every selection (including finished ones, so a resumed job's baseline is right), and
        // manifests only for what's left to do. Doing this inside the download loop meant a manifest that
        // couldn't be fetched aborted the job after earlier depots had already pulled tens of GB, and it
        // left the free-space check below summing 0 for every unresolved shared depot.
        var resolved = new List<DepotSelection>(selections.Count);
        for (int i = 0; i < selections.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            // Formatted into a local BEFORE the closure: `i` is a for-loop variable, so it is shared
            // across iterations and would have moved on by the time the dispatcher ran the lambda.
            string prep = string.Format(Resources.Strings.Downloads_Depots_Preparing, i + 1, selections.Count);
            OnUi(() => item.Detail = prep);

            // A shared redistributable carries no gid or size in the game's own app-info (it's a
            // three-field stub pointing at the owning app), so both are resolved here rather than at
            // pick time. Cached per app by SteamDepotInfo, and the owner is app 228980 for nearly
            // every game, so this costs one lookup per session across all downloads.
            var sized = await ResolveSharedAsync(selections[i], ct);

            // Resolve the manifest, fetching it into depotcache if Steam doesn't already have it. This is
            // what lets a depot be downloaded at all when the game was added with "Auto Update Apps" on,
            // which comments out the pins and skips the manifest files. Skipped for a depot already
            // finished — its bytes are on disk and nothing will re-read the manifest.
            // `prep` (not the download-phase caption) is the step text here: EnsureManifestAsync appends
            // "· fetching manifest" to whatever it's given, so passing the other string would relabel the
            // row mid-pre-flight as though depots were already downloading.
            if (!item.CompletedDepots.Contains(sized.DepotId))
            {
                sized = sized with { ManifestPath = await EnsureManifestAsync(item, sized, prep, ct) };

                // Without a key the tool cannot decrypt a single chunk, and a depot that fails aborts the
                // whole job below — so refuse here, before anything is written, naming the depot instead
                // of surfacing the downloader's own "No valid depot key" much later.
                if (!keys.TryGetValue(sized.DepotId, out string? hex) || !TryParseKey(hex, out byte[] key))
                    throw new DownloadAbortedException(
                        string.Format(Resources.Strings.Depot_Err_NoKeyFor, sized.DepotId));

                // A key that exists but is WRONG can only be caught when the manifest still has its
                // filenames encrypted, which is the small minority — see ManifestFile.KeyLooksValid.
                if (!ManifestFile.KeyLooksValid(sized.ManifestPath, key))
                    throw new DownloadAbortedException(
                        string.Format(Resources.Strings.Depot_Err_BadKey, sized.DepotId));
            }

            // The manifest's own cb_disk_original beats app info's size: it is exact, and app info may
            // not have carried a size at all (a token-gated app returns no depot list, so those depots
            // arrive here as 0 and would otherwise be budgeted as free).
            if (ManifestFile.TryRead(sized.ManifestPath) is { SizeOnDisk: > 0 } info)
                sized = sized with { Size = info.SizeOnDisk };

            resolved.Add(sized);
        }

        // ── Phase 2: budget, now that the sizes are real ─────────────────────────────────────────────
        // Refuse up front rather than part-way through. The downloader pre-allocates every file at its
        // full size BEFORE fetching a byte, so a short disk fails almost immediately — but only after it
        // has already created multi-GB of zero-filled files. Checking here also gives a message that says
        // what's actually wrong instead of a raw allocation error.
        long totalSize = resolved.Sum(s => s.Size);
        long needed = resolved.Where(s => !item.CompletedDepots.Contains(s.DepotId)).Sum(s => s.Size);
        if (needed > 0 && DepotDownloaderService.FreeSpaceFor(outDir) is { } free && free < needed)
            throw new DownloadAbortedException(string.Format(
                Resources.Strings.Depot_Err_NoSpace, ByteFormat.Size(needed), ByteFormat.Size(free)));

        // ── Phase 3: download ────────────────────────────────────────────────────────────────────────
        string keysFile = DepotDownloaderService.WriteKeysFile(keys);
        try
        {
            long done = 0;
            for (int i = 0; i < resolved.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var ready = resolved[i];

                // Resume skips what's already finished rather than re-hashing tens of GB. Its size is the
                // resolved one, so a finished shared depot no longer contributes 0 to the baseline.
                if (item.CompletedDepots.Contains(ready.DepotId)) { done += ready.Size; continue; }

                // Re-checked per depot, not just once up front: the volume is shared with everything else
                // on the machine, so a budget that cleared at the start can be gone by depot 12. Running
                // out mid-download is not reported as a disk error — the tool simply stops printing, and
                // the silence watchdog kills it ten minutes later as a "timeout", which explains nothing.
                if (ready.Size > 0 && DepotDownloaderService.FreeSpaceFor(outDir) is { } left
                    && left < ready.Size)
                    throw new DownloadAbortedException(string.Format(
                        Resources.Strings.Depot_Err_NoSpace,
                        ByteFormat.Size(ready.Size), ByteFormat.Size(left)));

                string step = string.Format(Resources.Strings.Downloads_Depots_Progress, i + 1, resolved.Count);
                OnUi(() => item.Detail = step);

                // Only the FIRST depot after a resume is the partially-written one, so only it needs the
                // (expensive) re-hash. Consume the flag so later depots download at full speed.
                //
                // An existing output folder forces the same treatment even on a fresh item: it means a
                // previous session already wrote here, and CompletedDepots does not survive an app
                // restart. Skipping validation there would hand back a half-written file reported as
                // complete, which is this tool's worst failure mode.
                bool validate = item.NeedsValidate || outDirExisted;
                item.NeedsValidate = false;

                long baseBytes = done;
                var relay = new ProgressRelay<double>(f =>
                    progress.Report(new DownloadProgress(baseBytes + (long)(f * ready.Size), totalSize)));

                // The phase is PARSED from the downloader's own output rather than guessed. A big depot
                // pre-allocates every new file at full size before fetching a byte, so the row used to sit
                // at "Downloading - 0 B of 4.49 GB" looking hung for minutes. Reported only on change.
                var phases = new ProgressRelay<DepotPhase>(ph => OnUi(() =>
                {
                    item.Detail = ph switch
                    {
                        DepotPhase.PreAllocating => $"{step} · {Resources.Strings.Downloads_Depot_PreAllocating}",
                        DepotPhase.Validating => $"{step} · {Resources.Strings.Downloads_Depot_Validating}",
                        DepotPhase.Manifest => $"{step} · {Resources.Strings.Downloads_Depot_FetchingManifest}",
                        _ => step,
                    };

                    // Verifying is a real status (it gates Pause and the label), so keep driving it -
                    // but from what the tool actually reports, not from "validate was requested and no
                    // bytes have arrived yet", which also covered pre-allocation and plain slow starts.
                    item.Status = ph == DepotPhase.Validating
                        ? DownloadStatus.Verifying
                        : DownloadStatus.Downloading;
                }));

                // Recorded so a cancel can delete exactly what this download created. Collected off the
                // UI thread on purpose: a big depot reports thousands of files and none of it is visible.
                var created = new ProgressRelay<string>(path => item.CreatedFiles.Add(path));

                var res = await depotTool.RunAsync(
                    appId, ready, keysFile, outDir, validate, relay, ct, phases, created);
                if (!res.Ok)
                    throw new DownloadAbortedException(res.Error == "tool"
                        ? Resources.Strings.Depot_Err_Tool
                        : string.Format(Resources.Strings.Depot_Err_Failed, ready.DepotId, res.Error ?? ""));

                item.CompletedDepots.Add(ready.DepotId);
                done += ready.Size;
                progress.Report(new DownloadProgress(done, totalSize));
            }

            OnUi(() => item.Detail = null);
            // Sentinel for the queue's file plumbing: a directory, so the staged-file cleanup no-ops on it.
            return new DownloadedFile(outDir, gameName);
        }
        finally
        {
            DeleteStaged(keysFile); // holds decryption keys; never leave it lying around
        }
    }

    /// <summary>
    /// A depot key as bytes. Keys come from a lua file and from Steam's config.vdf, so a malformed one is
    /// a real possibility and reads the same as having no key at all: the download cannot proceed.
    /// </summary>
    private static bool TryParseKey(string? hex, out byte[] key)
    {
        key = [];
        if (hex is not { Length: 64 }) return false; // AES-256, hex-encoded
        try { key = Convert.FromHexString(hex); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>
    /// Fill in a shared depot's manifest id and size from the app that actually owns its content.
    /// Returns the selection unchanged for an ordinary depot (one that already declares its own gid).
    /// </summary>
    private async Task<DepotSelection> ResolveSharedAsync(DepotSelection sel, CancellationToken ct)
    {
        if (sel.ManifestId is not null || sel.FromAppId is not { } owner) return sel;

        var info = await depotInfo.GetAsync(owner, ct);
        ct.ThrowIfCancellationRequested(); // it answers null for a cancel too
        if (info?.Depots.FirstOrDefault(d => d.Id == sel.DepotId) is not { PublicManifestId: not null } owned)
            throw new DownloadAbortedException(Resources.Strings.Depot_Err_NoManifest);

        return sel with { ManifestId = owned.PublicManifestId, Size = owned.Size };
    }

    /// <summary>
    /// The depotcache path for a depot's manifest, fetching it from the API and installing it there if
    /// it's missing. Never returns null — it throws with a user-facing reason instead.
    /// </summary>
    private async Task<string> EnsureManifestAsync(
        DownloadItem item, DepotSelection sel, string step, CancellationToken ct)
    {
        // Already on disk (a previous run, a pinned install, or Steam's own copy): no request at all.
        // ResolveManifestPath only accepts a file that actually parses as this depot's manifest.
        if (depotTool.ResolveManifestPath(sel.DepotId, sel.ManifestId!) is { } have) return have;

        // Nothing usable — but something may still be sitting there under the right name. It has to go
        // before the fetch, or InstallManifestFile will skip the copy and hand the bad file straight back.
        depotTool.DiscardCachedManifest(sel.DepotId, sel.ManifestId!);

        if (!depotTool.CanFetchManifests)
            throw new DownloadAbortedException(Resources.Strings.Depot_Err_SignIn);

        OnUi(() => item.Detail = $"{step} · {Resources.Strings.Downloads_Depot_FetchingManifest}");

        DownloadedFile staged;
        try
        {
            staged = await api.DownloadDepotManifestAsync(sel.DepotId, sel.ManifestId!, null, ct);
        }
        catch (AuthException)
        {
            // Signed out between opening the picker and the download starting.
            throw new DownloadAbortedException(Resources.Strings.Depot_Err_SignIn);
        }

        // The API is expected to serve raw manifest bytes, but has been observed returning them inside
        // a ZIP (a single entry named "z"). Sniff rather than assume, exactly as InstallManifest does for
        // lua/zip: writing the wrapper into depotcache yields a file SteamKit rejects with
        // "Unrecognized magic value 4034B50" (0x04034B50 being the PK header), and it is sticky
        // once written because InstallManifestFile skips an existing destination.
        string unzipDir = Path.Combine(Path.GetDirectoryName(staged.FilePath)!, "mf_" + Guid.NewGuid().ToString("N"));
        try
        {
            string manifestFile = staged.FilePath;
            if (IsZip(staged.FilePath))
            {
                Directory.CreateDirectory(unzipDir);
                using var archive = ZipFile.OpenRead(staged.FilePath);
                var entry = archive.Entries.FirstOrDefault(e => !string.IsNullOrEmpty(e.Name))
                    ?? throw new DownloadAbortedException(Resources.Strings.Depot_Err_NoManifest);

                // InstallManifestFile names the destination after this file, so it must already carry
                // the <depot>_<manifest>.manifest name; the entry inside the zip is just called "z".
                manifestFile = Path.Combine(unzipDir, $"{sel.DepotId}_{sel.ManifestId}.manifest");
                entry.ExtractToFile(manifestFile, overwrite: true);
            }

            // Check BEFORE writing. A bad file that reaches depotcache is sticky, so every later run
            // resolves it locally and fails identically with no way back short of deleting it by hand.
            if (!IsSteamManifest(manifestFile))
                throw new DownloadAbortedException(Resources.Strings.Depot_Err_NoManifest);

            // Reuse the same depotcache write that manifest installs already use: it keeps the
            // <depot>_<manifest>.manifest name, skips an identical existing file and stamps the mtime.
            var result = installer.InstallManifestFile(manifestFile);
            if (result.AnyFailed)
                throw new DownloadAbortedException(result.Error ?? Resources.Strings.Depot_Err_NoManifest);
        }
        finally
        {
            DeleteStaged(staged.FilePath);
            try { if (Directory.Exists(unzipDir)) Directory.Delete(unzipDir, recursive: true); } catch { }
        }

        OnUi(() => item.Detail = step);

        return depotTool.ResolveManifestPath(sel.DepotId, sel.ManifestId!)
               ?? throw new DownloadAbortedException(Resources.Strings.Depot_Err_NoManifest);
    }

    /// <summary>Marshal an observable-property write onto the dispatcher (this runs on a worker).</summary>
    private static void OnUi(Action a) =>
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(a);

    // ── Install phases ───────────────────────────────────────────────

    /// <summary>
    /// Install a downloaded manifest/lua into Steam and turn the result into a user-facing message.
    /// </summary>
    /// <remarks>
    /// The file is always staged as "&lt;appid&gt;.zip", but some sources return a BARE .lua with no zip
    /// wrapper. Unzipping that throws "End of Central Directory record could not be found", so the
    /// bytes are sniffed rather than the extension trusted.
    /// </remarks>
    private JobResult InstallManifest(DownloadedFile file, long appId, string gameName)
    {
        try
        {
            var result = IsZip(file.FilePath)
                ? installer.InstallZip(file.FilePath, appId)
                : installer.InstallLua(file.FilePath, appId);

            if (result.Error is not null) return new JobResult(false, result.Error);
            if (result.AnyFailed)
                return new JobResult(false,
                    string.Format(Resources.Strings.Add_Status_InstallFailed, result.Failed.Count));
            if (!result.LuaInstalled && result.ManifestCount == 0) // an archive with nothing for Steam in it
                return new JobResult(false, Resources.Strings.Add_Err_Download);

            string message = result.ManifestCount > 0
                ? string.Format(Resources.Strings.Add_Status_AddedManifests, gameName, result.ManifestCount)
                : string.Format(Resources.Strings.Add_Status_AddedFetch, gameName);

            // Where it LANDED, not where it was staged: file.FilePath is deleted by the finally below,
            // so returning it handed callers a path guaranteed not to exist.
            return new JobResult(true, message, installer.ReadInstalledLua(appId)) { Provider = file.Provider };
        }
        finally
        {
            DeleteStaged(file.FilePath); // consumed by the install
        }
    }

    /// <summary>
    /// Denuvo manifest slot: force-locked install (version-pinned so an auto-update can't break the fix).
    /// </summary>
    /// <remarks>
    /// This used to call <c>SteamService.RestartSteam()</c> unconditionally and without asking, which
    /// killed Steam and every running game on each fix install. OpenSteamTools/BetterSteamTools watch
    /// the lua directories listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c> — which includes the
    /// <c>config/stplug-in</c> we just wrote to — so the write itself applies the change live.
    /// </remarks>
    private JobResult InstallDenuvoManifest(DownloadedFile file, long appId, string gameName, string fixId)
    {
        try
        {
            // Sniff the bytes (PK magic), never the extension: the server/R2 naming is unreliable
            // (zip bytes under .lua corrupts the live lua; bare lua under .zip fails to unzip).
            bool isZip = IsZip(file.FilePath);
            var result = isZip
                ? installer.InstallZip(file.FilePath, appId, forceLocked: true)
                : installer.InstallLuaFile(file.FilePath, appId, forceLocked: true);

            if (result.AnyFailed || (!result.LuaInstalled && result.ManifestCount == 0))
            {
                string err = result.Error ?? Resources.Strings.Fixes_Toast_InstallFailed_Body;
                toast.Show(Resources.Strings.Fixes_Toast_InstallFailed, err, error: true);
                return new JobResult(false, err);
            }

            // Remember that the manifest (version pin) landed so a manifest-only fix reads as applied
            // and is not downloaded again (a manifest-only apply used to leave no trace at all).
            try
            {
                string marker = ManifestMarkerPath(appId, fixId, fixIndex.Dir);
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, SerializeRecord(new DenuvoFixRecord
                {
                    AppId = appId,
                    FixId = fixId,
                    AppliedAt = DateTimeOffset.UtcNow.ToString("o"),
                    LuaPath = installer.LuaPath(appId),
                    LuaHash = FileHash.Sha256(installer.LuaPath(appId)),
                }));
            }
            catch { /* marker is a convenience; the lua is already installed */ }

            string message = string.Format(Resources.Strings.Fixes_Toast_FixInstalled_Body, gameName);
            toast.Show(Resources.Strings.Fixes_Toast_FixInstalled, message);
            return new JobResult(true, message, installer.ReadInstalledLua(appId)); // see InstallManifest
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    /// <summary>Test seam: stands in for the process dying after the files were written.</summary>
    internal Action? BeforeSettle;

    /// <summary>Denuvo fix slot: extract into the game folder. Only possible if the game is installed.
    /// Existing files are backed up as .bak inside .luatools-fix/ so the fix can be reverted.</summary>
    /// <remarks>
    /// Runs in four phases, because the revert record is the ONLY thing that makes a fix undoable and
    /// <c>FixesViewModel</c> keys the Revert button off that file existing:
    ///
    /// <list type="number">
    /// <item><b>Plan</b> — decide modified-vs-added from <c>File.Exists</c> alone. Nothing is written.</item>
    /// <item><b>Commit</b> — write a provisional record listing every planned entry. If this fails the
    /// apply stops here, untouched. Previously the record was written LAST inside an empty
    /// <c>catch {}</c>, so a locked or unwritable path silently "succeeded" and left .bak files with
    /// nothing indexing them and no Revert button that would ever appear.</item>
    /// <item><b>Apply</b> — back up, extract, and build the real entry list with hashes.</item>
    /// <item><b>Settle</b> — rewrite the record with what actually happened.</item>
    /// </list>
    ///
    /// Phase 4 is not tidiness. The provisional record describes INTENT, and an entry whose backup threw
    /// would claim a <c>.bak</c> that was never written — which the revert now (correctly) treats as a
    /// hard error, making a partial apply permanently un-revertable. It is also the only place
    /// <c>HashAfter</c> can come from, since that is unknowable until the file has been extracted.
    /// So the record starts as a promise and ends as a fact, and a crash in between still leaves
    /// something the user can revert.
    /// </remarks>
    private JobResult ApplyDenuvoFix(DownloadedFile file, long appId, string fixId, string gameName, CancellationToken ct = default)
    {
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null)
            {
                string err = string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, gameName);
                toast.Show(Resources.Strings.Fixes_Toast_GameNotFound, err, error: true);
                return new JobResult(false, err);
            }

            string fixKey = SafeFixKey(fixId);
            string fixDir = Path.Combine(installDir, FixRecordDir);
            string recordPath = Path.Combine(fixDir, $"{fixKey}.json");

            var record = new DenuvoFixRecord
            {
                AppId = appId,
                FixId = fixId,
                AppliedAt = DateTimeOffset.UtcNow.ToString("o"),
            };

            // A retry from the Downloads page runs on top of what the first attempt left. Its record is
            // the only proof of which files the fix created and which originals are backed up.
            bool hadRecord = File.Exists(recordPath);
            var previous = new Dictionary<string, DenuvoFixRecordEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var old in ReadFixRecord(recordPath)?.Files ?? []) previous[old.RelativePath] = old;

            // ── Phase 1: plan. File.Exists only; nothing on disk changes yet. ──────────────────────
            using var archive = ZipFile.OpenRead(file.FilePath);
            string gameRoot = OnlineFixSite.IsOnlineFix(fixId) ? GameRoot(installDir, archive) : "";
            var plan = new List<(string RelPath, string Dest, string? BakRel, ZipArchiveEntry Entry)>();
            int failed = 0;
            // Upper bounds against a hostile/corrupt zip (zip bomb filling the disk).
            const long MaxEntryBytes = 8L * 1024 * 1024 * 1024;
            const long MaxTotalBytes = 32L * 1024 * 1024 * 1024;
            long plannedBytes = 0;

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                // Never let a fix archive write into the revert-record folder: a planted record could
                // forge another fix's backup mapping (or its own record with null hashes). Real game
                // files never live under .luatools-fix/.
                // A zip entry naming its way out of the game folder is never legitimate either; skip it and
                // count it, rather than writing wherever it points.
                if (ResolveInside(installDir, gameRoot + entry.FullName) is not { } dest
                    || IsInRecordDir(installDir, dest)) { failed++; continue; }
                // One spelling per file: two entries for the same one ("Game.dll" and "game.dll") would each take
                // a backup, the second of what the first had just written. The last one wins, as in any extractor.
                string relPath = Path.GetRelativePath(installDir, dest).Replace('\\', '/');
                plan.RemoveAll(p => string.Equals(p.Dest, dest, StringComparison.OrdinalIgnoreCase));
                if (entry.Length > MaxEntryBytes || (plannedBytes += entry.Length) > MaxTotalBytes) { failed++; continue; }

                // Backups are keyed by the FULL relative path, not just the file name: fix archives
                // routinely ship the same name in several folders (steam_api64.dll, config.ini), and
                // keying by name alone collapsed them onto one .bak. The !File.Exists guard in phase 3
                // then skipped backing the second one up while still recording it as "modified" pointing
                // at the first one's backup — so a revert restored one file with the other's contents,
                // or silently restored nothing once the .bak was consumed.
                // What an earlier attempt added is still ours to delete, and what it backed up is still the
                // original: neither must be mistaken for a game file that needs a new backup.
                var old = previous.GetValueOrDefault(relPath);
                string? bak = old?.Action == "modified" ? old.BackupPath
                    : old is not null && File.Exists(dest) && FileHash.Matches(dest, old.HashAfter) ? null
                    : File.Exists(dest) ? $"{fixKey}/{relPath}.bak" : null;
                plan.Add((relPath, dest, bak, entry));
            }

            if (plan.Any(p => IsOnlineFixFile(p.RelPath)) && OtherOnlineFixApplied(appId, installDir, fixId))
            {
                toast.Show(Resources.Strings.Fixes_Toast_CouldntApply, Resources.Strings.Fixes_Applied_Hint, error: true);
                return new JobResult(false, Resources.Strings.Fixes_Applied_Hint);
            }

            // ── Phase 2: commit. Nothing has been touched yet, so failing here costs nothing. ──────
            foreach (var (relPath, _, bakRel, _) in plan)
                record.Files.Add(new DenuvoFixRecordEntry
                {
                    RelativePath = relPath,
                    Action = bakRel is null ? "added" : "modified",
                    BackupPath = bakRel,
                });

            try
            {
                Directory.CreateDirectory(fixDir);
                record.PendingId = Guid.NewGuid();
                // The journal exists before the plan does: a plan without one cannot be trusted.
                string journal = JournalPath(recordPath, record.PendingId.Value);
                Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
                File.WriteAllBytes(journal, []);
                foreach (var old in previous.Values) AppendJournal(journal, old);
                AtomicFile.WriteAllText(recordPath, SerializeRecord(record));
            }
            catch (Exception ex)
            {
                toast.Show(Resources.Strings.Fixes_Toast_CouldntApply, ex.Message, error: true);
                return new JobResult(false, ex.Message);
            }

            // ── Phase 3: apply, recording what really happened rather than what was planned. ───────
            var applied = new List<DenuvoFixRecordEntry>(plan.Count);
            bool interrupted = false;
            var newBackups = new List<string>();

            foreach (var (relPath, dest, bakRel, entry) in plan)
            {
                if (ct.IsCancellationRequested) { interrupted = true; break; } // stop between entries, still settle below
                try
                {
                    DenuvoFixRecordEntry recordEntry;
                    if (bakRel is not null)
                    {
                        string bakAbs = Path.Combine(fixDir, bakRel);
                        // Never clobber a known-good .bak. One without a record is a leftover of a fix already
                        // reverted, and the game may have been updated since.
                        if (!File.Exists(bakAbs) || (!hadRecord && !newBackups.Contains(bakRel)))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(bakAbs)!);
                            AtomicFile.Copy(dest, bakAbs); // a torn backup would pass for the original
                            // Windows does not delete a read-only copy, and one left behind would stand
                            // for the original after the next game update.
                            File.SetAttributes(bakAbs, FileAttributes.Normal);
                            newBackups.Add(bakRel);
                        }
                        // Hash the ORIGINAL before it is overwritten; there is no second chance.
                        recordEntry = new DenuvoFixRecordEntry
                        {
                            RelativePath = relPath,
                            Action = "modified",
                            BackupPath = bakRel,
                            HashBefore = previous.GetValueOrDefault(relPath)?.HashBefore ?? FileHash.Sha256(dest),
                        };
                    }
                    else
                    {
                        recordEntry = new DenuvoFixRecordEntry { RelativePath = relPath, Action = "added" };
                    }

                    string destDir = Path.GetDirectoryName(dest)!;
                    Directory.CreateDirectory(destDir);
                    // Extract beside the destination. Opening the destination directly truncates it
                    // before decompression can discover a corrupt archive or a write failure.
                    string staged = Path.Combine(destDir, $".luatools-{Guid.NewGuid():N}.tmp");
                    bool ownsStaged = false;
                    try
                    {
                        using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            ownsStaged = true;
                            using var input = entry.Open();
                            byte[] buffer = new byte[81920];
                            long remaining = entry.Length;
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (read > remaining) throw new InvalidDataException("ZIP entry exceeds its declared length.");
                                output.Write(buffer, 0, read);
                                remaining -= read;
                            }
                            if (remaining != 0) throw new InvalidDataException("ZIP entry is shorter than its declared length.");
                        }
                        File.SetLastWriteTime(staged, entry.LastWriteTime.DateTime);
                        recordEntry.HashAfter = FileHash.Sha256(staged);
                        ct.ThrowIfCancellationRequested();
                        // Written down before the file changes, so a killed process leaves proof.
                        AppendJournal(JournalPath(recordPath, record.PendingId!.Value), recordEntry);
                        // Only this file, and only when our own fix asks for it: see BetterOnlineFix.
                        if (BetterOnlineFix.Is(fixId) && Path.GetFileName(dest).Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            AtomicFile.AllowReplace(dest);
                            if ((entry.ExternalAttributes & (int)FileAttributes.ReadOnly) != 0) File.SetAttributes(staged, FileAttributes.ReadOnly);
                        }
                        File.Move(staged, dest, overwrite: bakRel is not null || previous.ContainsKey(relPath));
                        ownsStaged = false;
                    }
                    finally
                    {
                        if (ownsStaged) try { AtomicFile.AllowReplace(staged); File.Delete(staged); } catch { /* best effort */ }
                    }
                    applied.Add(recordEntry);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { interrupted = true; break; }
                catch { failed++; } // entry stays OUT of `applied`, so the settled record won't claim it
            }

            // ── Phase 4: settle. Replace the promise with the facts. ───────────────────────────────
            // Files this attempt did not reach keep the entry an earlier one gave them.
            var written = new HashSet<string>(applied.Select(a => a.RelativePath), StringComparer.OrdinalIgnoreCase);
            var carried = previous.Values.Where(old => !written.Contains(old.RelativePath)).ToList();

            if (applied.Count == 0 && carried.Count == 0)
            {
                // Nothing landed: the provisional record is a lie (it lists files with no backup and
                // would make /fixes and the Fixes page report the fix as applied). Remove it, drop any
                // backups created for entries that then failed to extract, and do NOT index it.
                try { if (File.Exists(recordPath)) File.Delete(recordPath); } catch { }
                try
                {
                    // An unreadable earlier record may still own these backups.
                    string backupDir = Path.Combine(fixDir, fixKey);
                    if (!hadRecord && Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
                }
                catch { }
                string failErr = interrupted
                    ? Resources.Strings.Err_CancelledByUser
                    : plan.Count == 0
                        ? Resources.Strings.Fixes_Toast_InstallFailed_Body
                        : string.Format(Resources.Strings.Fixes_Toast_PartiallyApplied_Body, failed);
                if (!interrupted)
                    toast.Show(plan.Count == 0 ? Resources.Strings.Fixes_Toast_InstallFailed : Resources.Strings.Fixes_Toast_CouldntApply,
                        failErr, error: true);
                return new JobResult(false, failErr);
            }

            record.Files = [.. applied, .. carried];
            BeforeSettle?.Invoke();
            SettleFixRecord(recordPath, record);

            // A backup of a file that was never replaced would pass for its original in a later attempt,
            // even after the game was updated.
            var kept = record.Files.Select(f => f.BackupPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string unused in newBackups.Where(b => !kept.Contains(b)))
                try { File.Delete(Path.Combine(fixDir, unused)); } catch { /* best effort */ }

            // Index it even on partial failure, for the same reason the record is written: files were
            // backed up, so the fix IS applied and must be listable and revertable. The index is only a
            // hint, so a failure to update it is not a failure to apply.
            fixIndex.Add(appId, fixId, gameName, installDir, record.AppliedAt, record.Files.Count);

            if (interrupted)
            {
                string cancelErr = string.Format(Resources.Strings.Fixes_Toast_PartiallyApplied_Body, failed + (plan.Count - applied.Count));
                toast.Show(Resources.Strings.Fixes_Toast_PartiallyApplied, cancelErr, error: true);
                return new JobResult(false, cancelErr, installDir);
            }

            if (failed > 0)
            {
                string err = string.Format(Resources.Strings.Fixes_Toast_PartiallyApplied_Body, failed);
                toast.Show(Resources.Strings.Fixes_Toast_PartiallyApplied, err, error: true);
                return new JobResult(false, err);
            }

            string message = string.Format(Resources.Strings.Fixes_Toast_FixApplied_Body, gameName);
            toast.Show(Resources.Strings.Fixes_Toast_FixApplied, message);
            return new JobResult(true, message, installDir);
        }
        catch (Exception ex)
        {
            toast.Show(Resources.Strings.Fixes_Toast_CouldntApply, ex.Message, error: true);
            return new JobResult(false, ex.Message);
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    // ── Fix revert ──────────────────────────────────────────────────

    private static readonly System.Text.Json.JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    internal const string FixRecordDir = ".luatools-fix";

    /// <summary>The revert record's on-disk form. Indented because users do open these by hand.</summary>
    private static string SerializeRecord(DenuvoFixRecord record) =>
        System.Text.Json.JsonSerializer.Serialize(
            record, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// A fix id can carry `/`, `:`, and other characters that are illegal in a Windows path segment
    /// (e.g. "online-fix:5e01e852-..."). Sanitise it for use as a folder/file name while keeping the
    /// raw id in the record itself.
    /// </summary>
    internal static string SafeFixKey(string fixId)
    {
        string key = string.Concat(fixId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        // "..", "." and "" name the game's own folder or all the records, and a revert deletes what this names.
        return key.Trim('.', ' ').Length == 0 ? "_" + key.Length : key;
    }

    /// <summary>True for a path in the revert-record folder, however it is spelled ("./", "a/../", a short name).</summary>
    internal static bool IsInRecordDir(string installDir, string full)
    {
        string first = Path.GetRelativePath(installDir, full).Split('\\', '/')[0].TrimEnd('.', ' ');
        return first.Equals(FixRecordDir, StringComparison.OrdinalIgnoreCase)
            || first.StartsWith(FixRecordDir + ":", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(first, @"^LUATOO~\d|^LU[0-9A-F]{4}~\d", RegexOptions.IgnoreCase);
    }

    /// <summary>Resolve the revert-record path for a given fix inside a game's install folder.</summary>
    internal static string GetFixRecordPath(string installDir, string fixId) =>
        Path.Combine(installDir, FixRecordDir, $"{SafeFixKey(fixId)}.json");

    /// <summary>
    /// Resolve a relative path against the game folder, or null when it would escape it.
    /// </summary>
    /// <remarks>
    /// Both callers take the relative part from data we do not control: zip entry names on apply, and the
    /// revert record on revert. `Path.Combine(installDir, "../../../Windows/System32/x.dll")` happily
    /// resolves outside the game — the classic zip-slip shape — and the revert path DELETES what it
    /// resolves. The record also lives in a user-writable folder, and a fix archive can plant one for a
    /// different fix key that we would not overwrite. So neither side is trusted; both go through here.
    /// Same containment check as <c>DepotDownloaderService.TryDeleteCreatedFiles</c>.
    /// </remarks>
    internal static string? ResolveInside(string root, string relative)
    {
        try
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string full = Path.GetFullPath(Path.Combine(rootFull, relative));
            return full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? full
                : null;
        }
        catch { return null; } // malformed path (illegal chars, too long): treat as out of bounds
    }

    private static string RecoveryPath(string path, Guid id) =>
        Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), $"{id:N}.settled");

    private static string JournalPath(string path, Guid id) => Path.ChangeExtension(RecoveryPath(path, id), ".journal");

    private static void AppendJournal(string journal, DenuvoFixRecordEntry entry)
    {
        using var stream = new FileStream(journal, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(entry) + "\n"));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>What an unsettled attempt inherited plus what it got as far as writing.</summary>
    private static List<DenuvoFixRecordEntry> ReadJournal(string journal)
    {
        var entries = new List<DenuvoFixRecordEntry>();
        foreach (var line in File.ReadAllLines(journal))
        {
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<DenuvoFixRecordEntry>(line, JsonOpts) is { } entry)
                {
                    // A retry writes the same file again: the newest line describes it.
                    entries.RemoveAll(e => string.Equals(e.RelativePath, entry.RelativePath, StringComparison.OrdinalIgnoreCase));
                    entries.Add(entry);
                }
            }
            catch (System.Text.Json.JsonException) { /* a torn last line: that file was never replaced */ }
        }
        return entries;
    }

    internal static void SettleFixRecord(string path, DenuvoFixRecord record)
    {
        var id = record.PendingId!.Value;
        record.PendingId = null;
        var json = SerializeRecord(record);
        try { AtomicFile.WriteAllText(path, json); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // If the plan is locked, save the actual changes alongside this attempt's backups.
            // A second failure must surface to the caller, never report the plan as complete.
            AtomicFile.WriteAllText(RecoveryPath(path, id), json);
        }
    }

    /// <summary>Read a fix's revert record from disk, or null if it doesn't exist.</summary>
    internal static DenuvoFixRecord? ReadFixRecord(string recordPath)
    {
        try
        {
            if (!File.Exists(recordPath)) return null;
            string json = File.ReadAllText(recordPath);
            var record = System.Text.Json.JsonSerializer.Deserialize<DenuvoFixRecord>(json, JsonOpts);
            if (record?.PendingId is not Guid id) return record;
            if (!File.Exists(RecoveryPath(recordPath, id)))
            {
                record.Files = ReadJournal(JournalPath(recordPath, id)); // throws when there is none
                return record;
            }
            var recovered = System.Text.Json.JsonSerializer.Deserialize<DenuvoFixRecord>(
                File.ReadAllText(RecoveryPath(recordPath, id)), JsonOpts);
            return recovered is { PendingId: null } && recovered.AppId == record.AppId &&
                recovered.FixId == record.FixId ? recovered : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Revert a previously applied Denuvo fix: restore .bak files for modified entries, delete added
    /// files, then clean up the backup directory and the revert record.
    /// </summary>
    /// <remarks>
    /// This method is the SOLE emitter of revert feedback — done, partial, conflict, game-not-found,
    /// no-record and the catch-all — matching the apply path. Callers must not add a toast of their own:
    /// the view model used to show one on any failure, so every partial revert (the common case, from a
    /// locked file while the game is running) fired two toasts for a single action.
    /// </remarks>
    public JobResult RevertDenuvoFix(long appId, string fixId, string gameName)
    {
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null)
            {
                string err = string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, gameName);
                toast.Show(Resources.Strings.Fixes_Toast_GameNotFound, err, error: true);
                return new JobResult(false, err);
            }

            string recordPath = GetFixRecordPath(installDir, fixId);
            var record = ReadFixRecord(recordPath);
            if (record is null)
            {
                string err = Resources.Strings.Fixes_Revert_NoRecord;
                toast.Show(Resources.Strings.Fixes_Revert_Failed, err, error: true);
                return new JobResult(false, err);
            }

            int restored = 0, deleted = 0, errors = 0, conflicts = 0, kept = 0;
            string? conflictFile = null;
            // Only a file that another applied fix wrote and that is still so waits for that fix to be reverted.
            // Any other changed file was replaced by a game update or by the person, so it stays, and does not hold
            // the revert: not even when two fixes share it, which would have each one waiting for the other.
            var otherFixes = RecordedFixes(appId, installDir)
                .Where(r => !string.Equals(r.FixId, fixId, StringComparison.OrdinalIgnoreCase))
                .SelectMany(r => r.Files)
                .ToLookup(f => f.RelativePath.Replace('\\', '/'), f => f.HashAfter, StringComparer.OrdinalIgnoreCase);
            bool OnTop(DenuvoFixRecordEntry entry, string dest) =>
                otherFixes[entry.RelativePath.Replace('\\', '/')].Any(hash => !string.IsNullOrEmpty(hash) && FileHash.Matches(dest, hash)); // an old record has no hash

            foreach (var entry in record.Files)
            {
                // The record sits in a user-writable folder and a fix archive can plant one, so its
                // paths get the same containment check the extract does. This branch DELETES.
                if (ResolveInside(installDir, entry.RelativePath) is not { } dest) { errors++; continue; }

                try
                {
                    if (entry.Action == "modified" && entry.BackupPath is { } bakRel)
                    {
                        if (ResolveInside(Path.Combine(installDir, FixRecordDir), bakRel)
                            is not { } bakAbs) { errors++; continue; }
                        if (!File.Exists(bakAbs))
                        {
                            // The record says this file was modified, so a backup MUST exist. Missing
                            // means it was never written or something removed it, and the original is
                            // gone for good — the one case where the fixed file silently stays in place.
                            // Counting it as an error is the only honest outcome: reporting success here
                            // would tell the user their game is clean when it is still patched.
                            errors++;
                            continue;
                        }

                        // Only put the original back if the file on disk is still the one THIS fix wrote.
                        // Two hashes count as ours: HashAfter (untouched since we applied) and HashBefore
                        // (an earlier attempt already restored it, so a retry must not treat it as
                        // foreign). Anything else means something replaced the file after us — most
                        // likely a second fix layered on top, whose own backup holds our version — and
                        // restoring would throw that away. Both hashes null is an old record, and
                        // FileHash.Matches reads null as "nothing to check", so those revert as before.
                        if (File.Exists(dest)
                            && !FileHash.Matches(dest, entry.HashAfter)
                            && !FileHash.Matches(dest, entry.HashBefore))
                        {
                            if (!OnTop(entry, dest)) { kept++; continue; }
                            conflicts++;
                            conflictFile ??= entry.RelativePath;
                            continue;
                        }

                        // The .bak is NOT deleted here, deliberately. Backups are removed as a group once
                        // the whole revert succeeds (see below). Deleting per-file would make a retry
                        // after a partial failure impossible to tell apart from a lost backup: every
                        // already-restored entry would come back as a missing .bak and fail forever.
                        // Leaving them means a retry just re-copies, which is idempotent.
                        // Whole or not at all: a copy that stops halfway would leave a file that is neither
                        // the fix's nor the original, or none.
                        AtomicFile.AllowReplace(dest);
                        AtomicFile.Copy(bakAbs, dest);
                        restored++;
                    }
                    else if (entry.Action == "added")
                    {
                        if (File.Exists(dest))
                        {
                            // This fix created the file, so deleting it is normally right — but not if
                            // someone has since replaced it. Then the file is theirs, not ours. Except
                            // OnlineFix.ini, which the online fix itself writes to once the game starts.
                            if (!FileHash.Matches(dest, entry.HashAfter)
                                && !(Path.GetFileName(dest).Equals("OnlineFix.ini", StringComparison.OrdinalIgnoreCase)
                                    && !OtherOnlineFixApplied(appId, installDir, fixId)))
                            {
                                if (!OnTop(entry, dest)) { kept++; continue; }
                                conflicts++;
                                conflictFile ??= entry.RelativePath;
                                continue;
                            }
                            AtomicFile.AllowReplace(dest);
                            File.Delete(dest);
                            deleted++;
                        }
                    }
                }
                catch { errors++; }
            }

            // Reported before plain errors because it is the only outcome the user can act on, and the
            // action is specific: revert the fix that was applied later, then come back to this one.
            if (conflicts > 0)
            {
                string conflictErr = string.Format(
                    Resources.Strings.Fixes_Revert_Conflict_Body, conflictFile, conflicts);
                toast.Show(Resources.Strings.Fixes_Revert_Conflict, conflictErr, error: true);
                return new JobResult(false, conflictErr);
            }

            if (errors > 0)
            {
                // Backups and record stay put ON PURPOSE. The usual reason a revert fails is a locked
                // file because the game is running, and deleting the .bak files here would leave the user
                // half-reverted with no way to ever finish. Keeping them means the revert is simply
                // retryable once the game is closed. Same principle the apply path already follows: it
                // writes the record even on partial failure so the backups stay recoverable.
                string err = string.Format(Resources.Strings.Fixes_Revert_Partial_Body, errors);
                toast.Show(Resources.Strings.Fixes_Revert_Partial, err, error: true);
                return new JobResult(false, err);
            }

            // Fully reverted, so the backups have served their purpose and the record is what makes the
            // Revert button appear — both go, and the fix reads as un-applied again.
            // The record first: one left without its backups could never be reverted again.
            try
            {
                if (File.Exists(recordPath))
                {
                    File.SetAttributes(recordPath, FileAttributes.Normal);
                    File.Delete(recordPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                string err = string.Format(Resources.Strings.Fixes_Revert_Partial_Body, 1);
                toast.Show(Resources.Strings.Fixes_Revert_Partial, err, error: true);
                return new JobResult(false, err);
            }
            string backupDir = Path.Combine(installDir, FixRecordDir, SafeFixKey(fixId));
            try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true); } catch { }

            // Drop the manifest-applied marker too (manifest-only fixes have no revert record, so without this
            // the UI would keep reading them as applied after a revert).
            try { string marker = ManifestMarkerPath(appId, fixId, fixIndex.Dir); if (File.Exists(marker)) File.Delete(marker); } catch { }

            // Drop it from the index last, so the index is never emptier than the truth. If this fails the
            // stale entry is pruned on the next read anyway, since its record file is now gone.
            fixIndex.Remove(appId, fixId);

            string message = string.Format(Resources.Strings.Fixes_Revert_Done_Body, restored, deleted);
            if (kept > 0) message += " " + string.Format(Resources.Strings.Fixes_Revert_Kept, kept);
            toast.Show(Resources.Strings.Fixes_Revert_Done, message);
            return new JobResult(true, message, installDir);
        }
        catch (Exception ex)
        {
            // "Couldn't revert", not "Couldn't apply" — this is the revert path, and the old title said
            // the opposite of what had just happened.
            toast.Show(Resources.Strings.Fixes_Revert_Failed, ex.Message, error: true);
            return new JobResult(false, ex.Message);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// True if the file begins with the ZIP local-file-header magic (PK\x03\x04). A bare .lua (or any
    /// non-zip a source returned under a .zip name) returns false, so it installs as a loose lua.
    /// </summary>
    public static bool IsZip(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return fs.Read(sig) == 4 && sig[0] == 0x50 && sig[1] == 0x4B && sig[2] == 0x03 && sig[3] == 0x04;
        }
        catch { return false; }
    }

    /// <summary>
    /// True if the file starts with Steam's depot-manifest magic (0x71F617D0, little-endian on disk).
    /// A cheap guard against storing something that merely arrived under a .manifest name.
    /// </summary>
    private static bool IsSteamManifest(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return fs.Read(sig) == 4 &&
                   sig[0] == 0xD0 && sig[1] == 0x17 && sig[2] == 0xF6 && sig[3] == 0x71;
        }
        catch { return false; }
    }

    /// <summary>Best-effort delete of a staged download once it has been consumed.</summary>
    public static void DeleteStaged(string path)
    {
        HttpFileDownloader.DeleteStaged(path);
    }
}
