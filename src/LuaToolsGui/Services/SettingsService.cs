using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaToolsGui.Services;

public class AppSettings
{
    public string? SteamPathOverride { get; set; }

    // ── Unlocker mode (Mode page). User's chosen backend ────────────
    // "Bst" | "Custom". Older builds wrote "SteamTools" | "OpenSteamTools" | "OpenSteamToolsNightly" |
    // "CloudRedirect" | "Ost"; see ModeMigration, which rewrites those on startup.
    public string? SelectedMode { get; set; }

    // ── Install behavior ─────────────────────────────────────────────
    // When true (default), installs comment out setManifestid() lines and skip copying .manifest
    // files, so games aren't pinned to a version and Steam keeps them updated. Nullable so we can
    // tell "never set" (→ default ON) from an explicit user choice.
    public bool? AutoUpdateApps { get; set; }

    // When true (default), donate spare Steam decryption keys to the community pool. Nullable so
    // "never set" (→ default ON) is distinguishable from an explicit user choice.
    public bool? DonateKeys { get; set; }

    // Manage-page results-per-page. 0 = "All" (single infinite scroll). Nullable so "never set"
    // (→ default 24) is distinguishable from an explicit choice.
    public int? ManagePageSize { get; set; }

    // Fixes-page results-per-page. 0 = "All" (single infinite scroll). Nullable so "never set"
    // (→ default 24) is distinguishable from an explicit choice.
    public int? FixesPageSize { get; set; }

    // Builds-page game-list results-per-page. 0 = "All". Kept separate from ManagePageSize. The Builds
    // list is a narrow sidebar, so a size that suits the Manage grid rarely suits both.
    public int? BuildsPageSize { get; set; }

    // UI language as a BCP-47 tag ("en", "zh-Hans"). Null = follow the Windows display language.
    public string? Language { get; set; }

    // The user's own Hubcap (hubcapmanifest.com) API key ("smm_…"). Null = not configured; key-gated
    // sources stay locked until set. Stored locally. The app calls Hubcap directly with it.
    public string? HubcapApiKey { get; set; }

    // Optional: the user's own Ryuu's Manifest auth_key (generator.ryuu.lol). Used only as a fallback
    // when the lua.tools manifest/lua download fails (e.g. daily limit) and the local luavault has no
    // copy. Stored locally; the app calls generator.ryuu.lol directly with the key. Null = not set.
    // Encrypted for this Windows account (DPAPI, base64), like the lua.tools session in auth.dat.
    public string? RyuuAuthKeyProtected { get; set; }

    // Where versions up to 1.1 kept that key, readable by anyone. Only read, to encrypt it on first start.
    public string? RyuuAuthKey { get; set; }

    // How the Ryuu's Manifest provider is used: "fallback" (default: lua.tools first, Ryuu when
    // lua.tools fails and there is no local copy), "primary" (Ryuu first, lua.tools as fallback) or
    // "off" (never use Ryuu, not even its fixes list). Null = default ("fallback").
    public string? RyuuMode { get; set; }

    // The card on Home that introduces Ryuu's Manifest was answered. Null/false = it still shows.
    public bool? RyuuIntroSeen { get; set; }

    // When true, register the app to launch on Windows sign-in (HKCU …\Run). Nullable so "never set"
    // (→ default OFF) is distinguishable from an explicit choice.
    public bool? StartWithWindows { get; set; }

    // When true, minimizing hides the window to the system tray instead of the taskbar. Nullable so
    // "never set" (→ default OFF) is distinguishable from an explicit choice.
    public bool? MinimizeToTray { get; set; }

    // When true, FastFetch auto-picks the first available source and downloads immediately.
    // Nullable so "never set" (→ default OFF) is distinguishable from an explicit choice.
    public bool? FastFetch { get; set; }

    // How host names are resolved: "Auto" (default), "Always" or "Never". Stored in English because
    // it is matched in code; the Settings page localizes the display only. Null = never set → "Auto".
    // See AppHttp for what each mode does.
    public string? DnsMode { get; set; }

