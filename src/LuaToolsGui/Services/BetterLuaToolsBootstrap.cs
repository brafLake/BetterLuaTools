using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace LuaToolsGui.Services;

/// <summary>
/// BetterLuaTools packaging glue (Velopack Setup / Portable zip).
///
/// The Velopack package ships our modified LuaTools app plus a small payload folder "btl" next to it
/// (frontends, patched BetterSteamTools DLLs and the Steam helper scripts). This class applies that
/// payload on the normal desktop user:
///   - deploys the modded frontends to %APPDATA%\LuaToolsGui\bpm-mod (no admin needed);
///   - stops another LuaTools installation (e.g. the official one) that would hold the single-instance
///     mutex / backend port;
///   - if Steam does not yet carry the patched BetterSteamTools DLLs (or the toml updater is enabled),
///     runs btl\patch-steam.ps1 elevated once (UAC) to back up and patch Steam's files. The script
///     preserves the Steam launch mode. A declined UAC is remembered (retried after 12 hours);
///   - on uninstall (Velopack fast hook), removes bpm-mod and launches btl\restore-steam.ps1 elevated
///     in a detached helper so Steam's original files are restored before/while Velopack removes the app.
///
/// In dev/test builds (no "btl" payload next to the binaries) every method is a no-op.
/// </summary>
public static class BetterLuaToolsBootstrap
{
    private const string PayloadFolderName = "btl";
    private static readonly object LogGate = new();
    private static readonly object PatchGate = new();
    private static readonly string AppDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui");

    private static string BpmModDir => Path.Combine(AppDataRoot, "bpm-mod");
    private static string LogPath => Path.Combine(AppDataRoot, "betterluatools.log");
    private static string BackupRoot => Path.Combine(AppDataRoot, "betterluatools-backup");
    private static string BackupSteamDir => Path.Combine(BackupRoot, "steam-bst-original");
    private static string StatePath => Path.Combine(AppDataRoot, "betterluatools-state.json");
    private static string UninstallHelperDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterLuaTools-uninstall");
    private static string PayloadDir => Path.Combine(AppContext.BaseDirectory, PayloadFolderName);

    private sealed class BootstrapState
    {
        public DateTimeOffset? SteamPatchDeclinedAt { get; set; }
    }

    // ── logging ──────────────────────────────────────────────────────────────────────────────────

