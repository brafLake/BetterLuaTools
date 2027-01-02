using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

/// <summary>How a game plays online, as far as its files tell.</summary>
internal enum OnlineKind { None, Unsure, Steam, SteamEpic, SteamPhoton, SteamEpicPhoton, Unsupported }

/// <summary>What was found in a game's folder. Paths are relative to it, with forward slashes.</summary>
internal sealed record OnlineScan(OnlineKind Kind, IReadOnlyList<string> SteamDlls, IReadOnlyList<string> ConfigDirs, bool SteamStub, bool Taken, bool Unity = false, bool Doubt = false, bool OwnNumber = false);

/// <summary>
/// An online fix put together here, for the games no source has one for, or whose own does not work: the game runs as Spacewar (480), whose
/// lobbies any Steam account can use. Everyone who plays together needs it.
/// </summary>
/// <remarks>
/// The parts are those of uc-online2 (github.com/LukeWarmSodas/uc-online2). Only Photon's is in our package: the others
/// a game needs are taken from that project's release on first use, and used only when they are exactly the files
/// that were checked. What is built is a ZIP like that of any other fix, so applying, backing up and reverting
/// are the same.
/// </remarks>
public sealed partial class BetterOnlineFix
{
    public const string IdPrefix = "betteronline:";
    public const string Label = "BetterOnlineFix";
    internal const string ConfigName = "union-crax.ini";

    private const string PartsVersion = "1.20.32";
    private const string PartsUrl = "https://github.com/LukeWarmSodas/uc-online2/releases/download/v" + PartsVersion
        + "/uc-online2-v" + PartsVersion + "-release.zip";

    internal sealed record Part(string Name, string Sha256);
    internal static readonly Part Steam64 = new("x64/steam_api64.dll", "d2169d121e399a0b6aead9bcee4aa929718b0d483e02512fda85cd1c15114cbd");
    internal static readonly Part Steam32 = new("x86/steam_api.dll", "2fda775ea775f90c73c7d2f0eaa342bafb8a8a254cb701062dd4524035f2ed18");
    internal static readonly Part Epic = new("plugins/EOS_custom.dll", "2b4be04e9f86f82fe9d2b98706b5bbc4d74a56bbf5508c33a8b61d750307a9bb");

    internal static readonly Part Photon = new("plugins/photon_universal.dll", "3d751dc2afdeae89fbf1350663d3c8b616d9ccca6d1165884b165ae55c8fc0db");

    /// <summary>What a game needs besides the usual, as the people who play it with these parts confirmed.</summary>
    private sealed record Tuning(string[]? Settings = null, string[]? Epic = null, OnlineKind? Kind = null);
    private static readonly Dictionary<long, Tuning> Known = new()
    {
        [383980] = new(Settings: ["Client=017"]),                                  // Rivals of Aether: made for an old Steam
        [892970] = new(Settings: [OwnNumberSetting], Kind: OnlineKind.Steam),   // Valheim: closes unless it sees its own number; PlayFab is for crossplay
        [648800] = new(Kind: OnlineKind.Unsupported),                              // Raft: PlayFab lets in only who logs in with its own number
        [632360] = new(Epic: ["AnonAuth=1"]),                                      // Risk of Rain 2
        [1631270] = new(Kind: OnlineKind.Unsupported),                             // StarRupture: its rooms are in its studio's own Epic service
        [1904480] = new(Kind: OnlineKind.Unsupported),                             // Absolum: same
        [1435790] = new(Kind: OnlineKind.Steam),                                   // Escape Simulator: Photon is there, rooms are Steam's
        [2186680] = new(Kind: OnlineKind.SteamPhoton),                             // Rogue Trader: Epic is only for other stores
        [4108000] = new(Kind: OnlineKind.Steam),                                   // Machine Party: its files do not show it
        [2300320] = new(Kind: OnlineKind.Unsupported),                             // Farming Simulator 25: its server checks who owns it
        [1867240] = new(Kind: OnlineKind.Unsupported),                             // WARDOGS: same
        [275850] = new(Kind: OnlineKind.Unsupported),                              // No Man's Sky: PlayFab finds the players
        [2217000] = new(Kind: OnlineKind.Unsupported),                             // Rivals of Aether II: same
    };