    // Forward compatibility with future upstream LuaTools versions: settings keys this build does not
    // know about (added by a newer official LuaTools sharing %APPDATA%\LuaToolsGui\settings.json) are
    // kept in this extension bag and written back on Save instead of being dropped.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public class SettingsService
{
    private readonly string _filePath;
    private string BakPath => _filePath + ".bak";

    private AppSettings _settings = new();

    public SettingsService() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui")) { }

    internal SettingsService(string dir)
    {
        _filePath = Path.Combine(dir, "settings.json");
        Load();
        LoadRyuuKey();
    }

    /// <summary>User-chosen Steam folder. Null = auto-detect from registry. Persisted only when set.</summary>
    public string? SteamPathOverride
    {
        get => _settings.SteamPathOverride;
        set
        {
            _settings.SteamPathOverride = string.IsNullOrWhiteSpace(value) ? null : value;
            Save();
        }
    }

    /// <summary>Selected unlocker backend ("SteamTools" | "OpenSteamTools"), or null if never chosen.</summary>
    public string? SelectedMode
    {
        get => _settings.SelectedMode;
        set { _settings.SelectedMode = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>When true (default), installs don't lock manifests so apps keep auto-updating.</summary>
    public bool AutoUpdateApps
    {
        get => _settings.AutoUpdateApps ?? true; // default ON
        set { _settings.AutoUpdateApps = value; Save(); }
    }

    /// <summary>When true (default), donate spare Steam decryption keys to the community pool.</summary>
    public bool DonateKeys
    {
        get => _settings.DonateKeys ?? true; // default ON
        set { _settings.DonateKeys = value; Save(); }
    }

    /// <summary>Manage-page results-per-page (default 24). 0 = "All" (single infinite scroll).</summary>
    public int ManagePageSize
    {
        get => _settings.ManagePageSize ?? 24; // default 24
        set { _settings.ManagePageSize = value; Save(); }
    }

    /// <summary>Fixes-page results-per-page (default 24). 0 = "All" (single infinite scroll).</summary>
    public int FixesPageSize
    {
        get => _settings.FixesPageSize ?? 24; // default 24
        set { _settings.FixesPageSize = value; Save(); }
    }

    /// <summary>Builds-page game-list results-per-page (default 10). 0 = "All". Smaller than the other
    /// pages' 24. This list is a narrow sidebar next to the build detail, not a full-width grid.</summary>
    public int BuildsPageSize
    {
        get => _settings.BuildsPageSize ?? 10; // default 10
        set { _settings.BuildsPageSize = value; Save(); }
    }

    /// <summary>UI language tag ("en" | "zh-Hans"), or null to follow the Windows display language.</summary>
    public string? Language
    {
        get => _settings.Language;
        set { _settings.Language = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>The user's Hubcap API key ("smm_…"), or null if not configured.</summary>
    public string? HubcapApiKey
    {
        get => _settings.HubcapApiKey;
        set { _settings.HubcapApiKey = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>The user's Ryuu's Manifest auth_key (generator.ryuu.lol), or null if not configured.
    /// Optional network fallback for the lua.tools daily limit; see ManifestJobFactory.</summary>
    public string? RyuuAuthKey
    {
        get => _ryuuKey;
        set { SetRyuuKey(value); Save(); }
    }

    private string? _ryuuKey;

    private void SetRyuuKey(string? value)
    {
        _ryuuKey = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _settings.RyuuAuthKeyProtected = _ryuuKey is null ? null : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(_ryuuKey), null, DataProtectionScope.CurrentUser));
        _settings.RyuuAuthKey = null;
    }

    private void LoadRyuuKey()
    {
        try
        {
            if (_settings.RyuuAuthKey is { } readable)
            {
                _ryuuKey = readable; // works even if the encryption below does not
                SetRyuuKey(readable);
                Save();
                Save(); // the first one left the readable copy in the .bak
            }
            else if (_settings.RyuuAuthKeyProtected is { } secret)
            {
                _ryuuKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser));
            }
        }
        catch { /* settings copied from another PC or account: the key has to be entered again */ }
    }

    /// <summary>"fallback" (default), "primary" or "off": how Ryuu's Manifest is used relative to lua.tools.</summary>
    public string RyuuMode
    {
        get
        {
            var m = _settings.RyuuMode;
            return string.IsNullOrWhiteSpace(m) ? "fallback" : m;
        }
        set { _settings.RyuuMode = string.IsNullOrWhiteSpace(value) || value == "fallback" ? null : value; Save(); }
    }

    /// <summary>True once the card on Home that introduces Ryuu's Manifest has been answered.</summary>
    public bool RyuuIntroSeen
    {
        get => _settings.RyuuIntroSeen ?? false;
        set { _settings.RyuuIntroSeen = value ? true : null; Save(); }
    }

    /// <summary>When true, the app is registered to launch on Windows sign-in (default OFF).</summary>
    public bool StartWithWindows
    {
        get => _settings.StartWithWindows ?? false; // default OFF
        set { _settings.StartWithWindows = value; Save(); }
    }

    /// <summary>When true, minimizing hides the window to the system tray (default OFF).</summary>
    public bool MinimizeToTray
    {
        get => _settings.MinimizeToTray ?? false; // default OFF
        set { _settings.MinimizeToTray = value; Save(); }
    }

    /// <summary>When true, FastFetch auto-picks the first available source and downloads immediately (default OFF).</summary>
    public bool FastFetch
    {
        get => _settings.FastFetch ?? false; // default OFF
        set { _settings.FastFetch = value; Save(); }
    }

    /// <summary>
    /// How host names are resolved: "Auto" (default), "Always" or "Never". See <see cref="AppHttp"/>.
    /// </summary>
    /// <remarks>
    /// Defaults to Auto rather than off on purpose. A user whose ISP DNS-blocks lua.tools cannot reach
    /// anything in the app to discover that a setting would fix it, so an opt-in toggle would be found
    /// by everyone except the people who need it. Auto costs unaffected users nothing: the system
    /// resolver is still tried first and DoH only engages once it has actually failed.
    /// </remarks>
    public string DnsMode
    {
        get => _settings.DnsMode is "Always" or "Never" ? _settings.DnsMode : "Auto";
        set { _settings.DnsMode = value; Save(); }
    }


    private enum ReadResult { Loaded, Missing, Invalid, Unavailable }

    // An unreadable file may contain valid preferences. Do not treat an I/O error as corrupt or absent.
    private bool _needsRecovery;
    private readonly HashSet<string> _pendingChanges = [];

    private static ReadResult TryRead(string path, out AppSettings? settings)
    {
        settings = null;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
                return settings is null ? ReadResult.Invalid : ReadResult.Loaded;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { return ReadResult.Missing; }
            catch (JsonException) { return ReadResult.Invalid; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 5) return ReadResult.Unavailable;
                Thread.Sleep(60);
            }
        }
    }

    private void Load()
    {
        _needsRecovery = !TryRecover(out var recovered);
        if (!_needsRecovery) _settings = recovered;
    }

    private bool TryRecover(out AppSettings settings)
    {
        settings = new();
        var primary = TryRead(_filePath, out var loaded);
        if (primary == ReadResult.Loaded) { settings = loaded!; return true; }
        if (primary == ReadResult.Unavailable) return false;

        // Keep each invalid primary for recovery, and refuse to save if the move fails.
        if (primary == ReadResult.Invalid && !PreserveCorrupt(_filePath)) return false;

        var backup = TryRead(BakPath, out loaded);
        if (backup == ReadResult.Unavailable) return false;
        if (backup == ReadResult.Loaded) settings = loaded!;
        return true;
    }

    private static bool PreserveCorrupt(string path)
    {
        try
        {
            File.Move(path, path + ".corrupt." + Guid.NewGuid().ToString("N"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private readonly object _saveGate = new();

    // One at a time: setup work saves from the background, and the older of two texts could land last.
    private void Save([CallerMemberName] string? member = null)
    {
        lock (_saveGate) SaveLocked(member);
    }

    private void SaveLocked(string? member)
    {
        if (_needsRecovery)
        {
            if (member is not null) _pendingChanges.Add(member);
            if (!TryRecover(out var recovered))
                return; // Keep pending edits in memory until the next save can safely merge them.

            // Keep only settings explicitly changed while the original was inaccessible.
            foreach (string name in _pendingChanges)
            {
                string[] names = name == nameof(RyuuAuthKey)
                    ? [nameof(AppSettings.RyuuAuthKey), nameof(AppSettings.RyuuAuthKeyProtected)] : [name];
                foreach (string property in names)
                {
                    var p = typeof(AppSettings).GetProperty(property);
                    if (p is not null) p.SetValue(recovered, p.GetValue(_settings));
                }
            }
            _settings = recovered;
            _pendingChanges.Clear();
            _needsRecovery = false;
            LoadRyuuKey();
        }
        // Nothing worth persisting → don't leave a settings file behind.
        // Every persisted field must be listed here. A field left out is treated as "nothing worth
        // keeping", so a user whose ONLY change was that setting gets the file deleted and the setting
        // silently lost on the next save. (FixesPageSize was missing.)
        bool empty = _settings.SteamPathOverride is null
            && _settings.SelectedMode is null
            && _settings.AutoUpdateApps is null
            && _settings.DonateKeys is null
            && _settings.ManagePageSize is null
            && _settings.FixesPageSize is null
            && _settings.BuildsPageSize is null
            && _settings.DnsMode is null
            && _settings.Language is null
            && _settings.HubcapApiKey is null
            && _settings.RyuuAuthKey is null
            && _settings.RyuuAuthKeyProtected is null
            && _settings.RyuuMode is null
            && _settings.RyuuIntroSeen is null
            && _settings.StartWithWindows is null
            && _settings.MinimizeToTray is null
            && _settings.FastFetch is null
            && (_settings.Extra is null || _settings.Extra.Count == 0);
        if (empty)
        {
            bool gone = true;
            foreach (var p in new[] { _filePath, BakPath })
                try { if (File.Exists(p)) File.Delete(p); } catch { gone = false; }
            // One that could not be deleted is written over, or what was cleared would be back next time.
            if (gone) return;
        }

        string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });

        // Atomic write: fill a temp file, then rename it over the target. A crash/kill mid-write can only
        // ever truncate the .tmp. The live settings.json is replaced by an atomic move (same-volume rename)
        // and is therefore never left half-written. (This class of loss is exactly what a forced kill during
        // a plain WriteAllText caused.) A .bak of the last good file is kept as a second recovery source.
        try { if (File.Exists(_filePath)) File.Copy(_filePath, BakPath, overwrite: true); } catch { /* best effort */ }
        try { AtomicFile.WriteAllText(_filePath, json); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read-only or held by another program: the change stays in memory and the next save writes it.
            // Throwing here closed the program, since most saves come from clicks and startup.
            PluginLog.Log($"Settings not saved: {ex.Message}");
        }
    }
}
