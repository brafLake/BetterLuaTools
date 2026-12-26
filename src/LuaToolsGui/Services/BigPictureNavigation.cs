using System.Globalization;
using System.Text.Json;

namespace LuaToolsGui.Services;

/// <summary>Coordinates the one pending library navigation after a Big Picture restart.</summary>
internal sealed class BigPictureNavigation
{
    private const long TimeoutMs = 180_000;
    private const long CheckIntervalMs = 2_000;
    private const long RetryIntervalMs = 10_000;
    private readonly object _gate = new();
    private long _appId;
    private long _version;
    private long _deadlineMs;
    private long _checkIntervalMs = CheckIntervalMs;
    private long _retryIntervalMs = RetryIntervalMs;
    private long? _lastCheckMs;
    private long? _lastSendMs;

    internal void Request(long appId, long nowMs, long checkIntervalMs = CheckIntervalMs,
        long retryIntervalMs = RetryIntervalMs, long timeoutMs = TimeoutMs)
    {
        if (appId <= 0 || appId > uint.MaxValue) return;
        lock (_gate)
        {
            _version++;
            _appId = appId;
            _deadlineMs = nowMs + Math.Max(1, timeoutMs);
            _checkIntervalMs = Math.Max(1, checkIntervalMs);
            _retryIntervalMs = Math.Max(1, retryIntervalMs);
            _lastCheckMs = null;
            _lastSendMs = null;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _version++;
            _appId = 0;
        }
    }

    internal bool TryBeginCheck(long nowMs, out long appId, out long version)
    {
        lock (_gate)
        {
            appId = _appId;
            version = _version;
            if (_appId == 0) return false;
            if (nowMs >= _deadlineMs)
            {
                _appId = 0;
                return false;
            }
            if (_lastCheckMs is { } last && nowMs - last < _checkIntervalMs) return false;
            _lastCheckMs = nowMs;
            return true;
        }
    }

    internal bool TryMarkSent(long version, long nowMs)
    {
        lock (_gate)
        {
            if (_appId == 0 || _version != version || nowMs >= _deadlineMs) return false;
            if (_lastSendMs is { } last && nowMs - last < _retryIntervalMs) return false;
            _lastSendMs = nowMs;
            return true;
        }
    }

    internal void Complete(long version)
    {
        lock (_gate)
        {
            if (_version == version) _appId = 0;
        }
    }
}

internal static class BigPictureRestartRequest
{
    /// <summary>Accept an empty body, or a JSON object with an optional Steam app ID.</summary>
    internal static bool TryParseAppId(string? body, out uint appId)
    {
        appId = 0;
        if (string.IsNullOrWhiteSpace(body)) return true;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("appid", out var value)) return true;
            return value.ValueKind switch
            {
                JsonValueKind.Number => value.TryGetUInt32(out appId),
                JsonValueKind.String => uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out appId),
                _ => false,
            };
        }
        catch (JsonException) { return false; }
    }
}
