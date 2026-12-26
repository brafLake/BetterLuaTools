using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace LuaToolsGui.Services;

internal enum SteamCompat { Unknown, Supported, Waiting }

/// <summary>
/// Watches whether the installed Steam version is supported by BetterSteamTools.
/// </summary>
/// <remarks>
/// The DLL inside Steam needs three small files that describe the exact Steam build (named after the
/// SHA-256 of steamclient64.dll / steamui.dll). An upstream robot publishes them for each Steam update,
/// usually within hours. The DLL looks for them only once, while Steam starts, so a user who updated
/// Steam before they existed had every added game disappear until some later restart, with no hint that
/// waiting was the answer. This service asks the same mirrors for the same files, stores them where the
/// DLL looks first, and says when a restart will help.
/// </remarks>
public sealed class SteamCompatibilityService
{
    private static readonly (string Channel, string Component, string Dll)[] Needed =
    [
        ("pattern", "steamclient", "steamclient64.dll"),
        ("pattern", "steamui", "steamui.dll"),
        ("ipc", "steamclient", "steamclient64.dll"),
    ];

    // Same mirrors as the DLL (RemoteToml.cpp).
    private static readonly string[] Mirrors =
    [
        "https://cdn.jsdelivr.net/gh/madoiscool/steam-monitor@{0}/{1}/{2}.toml",
        "https://git.lua.tools/luatools/steam-monitor/raw/branch/{0}/{1}/{2}.toml",
        "https://raw.githubusercontent.com/madoiscool/steam-monitor/{0}/{1}/{2}.toml",
    ];

    private readonly SteamService? _steam;
    private readonly HttpClient _http;
    private readonly Dictionary<string, (long Size, DateTime Time, string Sha)> _hashes = new();
    private string? _announced; // Steam build the user was already told is not supported yet

    public SteamCompatibilityService(SteamService steam) : this(AppHttp.Create(TimeSpan.FromSeconds(15))) => _steam = steam;

    internal SteamCompatibilityService(HttpClient http) => _http = http;

    /// <summary>Runs for the life of the app. <paramref name="notify"/> receives a ready-to-show message.</summary>
    public async Task RunAsync(Action<string> notify, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var state = SteamCompat.Unknown;
            try
            {
                if (_steam?.EffectivePath is { } root && File.Exists(Path.Combine(root, "OpenSteamTool.dll")))
                {
                    state = await CheckAsync(root, ct);
                    if (NextNotice(state, BuildKey(root), SteamStartedAt() is not null) is { } message) notify(message);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { PluginLog.Log($"Steam compatibility check failed: {ex.Message}"); }

            // Supported costs one file-time comparison, so it can be frequent enough to notice an update.
            await Task.Delay(state == SteamCompat.Waiting ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(2), ct)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>One message when support is missing, one when it arrives and Steam has to be restarted.</summary>
    internal string? NextNotice(SteamCompat state, string build, bool steamRunning)
    {
        if (state == SteamCompat.Waiting && _announced != build)
        {
            _announced = build;
            PluginLog.Log($"Steam build {build} is not supported by BetterSteamTools yet");
            return Resources.Strings.SteamCompat_Waiting;
        }
        if (state == SteamCompat.Supported && _announced is not null)
        {
            _announced = null;
            PluginLog.Log($"Steam build {build} is supported now");
            return steamRunning ? Resources.Strings.SteamCompat_Ready : null; // next start picks it up
        }
        return null;
    }

    internal async Task<SteamCompat> CheckAsync(string root, CancellationToken ct)
    {
        bool offline = false, unpublished = false;
        foreach (var (channel, component, dll) in Needed)
        {
            string path = Path.Combine(root, dll);
            if (!File.Exists(path)) return SteamCompat.Unknown; // Steam is replacing its files right now
            string sha = HashOf(path);
            string cached = Path.Combine(root, "opensteamtool", channel, component, sha + ".toml");
            if (File.Exists(cached) && new FileInfo(cached).Length > 0) continue;

            bool? found = await FetchAsync(channel, component, sha, cached, ct);
            if (found is null) offline = true;
            else if (found == false) unpublished = true;
        }
        return unpublished ? SteamCompat.Waiting : offline ? SteamCompat.Unknown : SteamCompat.Supported;
    }

    /// <summary>True = stored, false = a mirror says it does not exist, null = no usable answer.</summary>
    private async Task<bool?> FetchAsync(string channel, string component, string sha, string target, CancellationToken ct)
    {
        bool notFound = false;
        foreach (string mirror in Mirrors)
        {
            try
            {
                using var res = await _http.GetAsync(string.Format(mirror, channel, component, sha), ct);
                if (res.StatusCode == HttpStatusCode.NotFound) { notFound = true; continue; }
                if (!res.IsSuccessStatusCode) continue;
                byte[] body = await res.Content.ReadAsByteArrayAsync(ct);
                if (!LooksLikeToml(body)) continue; // a captive portal answers 200 with a web page

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string tmp = target + ".btl.tmp";
                await File.WriteAllBytesAsync(tmp, body, ct);
                File.Move(tmp, target, overwrite: true); // the DLL must never read half a file
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { /* next mirror */ }
        }
        return notFound ? false : null;
    }

    internal static bool LooksLikeToml(byte[] body)
    {
        if (body.Length is 0 or > 8 * 1024 * 1024) return false;
        string head = Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 4096)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return head.Length > 0 && head[0] != '<' && head.Contains('=');
    }

    private string HashOf(string path)
    {
        var info = new FileInfo(path);
        if (_hashes.TryGetValue(path, out var known) && known.Size == info.Length && known.Time == info.LastWriteTimeUtc)
            return known.Sha;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        _hashes[path] = (info.Length, info.LastWriteTimeUtc, sha);
        return sha;
    }

    private string BuildKey(string root) => string.Join('+',
        Needed.Select(n => n.Dll).Distinct().Select(d => HashOf(Path.Combine(root, d))[..12]));

    private static DateTime? SteamStartedAt()
    {
        foreach (var p in Process.GetProcessesByName("steam"))
            using (p)
                try { return p.StartTime; } catch { return DateTime.MinValue; }
        return null;
    }
}