    /// <summary>The kind to go by. What is known about a game never makes up for what its files rule out.</summary>
    internal static OnlineScan Tuned(long appId, OnlineScan scan) =>
        scan.Kind is not (OnlineKind.None or OnlineKind.Unsupported) && Known.GetValueOrDefault(appId)?.Kind is { } kind ? scan with { Kind = kind, Doubt = false } : scan;

    private static bool UsesEpic(OnlineKind kind) => kind is OnlineKind.SteamEpic or OnlineKind.SteamEpicPhoton;
    private static bool UsesPhoton(OnlineKind kind) => kind is OnlineKind.SteamPhoton or OnlineKind.SteamEpicPhoton;

    /// <summary>Our own small DLL, built from the loader folder of this project.</summary>
    internal string LoaderPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "btl", "loader", "version.dll");

    /// <summary>The Photon part with our additions, built there too. Without it the original one is used.</summary>
    internal string PhotonPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "btl", "loader", "photon_universal.dll");

    private readonly HttpClient _http;
    private readonly string _partsDir;
    private readonly Func<long, CancellationToken, Task<string?>> _storePage;
    private readonly SemaphoreSlim _partsGate = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Until, OnlineScan Scan)> _scans = new(StringComparer.OrdinalIgnoreCase);

    public BetterOnlineFix(SteamAppInfoCache store) : this(AppHttp.Create(TimeSpan.FromSeconds(60)),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "betteronlinefix", PartsVersion),
        async (appId, ct) =>
        {
            if (store.GetFullDetails(appId) is null) await store.EnsureFullDetailsAsync(appId, ct);
            return store.GetFullDetails(appId);
        }) { }

    internal BetterOnlineFix(HttpClient http, string partsDir, Func<long, CancellationToken, Task<string?>> storePage)
    {
        _http = http;
        _partsDir = partsDir;
        _storePage = storePage;
    }

    public static bool Is(string? fixId) => fixId?.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase) == true;

    public static string IdOf(long appId) => IdPrefix + appId.ToString(CultureInfo.InvariantCulture);

    // ── Offer ────────────────────────────────────────────────────────

    /// <summary>Add this fix at the end of a game's list, if it can work there. One that is already applied
    /// is always there, so that it can be reverted. False while the store has not answered yet.</summary>
    internal async Task<bool> AppendAsync(List<DenuvoFix> fixes, long appId, string? installDir, IReadOnlyList<DenuvoFixRecord> recorded, TimeSpan patience)
    {
        if (installDir is null)
        {
            // Listed like the others, which can only be applied once the game is here. By then its files tell more.
            if (Known.GetValueOrDefault(appId)?.Kind == OnlineKind.Unsupported) return true;
            var asked = AskStore(appId);
            if (await Task.WhenAny(asked, Task.Delay(patience)) != asked) return false;
            if (await asked == true) fixes.Add(Listed(appId, "Online Fix", [Resources.Strings.BetterOnline_About]));
            return true;
        }
        bool applied = recorded.Any(r => Is(r.FixId));
        // Over another online fix it is listed like the others are: applying it says what to revert first.
        bool other = recorded.Any(r => r.Files.Any(f => ManifestJobFactory.IsOnlineFixFile(f.RelativePath)));
        var (fix, answered) = await OfferAsync(appId, installDir, applied, patience, overAnother: other);
        if (fix is not null) fixes.Add(fix);
        return answered;
    }

    private static DenuvoFix Listed(long appId, string title, IEnumerable<string> about) => new()
    {
        Id = IdOf(appId),
        Title = title,
        Description = string.Join("\n\n", about),
        HasFix = true,
        FixFilename = Label + ".zip",
        Tags = [RyuuFixes.ToTag("Online", null)],
    };

    /// <summary>The file every game with this fix has.</summary>
    internal static bool IsOurFile(string path) => Path.GetFileName(path).Equals(ConfigName, StringComparison.OrdinalIgnoreCase);

    internal async Task<(DenuvoFix? Fix, bool Answered)> OfferAsync(long appId, string installDir, bool applied, TimeSpan patience, bool overAnother = false)
    {
        try
        {
            // A big game on a slow disk must not hold back the fixes of the others.
            var look = LookAsync(installDir);
            if (await Task.WhenAny(look, Task.Delay(patience)) != look) return (null, false);
            var scan = Tuned(appId, await look);
            if (!applied)
            {
                if ((scan.Taken && !overAnother) || scan.Kind is OnlineKind.None or OnlineKind.Unsupported) return (null, true);
                var answer = AskStore(appId);
                if (await Task.WhenAny(answer, Task.Delay(patience)) != answer) return (null, false);
                bool? online = await answer;
                if (online == false || (scan.Kind == OnlineKind.Unsure && online is null)) return (null, true);
            }
            var about = new List<string> { Resources.Strings.BetterOnline_About };
            // The three together were never confirmed by anyone.
            if (scan.Doubt || scan.Kind is OnlineKind.Unsure or OnlineKind.SteamEpicPhoton) about.Add(Resources.Strings.BetterOnline_Unsure);
            if (applied)
            {
                var record = ManifestJobFactory.ReadFixRecord(ManifestJobFactory.GetFixRecordPath(installDir, IdOf(appId)));
                if (!await Task.Run(() => InPlace(installDir, record))) about.Add(Resources.Strings.BetterOnline_Undone);
                else if (OpenedWithIt(installDir)) about.Add(Resources.Strings.BetterOnline_Opened);
            }
            // What two people compare when a room does not show up.
            if (BuildOf(appId, installDir) is { } build) about.Add(string.Format(Resources.Strings.Fixes_Build, build));
            return (Listed(appId, scan.Kind switch { OnlineKind.SteamEpic => "Steam + Epic", OnlineKind.SteamPhoton => "Steam + Photon", OnlineKind.SteamEpicPhoton => "Steam + Epic + Photon", _ => "Steam" }, about), true);
        }
        catch (Exception ex)
        {
            PluginLog.Log($"{Label}: {appId} not checked: {ex.Message}");
            return (null, true);
        }
    }

    /// <summary>The game's version, as Steam numbers it.</summary>
    internal static string? BuildOf(long appId, string installDir)
    {
        try
        {
            // <library>\steamapps\common\<game>, with the manifest in steamapps.
            string steamapps = Path.GetFullPath(Path.Combine(installDir, "..", ".."));
            var m = BuildIdRegex().Match(File.ReadAllText(Path.Combine(steamapps, $"appmanifest_{appId}.acf")));
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    [GeneratedRegex("\"buildid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex BuildIdRegex();

    private readonly ConcurrentDictionary<long, Task<bool?>> _asked = new();

    /// <summary>Ask the store about a game, once. Called early, so that the answer is here when it is needed.</summary>
    internal Task<bool?> AskStore(long appId) => _asked.GetOrAdd(appId, id => Task.Run(async () =>
    {
        bool? online = null;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string? page = await _storePage(id, limit.Token);
            if (NameIn(page) is { } name) _names[id] = name;
            online = SaysOnline(page);
        }
        catch { /* not known */ }
        if (online is null) _asked.TryRemove(id, out _); // asked again next time
        return online;
    }));

    private readonly ConcurrentDictionary<long, string> _names = new();

    /// <summary>The game's name in the store, once it has answered.</summary>
    internal string? StoreName(long appId) => _names.GetValueOrDefault(appId);

    private static string? NameIn(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        using var doc = JsonDocument.Parse(details);
        return doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s ? s : null;
    }

    /// <summary>What the store page says: false for a game with no online play, or with a protection this cannot
    /// (and must not) get past. Null when there is no page.</summary>
    internal static bool? SaysOnline(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        using var doc = JsonDocument.Parse(details);
        var root = doc.RootElement;
        if (root.TryGetProperty("drm_notice", out var drm) && drm.ToString().Contains("Denuvo", StringComparison.OrdinalIgnoreCase)) return false;
        if (!root.TryGetProperty("categories", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var ids = list.EnumerateArray().Select(c => c.TryGetProperty("id", out var id) && id.TryGetInt32(out int n) ? n : 0).ToHashSet();
        if (ids.Contains(8) || ids.Contains(20)) return false;                       // VAC, MMO
        if (ids.Overlaps([27, 36, 38])) return true;                                 // cross-platform, online PvP, online co-op
        return ids.Overlaps([1, 9, 49]) && !ids.Overlaps([24, 37, 39, 47, 48]);      // says only "multi-player": not split screen or LAN
    }

    // ── Look at the game ─────────────────────────────────────────────

    private readonly Dictionary<string, Task<OnlineScan>> _looking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests replace it.</summary>
    internal Func<string, OnlineScan> Look { private get; init; } = Scan;

    /// <summary>One look at a time for each game, whoever asks.</summary>
    private Task<OnlineScan> LookAsync(string installDir)
    {
        lock (_gate)
            return _looking.TryGetValue(installDir, out var running) ? running : _looking[installDir] = Task.Run(() =>
            {
                try { return ScanCached(installDir); }
                finally { lock (_gate) _looking.Remove(installDir); }
            });
    }

    private OnlineScan ScanCached(string installDir)
    {
        lock (_gate)
            if (_scans.TryGetValue(installDir, out var known) && Environment.TickCount64 < known.Until) return known.Scan;
        long started = Environment.TickCount64;
        var scan = Look(installDir);
        // Not kept when something is in the way: it is looked for again once that is gone. Nor when there is no
        // game to speak of: Steam may be just about to put the files there.
        if (!scan.Taken && scan.Kind != OnlineKind.None) lock (_gate)
            _scans[installDir] = (Environment.TickCount64 + Math.Max(30_000, 60 * (Environment.TickCount64 - started)), scan); // longer for what took long
        return scan;
    }

    private void Forget(string installDir) { lock (_gate) _scans.Remove(installDir); }

    private static readonly string[] AntiCheats =
        ["easyanticheat", "start_protected_game", "beclient", "beservice", "eaanticheat", "eaantiche", "xigncode", "gameguard", "mhyprot", "equ8", "faceit",
         "anticheat", "ace-base", "sguard", "nprotect", "pnkbstr", "randgrid", "uncheater", "ucldr", "xhunter"];
    // Photon's Fusion and Quantum need its own servers, which take part in the match.
    private static readonly string[] PhotonDlls = ["photonrealtime.dll", "photonunitynetworking.dll", "bolt.dll", "photon.bolt.dll", "photonbolt.dll"];
    private static readonly string[] OtherBackends =
        ["fusion.realtime.dll", "fusion.runtime.dll", "photonquantum.dll", "quantum.core.dll", "coherence.toolkit.dll", "combined.schema"];
    // What the names in a game's code say. Lobbies are Steam's rooms; some games, without one, use only its network.
    // Photon here is any version, and NewPhoton the ones the local server understands: PUN 2, Realtime 4.1.2 and on, Bolt.
    [Flags] private enum Found { None = 0, Other = 1, Maybe = 2, Photon = 4, NewPhoton = 8, Lobbies = 16, Network = 32, OwnNumber = 64 }
    private static readonly (Found What, byte[] Name)[] FoundBy =
    [
        .. Ascii(Found.Other, "Fusion.Runtime", "Fusion.Realtime", "QuantumRunner", "CoherenceBridge"),
        // These may hold the rooms, or only the crossplay, the items or the scores: the files do not say which. Unity's
        // login is not among them, as games with Photon rooms have it too.
        .. Ascii(Found.Maybe, "PlayFabSettings", "PlayFabClientAPI", "OnlineSubsystemPlayFab",
            "Unity.Services.Relay", "Unity.Services.Lobbies", "Unity.Services.Multiplayer"),
        .. Ascii(Found.Photon, "PhotonNetwork", "LoadBalancingClient"),
        .. Ascii(Found.Photon | Found.NewPhoton, "Photon.Realtime", "Photon.Pun", "Photon.Bolt", "BoltRuntimeSettings"),
        .. Ascii(Found.Lobbies, "SteamMatchmaking", "SteamMatchMaking0", "OnlineSubsystemSteam"),
        .. Ascii(Found.Network, "SteamNetworking"),
        // A game that looks in this file for its own number, and closes when it finds another (Valheim does). Text in
        // .NET code is UTF-16.
        .. Ascii(Found.OwnNumber, "steam_appid.txt"),
        (Found.OwnNumber, Encoding.Unicode.GetBytes("steam_appid.txt")),
    ];

    // Assemblies of the engine and of Steam's wrappers: the wrappers name the lobbies in every game that has them.
    private static readonly string[] NotTheGame = ["unityengine", "unity.", "system", "mscorlib", "netstandard", "mono.", "microsoft.", "newtonsoft.",
        "com.rlabrecque.steamworks", "facepunch.steamworks", "steamworks.net"];

    private static IEnumerable<(Found, byte[])> Ascii(Found what, params string[] names) => names.Select(n => (what, Encoding.ASCII.GetBytes(n)));

    internal static OnlineScan Scan(string installDir)
    {
        var dlls = new List<string>();
        var exes = new List<string>();
        var code = new List<string>();
        var unityData = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool epic = false, guarded = false, taken = false, is64 = false;
        var found = Found.None;
        string records = Path.Combine(installDir, ManifestJobFactory.FixRecordDir) + Path.DirectorySeparatorChar;
        foreach (string path in Directory.EnumerateFiles(installDir, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            if (path.StartsWith(records, StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(path).ToLowerInvariant();
            bool runs = name.EndsWith(".exe") || name.EndsWith(".dll") || name.EndsWith(".sys");
            if (runs && AntiCheats.Any(a => name.StartsWith(a, StringComparison.Ordinal))) guarded = true;
            if (name is "steam_api64.dll" or "steam_api.dll") { dlls.Add(path); is64 |= name == "steam_api64.dll"; }
            else if (name.StartsWith("eossdk") && name.EndsWith(".dll")) epic = true;
            else if (ByFileName(name) is var byName and not Found.None) found |= byName;
            else if (name is ConfigName or "onlinefix64.dll" or "onlinefix.dll" or "steamfix64.dll" or "steamfix.dll") taken = true;
            else if (name.EndsWith(".exe") && !name.Contains("crashreport") && !name.Contains("crashhandler")) exes.Add(path);
            // A game's code can be in assemblies of any name.
            if (name.EndsWith(".dll") && Path.GetFileName(Path.GetDirectoryName(path)!).Equals("Managed", StringComparison.OrdinalIgnoreCase)
                && !NotTheGame.Any(n => name.StartsWith(n, StringComparison.Ordinal))) code.Add(path);
            // Unity lists there every assembly of the game, also when they are compiled into one file.
            if (name == "scriptingassemblies.json") found |= ByList(path);
            if (name is "global-metadata.dat" or "assembly-csharp.dll" or "globalgamemanagers" or "data.unity3d")
            {
                if (name.EndsWith(".dat")) code.Add(path);
                // <Game>_Data\Managed\x.dll, or <Game>_Data\il2cpp_data\Metadata\x.dat
                for (var dir = Path.GetDirectoryName(path); dir is not null && dir.Length > installDir.Length; dir = Path.GetDirectoryName(dir))
                    if (dir.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) && !dir.EndsWith("il2cpp_data", StringComparison.OrdinalIgnoreCase)) { unityData.Add(dir); break; }
            }
        }
        if (dlls.Count == 0) return new(OnlineKind.None, [], [], false, taken);

        // The configuration is read from beside the program that really runs, which many games keep folders down.
        var programs = unityData.Select(d => d[..^5] + ".exe").Where(File.Exists).ToList();
        bool unity = programs.Count > 0;
        if (!unity) programs = exes.Where(e => e.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        // Nothing says which one runs: beside the DLL, or in a folder above it, as in Portal 2. Each gets the configuration.
        if (programs.Count == 0)
            programs = exes.Where(e => dlls.Any(d => d.StartsWith(Path.GetDirectoryName(e) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(e => Path.GetDirectoryName(e), StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(Size)!).ToList();
        if (programs.Count == 0 && exes.MaxBy(Size) is { } largest) programs.Add(largest);
        if (programs.Count == 0) return new(OnlineKind.None, [], [], false, taken);
        if (!unity) code.AddRange(programs);

        foreach (string file in code) found |= Names(file);
        bool Has(Found what) => (found & what) != 0;
        // The parts for Epic and Photon are 64-bit, and Photon's is only for Unity. Where they cannot help, a game that
        // also has Steam's lobbies may keep its rooms there.
        bool photon = Has(Found.NewPhoton) && is64 && unity, epicPart = epic && is64;
        bool left = (Has(Found.Photon) && !photon) || (epic && !epicPart);
        bool elsewhere = left || Has(Found.Maybe);
        var kind = guarded || Has(Found.Other) || (elsewhere && !epicPart && !photon && !Has(Found.Lobbies)) ? OnlineKind.Unsupported
            : photon && epicPart ? OnlineKind.SteamEpicPhoton : photon ? OnlineKind.SteamPhoton : epicPart ? OnlineKind.SteamEpic
            : Has(Found.Lobbies | Found.Network) ? OnlineKind.Steam : OnlineKind.Unsure;
        return new(kind, dlls.Select(d => Relative(installDir, d)).ToList(),
            programs.Select(p => Relative(installDir, Path.GetDirectoryName(p)!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            programs.Any(HasSteamStub), taken, unity, elsewhere, Has(Found.OwnNumber));

        static long Size(string file) { try { return new FileInfo(file).Length; } catch { return 0; } }
    }

    private static string Relative(string root, string path)
    {
        string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        return rel == "." ? "" : rel;
    }

    private static Found ByFileName(string name) =>
        PhotonDlls.Contains(name) ? Found.Photon | Found.NewPhoton
        : OtherBackends.Contains(name) ? Found.Other
        : name == "partywin.dll" || (name.StartsWith("playfab") && name.EndsWith(".dll")) ? Found.Maybe : Found.None;

    private static Found ByList(string file)
    {
        var found = Found.None;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var n in doc.RootElement.GetProperty("names").EnumerateArray())
                found |= ByFileName(n.GetString()?.ToLowerInvariant() ?? "");
        }
        catch { /* its code is read too */ }
        return found;
    }

    private static Found Names(string file)
    {
        const int overlap = 64;
        var found = Found.None;
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            var buffer = new byte[(4 << 20) + overlap];
            int kept = 0;
            for (int read; (found & Found.Other) == 0 && (read = input.Read(buffer, kept, buffer.Length - kept)) > 0;)
            {
                var span = buffer.AsSpan(0, kept + read);
                foreach (var (what, name) in FoundBy) if ((found & what) != what && span.IndexOf(name) >= 0) found |= what;
                kept = Math.Min(overlap, span.Length);
                span[^kept..].CopyTo(buffer);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* cannot tell */ }
        return found;
    }

    /// <summary>Steam's own wrapper on the program, which checks who owns the game before it starts.</summary>
    private static bool HasSteamStub(string exe)
    {
        try
        {
            using var input = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(input);
            return pe.PEHeaders.SectionHeaders.Any(s => s.Name == ".bind");
        }
        catch { return false; }
    }

    // ── Is it there, and did it work ─────────────────────────────────

    /// <summary>False once a game update or Steam's file check put the game's own DLL back.</summary>
    internal static bool InPlace(string installDir, DenuvoFixRecord? record) => record is null || record.Files
        .Where(f => Path.GetFileName(f.RelativePath).StartsWith("steam_api", StringComparison.OrdinalIgnoreCase))
        .All(f => !string.IsNullOrEmpty(f.HashAfter) && FileHash.Matches(Path.Combine(installDir, f.RelativePath), f.HashAfter));

    /// <summary>The parts add to one log for every game they run in. It is enough to tell that this one got into
    /// Steam as Spacewar; only two people can tell that a room works.</summary>
    internal static bool OpenedWithIt(string installDir, string? log = null)
    {
        try
        {
            log ??= LogPath;
            if (!File.Exists(log)) return false;
            using var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Position = Math.Max(0, file.Length - (8 << 20)); // it is never emptied, and can take hundreds of MB
            using var reader = new StreamReader(file);
            bool here = false, spacewar = false, opened = false;
            while (reader.ReadLine() is { } line)
            {
                if (line.Contains("DLL Path: "))
                {
                    here = line.Contains(Path.TrimEndingDirectorySeparator(installDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    spacewar = false;
                    if (here) opened = false; // only its last run counts
                }
                else if (line.Contains("AppID forced to 480")) spacewar = true;
                else if (here && spacewar && line.Contains("SteamUser OK")) opened = true;
            }
            return opened;
        }
        catch { /* cannot tell */ }
        return false;
    }

    private static string LogPath => Path.Combine(Path.GetTempPath(), "uc_online2.log");
    private const int LogKept = 8 << 20;

    /// <summary>Some games make the parts add two lines per frame to that log, which is about 90 MB an hour and is
    /// never emptied. Keep its end, which is what <see cref="OpenedWithIt"/> reads.</summary>
    internal static void TrimLog(string? log = null)
    {
        try
        {
            log ??= LogPath;
            if (!File.Exists(log) || new FileInfo(log).Length < 4 * LogKept) return;
            // A game that is open adds to it line by line, and opens it each time.
            using var file = new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var end = new byte[LogKept];
            file.Position = file.Length - LogKept;
            file.ReadExactly(end);
            int line = Array.IndexOf(end, (byte)'\n') + 1;
            file.Position = 0;
            file.Write(end, line, end.Length - line);
            file.SetLength(file.Position);
        }
        catch { /* in use: the next time */ }
    }

    /// <summary>Look at the log now and then for as long as the app is open.</summary>
    internal static async Task WatchLogAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do TrimLog(); while (await timer.WaitForNextTickAsync());
    }

    // ── Build ────────────────────────────────────────────────────────

    /// <summary>The ZIP for one game: the Steam DLL in every place the game has it, and the configuration.</summary>
    public async Task<DownloadedFile> BuildAsync(long appId, string installDir, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Forget(installDir); // what is there now
        var scan = Tuned(appId, await Task.Run(() => ScanCached(installDir), ct));
        if (scan.Kind is OnlineKind.None or OnlineKind.Unsupported) throw Failed($"{appId} is {scan.Kind}");
        var parts = new List<Part>();
        if (scan.SteamDlls.Any(Is64)) parts.Add(Steam64);
        if (scan.SteamDlls.Any(d => !Is64(d))) parts.Add(Steam32);
        var plugins = new List<Part>();
        if (UsesEpic(scan.Kind)) plugins.Add(Epic);
        if (UsesPhoton(scan.Kind)) plugins.Add(Photon);
        parts.AddRange(plugins);
        try { await FetchAsync(parts, ct); }
        catch (Exception ex) when (ex is not ApiException && !ct.IsCancellationRequested) { throw Failed(ex.Message); }

        string dir = Path.Combine(HttpFileDownloader.StagingFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Label + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (string dll in scan.SteamDlls) zip.CreateEntryFromFile(PartPath(Is64(dll) ? Steam64 : Steam32), dll);
            string config = Config(appId, scan);
            foreach (string folder in scan.ConfigDirs)
            {
                string at = folder.Length == 0 ? "" : folder + "/";
                foreach (var plugin in plugins) zip.CreateEntryFromFile(PartPath(plugin), at + plugin.Name);
                if (WantsLoader(appId, scan, Path.Combine(installDir, folder))) zip.CreateEntryFromFile(LoaderPath, at + "version.dll");
                Write(at + ConfigName, config);
                // The DLL writes this very file when the game starts. As part of the fix, it goes away with it. A game
                // that reads it to check its own number needs that one, kept from the DLL by being read-only.
                bool own = config.Contains(OwnNumberSetting);
                Write(at + "steam_appid.txt", own ? appId + "\n" : "480\n", own);
            }
            void Write(string name, string text, bool readOnly = false)
            {
                var entry = zip.CreateEntry(name);
                if (readOnly) entry.ExternalAttributes = (int)FileAttributes.ReadOnly;
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        Forget(installDir);
        PluginLog.Log($"{Label}: {appId} built as {scan.Kind}, {scan.SteamDlls.Count} Steam DLL(s)");
        return new DownloadedFile(path, Label + ".zip");

        static bool Is64(string dll) => dll.EndsWith("64.dll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Unity opens the Steam DLL at the first Steam call, which can be after Epic or Photon started. The
    /// loader opens it right away. Never over a version.dll that is there, which is somebody's mod.</summary>
    internal bool WantsLoader(long appId, OnlineScan scan, string folder) =>
        scan.Unity && (UsesEpic(scan.Kind) || UsesPhoton(scan.Kind))
        && appId != 739630 // Phasmophobia closes when it finds one
        && File.Exists(LoaderPath) && !File.Exists(Path.Combine(folder, "version.dll"));

    private const string OwnNumberSetting = "RealAppIdEnv=true";

    internal static string Config(long appId, OnlineScan scan)
    {
        var known = Known.GetValueOrDefault(appId);
        bool epic = UsesEpic(scan.Kind), photon = UsesPhoton(scan.Kind);
        string[] settings = known?.Settings ?? [];
        var lines = new List<string>
        {
            "[Settings]", "AppId=480", $"ogAppId={appId.ToString(CultureInfo.InvariantCulture)}",
            $"GetStubbedLol={(scan.SteamStub ? "true" : "false")}",
        };
        // Between players the ticket is checked by the other player. Epic's servers get an anonymous login instead.
        if (!settings.Any(l => l.StartsWith("EmulateTicket=", StringComparison.Ordinal))) lines.Add(epic ? "PassthroughTicket=true" : "EmulateTicket=true");
        lines.AddRange(settings);
        if (scan.OwnNumber && !settings.Contains(OwnNumberSetting)) lines.Add(OwnNumberSetting);
        if (epic || photon) lines.Add("PluginsFolder=plugins");
        if (epic) lines.AddRange(["", "[EOS]", "DisplayName=Player " + Random.Shared.Next(1000, 10000), .. known?.Epic ?? []]);
        // Each player's game is its own Photon server, reached over Steam: nobody needs an account there.
        if (photon) lines.AddRange(["", "[Realtime]", "LocalMode=1"]);
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static ApiException Failed(string detail)
    {
        PluginLog.Log($"{Label}: failed: {detail}");
        return new ApiException($"{Label}: {Resources.Strings.Fixes_Toast_DownloadFailed_Body}");
    }

    // ── Parts ────────────────────────────────────────────────────────

    private string PartPath(Part part) => IsOurs(part) ? PhotonPath : Path.Combine(_partsDir, Path.GetFileName(part.Name));

    private bool IsOurs(Part part) => part == Photon && File.Exists(PhotonPath);

    /// <summary>Get the parts that are not here yet. Their release is 69 MB and they are 2: only they are read.</summary>
    private async Task FetchAsync(IReadOnlyList<Part> parts, CancellationToken ct)
    {
        await _partsGate.WaitAsync(ct);
        try
        {
            var missing = parts.Where(p => !IsOurs(p) && FileHash.Sha256(PartPath(p)) != p.Sha256).ToList();
            if (missing.Count == 0) return;
            Directory.CreateDirectory(_partsDir);
            await Task.Run(() =>
            {
                using var source = new RangeStream(_http, PartsUrl, ct);
                using var zip = new ZipArchive(source, ZipArchiveMode.Read);
                foreach (var part in missing)
                {
                    var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/" + part.Name, StringComparison.Ordinal))
                        ?? throw new InvalidDataException(part.Name + " is not there");
                    if (entry.Length > 8 << 20) throw new InvalidDataException(part.Name + " is too large");
                    using var data = new MemoryStream();
                    using (var input = entry.Open()) input.CopyTo(data);
                    // The release can be replaced under the same number. Anything but the checked file is refused.
                    if (Convert.ToHexString(SHA256.HashData(data.ToArray())).ToLowerInvariant() != part.Sha256)
                        throw new InvalidDataException(part.Name + " is not the file that was checked");
                    string temp = PartPath(part) + ".tmp";
                    File.WriteAllBytes(temp, data.ToArray());
                    File.Move(temp, PartPath(part), overwrite: true);
                }
            }, ct);
        }
        finally { _partsGate.Release(); }
    }

    /// <summary>A file on a server, read in pieces as they are needed.</summary>
    private sealed class RangeStream : Stream
    {
        private const int Block = 256 << 10;
        private readonly HttpClient _http;
        private readonly string _url;
        private readonly CancellationToken _ct;
        private readonly Dictionary<long, byte[]> _blocks = [];

        public RangeStream(HttpClient http, string url, CancellationToken ct)
        {
            (_http, _url, _ct) = (http, url, ct);
            using var res = Get(0, 0);
            Length = res.Content.Headers.ContentRange?.Length ?? throw new InvalidDataException("size unknown");
        }

        private HttpResponseMessage Get(long from, long to)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _url);
            req.Headers.UserAgent.ParseAdd("BetterLuaTools");
            req.Headers.Range = new RangeHeaderValue(from, to);
            var res = _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, _ct).GetAwaiter().GetResult();
            if (res.StatusCode == System.Net.HttpStatusCode.PartialContent) return res;
            res.Dispose(); // never the whole file
            throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= Length || count == 0) return 0;
            long n = Position / Block;
            if (!_blocks.TryGetValue(n, out var block))
            {
                using var res = Get(n * Block, Math.Min(Length, (n + 1) * Block) - 1);
                _blocks[n] = block = res.Content.ReadAsByteArrayAsync(_ct).GetAwaiter().GetResult();
                if (block.Length != Math.Min(Block, Length - n * Block)) throw new EndOfStreamException();
            }
            int at = (int)(Position % Block), take = Math.Min(count, block.Length - at);
            Array.Copy(block, at, buffer, offset, take);
            Position += take;
            return take;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length { get; }
        public override long Position { get; set; }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