    public static void Log(string message)
    {
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(AppDataRoot);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [bootstrap] {message}";
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
        }
        catch { /* logging must never break startup */ }
    }

    // ── startup (normal launch, both installed and portable) ─────────────────────────────────────

    /// <summary>The bundled DLL is newer than the one in Steam, but replacing it was put off.</summary>
    public static bool SteamPatchPending { get; private set; }

    /// <summary>Windows asked for permission in this run and the answer was no.</summary>
    public static bool PermissionDeclined { get; private set; }

    /// <summary>The same, at the moment it happens.</summary>
    public static event Action? Declined;

    /// <summary>True when Steam was opened after this program, so it has only just started. A Steam that was
    /// already open when an update restarted us is in use: replacing its DLL waits.</summary>
    public static bool SteamJustOpened()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            var steam = Process.GetProcessesByName("steam");
            try { return steam.Length > 0 && OpenedAfter(self.StartTime, steam.Select(p => p.StartTime)); }
            finally { foreach (var p in steam) p.Dispose(); }
        }
        catch { return false; } // its start time cannot be read: leave Steam alone
    }

    /// <summary>True when Steam has been open for a while: somebody may be using it. An update restarts this
    /// program also in the first moments of a Steam that is just opening, and then its DLL can be replaced.</summary>
    public static bool SteamInUse()
    {
        try
        {
            var steam = Process.GetProcessesByName("steam");
            try { return InUse(DateTime.Now, steam.Select(p => p.StartTime)); }
            finally { foreach (var p in steam) p.Dispose(); }
        }
        catch { return true; } // its start time cannot be read: leave Steam alone
    }

    internal static bool InUse(DateTime now, IEnumerable<DateTime> steam) => steam.Any(t => now - t > TimeSpan.FromMinutes(2));

    internal static bool OpenedAfter(DateTime self, IEnumerable<DateTime> steam) => steam.All(t => t > self);

    /// <summary>Finish what a background start put off. Closes and reopens Steam, and asks for permission
    /// (UAC). The helper refuses while a game is running, and then it stays pending.</summary>
    public static void ApplyPendingSteamPatch(bool askedByUser)
    {
        lock (PatchGate)
        {
            if (!SteamPatchPending) return;
            try
            {
                string payload = PayloadDir;
                string bstSrc = Path.Combine(payload, "bst");
                EnsureSteamPatch(payload, bstSrc, askedByUser);
                SteamPatchPending = ResolveSteamDir() is { } dir && !IsSteamPatched(dir, bstSrc);
            }
            catch (Exception ex) { Log("pending Steam patch failed: " + ex.Message); }
        }
    }

    /// <summary>Run from Program.Main before the single-instance mutex and before WPF starts.
    /// <paramref name="background"/>: restarted by an update nobody asked for, so Steam must not be closed and
    /// no permission prompt may appear.
    /// <paramref name="welcomeAhead"/>: the welcome screen is about to open. It restarts Steam as well, so the
    /// DLL goes in with it: one restart instead of two, seconds apart.</summary>
    public static void RunOnStartup(bool background = false, bool welcomeAhead = false)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            string payload = PayloadDir;
            string frontendSrc = Path.Combine(payload, "frontend", "luatools.js");
            string bpmSrc = Path.Combine(payload, "frontend", "luatools-bpm.js");
            string bstSrc = Path.Combine(payload, "bst");
            if (!File.Exists(frontendSrc) && !File.Exists(bpmSrc) && !Directory.Exists(bstSrc))
                return; // dev/test build or legacy install without the btl payload: nothing to do

            StopOtherLuaToolsInstances();
            AutostartEntry.PointHere();
            OriginalShortcuts.PointHere();
            DeployFrontends(payload);
            if (background && ResolveSteamDir() is { } steamDir && !IsSteamPatched(steamDir, bstSrc))
            {
                SteamPatchPending = true;
                Log("updated in the background; the new Steam DLL waits for a click or for Steam to open");
                return;
            }
            if (welcomeAhead && SteamService.IsSteamRunning() && ResolveSteamDir() is { } dir && !IsSteamPatched(dir, bstSrc))
            {
                SteamPatchPending = true;
                Log("first start with Steam open; its DLL goes in together with the choices of the welcome screen");
                return;
            }
            EnsureSteamPatch(payload, bstSrc);
        }
        catch (Exception ex)
        {
            Log("startup bootstrap failed: " + ex.Message);
        }
    }

    /// <summary>Stop LuaTools processes that belong to a different installation (e.g. the official
    /// %LOCALAPPDATA%\LuaTools build or an older setup). They share the single-instance mutex, the
    /// backend port and the settings dir, so BetterLuaTools must take over. A running instance of THIS
    /// same executable is left alone (the normal single-instance mutex will surface its window). True when
    /// one was stopped.</summary>
    internal static bool StopOtherLuaToolsInstances()
    {
        if (!Directory.Exists(PayloadDir)) return false; // dev/test build
        bool stopped = false;
        string? selfPath = null;
        try { selfPath = Environment.ProcessPath; } catch { }
        selfPath = TryGetFullPath(selfPath);
        foreach (Process p in Process.GetProcessesByName("LuaTools"))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }
                path = TryGetFullPath(path);
                if (path is null) continue;
                if (selfPath is not null && string.Equals(path, selfPath, StringComparison.OrdinalIgnoreCase))
                    continue; // same build already running: let the single-instance mutex handle it
                Log($"stopping another LuaTools instance: {path} (PID {p.Id})");
                p.Kill();
                stopped |= p.WaitForExit(4000);
            }
            catch (Exception ex) { Log($"could not stop LuaTools PID {p.Id}: {ex.Message}"); }
        }
        return stopped;
    }

    private static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); } catch { return null; }
    }

    private static void DeployFrontends(string payload)
    {
        foreach (string name in new[] { "luatools.js", "luatools-bpm.js" })
        {
            string src = Path.Combine(payload, "frontend", name);
            if (!File.Exists(src)) continue;
            string dst = Path.Combine(BpmModDir, name);
            if (FilesEqual(src, dst)) continue;
            Directory.CreateDirectory(BpmModDir);
            File.Copy(src, dst, overwrite: true);
            Log($"deployed bpm-mod/{name} ({new FileInfo(dst).Length} bytes)");
        }
    }

    private static bool FilesEqual(string a, string b)
    {
        try
        {
            if (!File.Exists(b)) return false;
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            return string.Equals(Sha256(a), Sha256(b), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string? Sha256(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch { return null; }
    }

    /// <summary>True when the Steam folder currently carries the patched BetterSteamTools build
    /// (v1.1.1-btl, hot-add). Compared against the bundled btl\bst payload when present, with an ASCII
    /// version marker fallback for dev/legacy builds. Used by UnlockerService so the official BST
    /// manifest is never offered as an "update" that would overwrite the patched DLLs.</summary>
    public static bool IsPatchedBstInstalled(string? steamDir)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) return false;
        try
        {
            string local = Path.Combine(steamDir, "OpenSteamTool.dll");
            if (!File.Exists(local)) return false;
            string bstSrc = Path.Combine(PayloadDir, "bst");
            string bundled = Path.Combine(bstSrc, "OpenSteamTool.dll");
            if (File.Exists(bundled))
            {
                string? a = Sha256(local);
                string? b = Sha256(bundled);
                if (a is not null && a == b) return true;
                // Different: Steam may still have the DLL of our previous version. That is ours too, and the
                // marker below tells it apart from the original.
            }
            byte[] bytes = File.ReadAllBytes(local);
            string text = System.Text.Encoding.ASCII.GetString(bytes);
            // Any version of our build, so one from before an update is still recognised.
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"v[0-9]+(\.[0-9]+)*-btl");
        }
        catch { return false; }
    }

    // ── Steam BetterSteamTools patch ─────────────────────────────────────────────────────────────

    private static void EnsureSteamPatch(string payload, string bstSrc, bool askedByUser = false)
    {
        string script = Path.Combine(payload, "patch-steam.ps1");
        if (!File.Exists(script) ||
            !File.Exists(Path.Combine(bstSrc, "OpenSteamTool.dll")) ||
            !File.Exists(Path.Combine(bstSrc, "dwmapi.dll")))
        {
            Log("btl payload incomplete (patch-steam.ps1 / bst DLLs missing); Steam patch skipped");
            return;
        }
        string? steamDir = ResolveSteamDir();
        if (steamDir is null)
        {
            Log("Steam installation not found; Steam patch skipped");
            return;
        }
        if (IsSteamPatched(steamDir, bstSrc))
        {
            Log("Steam already has the BetterSteamTools patch");
            return;
        }

        BootstrapState state = LoadState();
        if (!askedByUser && state.SteamPatchDeclinedAt is { } declined &&
            DateTimeOffset.UtcNow - declined < TimeSpan.FromHours(12))
        {
            Log("Steam patch was declined or failed a short while ago; not prompting again yet");
            return;
        }

        string args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -PayloadDir \"{bstSrc}\" -SteamDir \"{steamDir}\" -DataDir \"{AppDataRoot}\"";
        // Steam lets every user of the PC write in its folder, so that it can update itself. Then there is
        // nothing to ask Windows for, and no prompt that could be declined.
        bool direct = CanChangeSteam(steamDir);
        Log("Steam needs the BetterSteamTools patch; " + (direct ? "its folder is writable, no permission needed" : "launching elevated helper (UAC)..."));
        try
        {
            int? result = RunPatchHelper(args, elevated: !direct);
            if (direct && result is 1)
            {
                Log("it did not work without administrator; launching elevated helper (UAC)...");
                result = RunPatchHelper(args, elevated: true);
            }
            if (result is not { } code) return;
            if (code == 0)
            {
                if (state.SteamPatchDeclinedAt is not null)
                {
                    state.SteamPatchDeclinedAt = null;
                    SaveState(state);
                }
                Log("Steam patch helper finished OK");
            }
            else if (code == 3)
            {
                SteamPatchPending = true; // the balloon offers it, and the next time Steam opens applies it
                Log("Steam patch deferred by the helper: a game is running");
            }
            else
            {
                Log($"Steam patch helper exited with code {code} (details in betterluatools.log)");
                // What made it fail is probably still there: without a pause (an hour here) the permission
                // prompt came back, and Steam was closed, on every single start.
                state.SteamPatchDeclinedAt = DateTimeOffset.UtcNow.AddHours(-11);
                SaveState(state);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: the user declined the UAC prompt. Do not nag on every launch.
            state.SteamPatchDeclinedAt = DateTimeOffset.UtcNow;
            SaveState(state);
            Log("UAC declined; Steam patch skipped for now (will retry after 12h)");
            // Said right away, with a button: without our DLL nothing shows up in Steam, and nobody knew why.
            SteamPatchPending = PermissionDeclined = true;
            Declined?.Invoke();
        }
        catch (Exception ex)
        {
            Log("Steam patch helper exception: " + ex.Message);
        }
    }

    /// <summary>Runs patch-steam.ps1. Its exit code, or null when it did not start or did not finish.</summary>
    private static int? RunPatchHelper(string args, bool elevated)
    {
        var psi = new ProcessStartInfo("powershell.exe", args)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        if (elevated) psi.Verb = "runas";
        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            Log("Steam patch helper did not start");
            return null;
        }
        if (proc.WaitForExit(180_000)) return proc.ExitCode;
        Log("Steam patch helper timed out; killing it");
        try { proc.Kill(); } catch { }
        return null;
    }

    /// <summary>True when our files can go into this Steam, and Steam can be closed for it, without an
    /// administrator.</summary>
    private static bool CanChangeSteam(string steamDir) => CanWrite(steamDir) && !SteamRunsAsAdministrator();

    internal static bool CanWrite(string steamDir)
    {
        try
        {
            string probe = Path.Combine(steamDir, ".btl-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            foreach (string name in new[] { "OpenSteamTool.dll", "dwmapi.dll", "opensteamtool.toml", "xinput1_4.dll" })
            {
                string path = Path.Combine(steamDir, name);
                if (!File.Exists(path)) continue;
                try { using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete); }
                catch (IOException) { /* in use by Steam, which the helper closes: we do have access */ }
            }
            return true;
        }
        catch { return false; }
    }

    private static bool SteamRunsAsAdministrator()
    {
        foreach (var p in Process.GetProcessesByName("steam"))
        {
            using (p)
            {
                try { _ = p.SafeHandle; } // the access that closing it takes
                catch (Win32Exception) { return true; }
                catch { /* it just ended */ }
            }
        }
        return false;
    }

    private static bool IsSteamPatched(string steamDir, string bstSrc)
    {
        foreach (string name in new[] { "OpenSteamTool.dll", "dwmapi.dll" })
        {
            string? installed = Sha256(Path.Combine(steamDir, name));
            string? bundled = Sha256(Path.Combine(bstSrc, name));
            if (installed is null || bundled is null || !string.Equals(installed, bundled, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        // Set aside once already means something else keeps putting it back: do not ask at every start.
        if (HasOtherUnlocker(steamDir) && !File.Exists(Path.Combine(BackupSteamDir, "xinput1_4.dll"))) return false;
        return IsTomlUpdateDisabled(Path.Combine(steamDir, "opensteamtool.toml"));
    }

    /// <summary>SteamTools loads itself through an xinput1_4.dll in the Steam folder. BetterSteamTools comes
    /// with one of the same name, which starts ours. The first kind must go: two unlockers in one Steam.</summary>
    internal static bool HasOtherUnlocker(string steamDir)
    {
        try
        {
            string path = Path.Combine(steamDir, "xinput1_4.dll");
            return File.Exists(path)
                && !System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)).Contains("OpenSteamTool", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static string? ResolveSteamDir()
    {
        // The folder the rest of the app works on, the one chosen in Settings included.
        var steam = new SteamService(new SettingsService());
        return steam.IsValid ? steam.EffectivePath!.TrimEnd('\\') : null;
    }

    internal static bool IsTomlUpdateDisabled(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            bool inUpdate = false;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int hash = line.IndexOf('#');
                string body = (hash >= 0 ? line[..hash] : line).Trim();
                // TOML table headers may have a trailing comment. A different table, including an
                // array of tables, ends the update section before any of its keys are examined.
                if (body.StartsWith('[') && body.EndsWith(']'))
                {
                    inUpdate = string.Equals(body[1..^1].Trim(), "update", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inUpdate) continue;
                int eq = body.IndexOf('=');
                if (eq <= 0) continue;
                string key = body[..eq].Trim();
                string val = body[(eq + 1)..].Trim();
                if (string.Equals(key, "enabled", StringComparison.OrdinalIgnoreCase))
                    return string.Equals(val, "false", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }
        return false;
    }

    private static BootstrapState LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return new BootstrapState();
            return JsonSerializer.Deserialize<BootstrapState>(File.ReadAllText(StatePath)) ?? new BootstrapState();
        }
        catch { return new BootstrapState(); }
    }

    private static void SaveState(BootstrapState state)
    {
        try
        {
            Directory.CreateDirectory(AppDataRoot);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ── install hook (Velopack OnAfterInstallFastCallback; not run by updates) ──

    /// <summary>An uninstall takes the plugin out of Steam but the settings stay, "welcome seen" included.
    /// Installed again, nobody offered the plugin and Steam had no button at all. So the welcome comes back
    /// when the plugin is not there.</summary>
    public static void AfterInstall()
    {
        try
        {
            if (ResolveSteamDir() is { } dir)
                AfterInstall(new CacheService(), PluginInstallerService.HasRecordedLoader(dir, PluginInstallerService.ManifestPath));
        }
        catch (Exception ex) { Log("install hook failed: " + ex.Message); }
    }

    internal static void AfterInstall(CacheService cache, bool pluginInSteam)
    {
        if (!pluginInSteam && cache.OnboardingComplete) cache.OnboardingComplete = false;
    }

    // ── uninstall hook (Velopack --veloapp-uninstall / OnBeforeUninstallFastCallback) ─────────────

    /// <summary>Fast callback: no UI, must return quickly. Removes our bpm-mod files and launches the
    /// elevated Steam restore helper detached (UAC prompt is shown by Windows). If the process is
    /// already elevated the helper runs directly.</summary>
    public static void BeforeUninstall()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            Log("uninstall hook start");
            RemoveFrontends();
            ProtocolService.Unregister();
            AutostartEntry.RemoveIfOurs();
            OriginalShortcuts.GiveBack();
            LaunchSteamRestoreHelper();
            try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { }
            Log("uninstall hook done");
        }
        catch (Exception ex)
        {
            Log("uninstall hook failed: " + ex.Message);
        }
    }

    private static void RemoveFrontends()
    {
        foreach (string name in new[] { "luatools.js", "luatools-bpm.js" })
        {
            try
            {
                string path = Path.Combine(BpmModDir, name);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) { Log($"could not remove bpm-mod/{name}: {ex.Message}"); }
        }
        try
        {
            if (Directory.Exists(BpmModDir) && !Directory.EnumerateFileSystemEntries(BpmModDir).Any())
                Directory.Delete(BpmModDir);
        }
        catch { }
    }

    /// <summary>The Steam folder whose plugin loader an uninstall takes along: left there, Steam keeps its
    /// debug port open for nobody. With the original LuaTools installed the plugin is still in use.</summary>
    private static string? PluginToRemove() =>
        !File.Exists(ProtocolService.OriginalExe) && ResolveSteamDir() is { } dir
        && PluginInstallerService.HasRecordedLoader(dir, PluginInstallerService.ManifestPath) ? dir : null;

    private static void LaunchSteamRestoreHelper()
    {
        string? pluginDir = PluginToRemove();
        if (!Directory.Exists(BackupSteamDir) && pluginDir is null)
        {
            Log("no Steam backup to restore");
            return;
        }
        string src = Path.Combine(PayloadDir, "restore-steam.ps1");
        if (!File.Exists(src))
        {
            Log("restore-steam.ps1 missing from payload; Steam files not restored");
            return;
        }

        string helper = Path.Combine(UninstallHelperDir, "restore-steam.ps1");
        try
        {
            Directory.CreateDirectory(UninstallHelperDir);
            File.Copy(src, helper, overwrite: true);
        }
        catch (Exception ex)
        {
            Log("could not stage restore helper: " + ex.Message);
            return;
        }

        bool elevated = false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { }

        string args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{helper}\" -BackupDir \"{BackupSteamDir}\" -LogPath \"{LogPath}\" -AppExe \"{Environment.ProcessPath}\"";
        if (pluginDir is not null) args += $" -PluginDir \"{pluginDir}\"";
        var psi = new ProcessStartInfo("powershell.exe", args)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        string origin = Path.Combine(BackupSteamDir, "steam-dir.txt");
        string? steamDir = pluginDir ?? (File.Exists(origin) ? File.ReadAllText(origin).Trim() : ResolveSteamDir());
        if (!elevated && !(steamDir is not null && CanChangeSteam(steamDir)))
            psi.Verb = "runas"; // UAC: consent lets the helper write to Program Files
        try
        {
            // Do not wait: the helper may stop/restart Steam and lives outside the app folder, which
            // Velopack removes right after this hook returns.
            Process? p = Process.Start(psi);
            Log(p is null ? "restore helper did not start" : "restore helper launched");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log("UAC declined: Steam files were left with the BetterSteamTools patch");
        }
        catch (Exception ex)
        {
            Log("could not launch restore helper: " + ex.Message);
        }
    }
}