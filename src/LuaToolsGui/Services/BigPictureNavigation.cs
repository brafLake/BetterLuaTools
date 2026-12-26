using System.Globalization;
using System.Text.Json;

namespace LuaToolsGui.Services;

internal enum NavigationStep { Wait, Send, Done }

/// <summary>Coordinates the one pending library navigation after a Big Picture restart.</summary>
internal sealed class BigPictureNavigation
{
    private const long TimeoutMs = 180_000;
    private const long CheckIntervalMs = 2_000;
    private const long RetryIntervalMs = 10_000;
    private const long RouteRenderMs = 8_000;
    private readonly object _gate = new();
    private long _appId;
    private long _version;
    private long _deadlineMs;
    private long _checkIntervalMs = CheckIntervalMs;
    private long _retryIntervalMs = RetryIntervalMs;
    private long? _lastCheckMs;
    private long? _lastSendMs;
    private bool _reachedRoute;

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
            _reachedRoute = false;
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

    /// <summary>
    /// Decide what the pending navigation should do now. Sends as few <c>steam://open/games/details</c>
    /// commands as possible: every one of them re-navigates Steam, so repeating it on a page that is
    /// already opening redraws it, and repeating it after the user moved on drags them back.
    /// </summary>
    /// <param name="bigPicture">The Big Picture main window exists.</param>
    /// <param name="onAppRoute">Steam's current route is this app's library page.</param>
    /// <param name="pageReady">The Big Picture script has recognised this app's page.</param>
    internal NavigationStep Next(long version, long nowMs, bool bigPicture, bool onAppRoute, bool pageReady)
    {
        lock (_gate)
        {
            if (_appId == 0 || _version != version || nowMs >= _deadlineMs) return NavigationStep.Wait;
            if (pageReady) return Finish();
            if (onAppRoute)
            {
                // The page is opening. Give it time to render before asking again.
                _reachedRoute = true;
                if (_lastSendMs is not { } sent) { _lastSendMs = nowMs; return NavigationStep.Wait; }
                if (nowMs - sent < Math.Max(RouteRenderMs, _retryIntervalMs)) return NavigationStep.Wait;
            }
            else if (_reachedRoute)
            {
                return Finish(); // it did open, and the user has already gone somewhere else
            }
            // After a restart the window is still coming up. Outside Big Picture nothing could ever
            // confirm the page, so a blind retry would fight the user until the deadline.
            if (!bigPicture) return NavigationStep.Wait;
            return TryMarkSent(version, nowMs) ? NavigationStep.Send : NavigationStep.Wait;
        }

        NavigationStep Finish()
        {
            _appId = 0;
            return NavigationStep.Done;
        }
    }

    /// <summary>True when a SharedJSContext URL is the library page of this app.</summary>
    internal static bool IsAppRoute(string? url, long appId)
    {
        if (string.IsNullOrEmpty(url)) return false;
        string marker = "/library/app/" + appId.ToString(CultureInfo.InvariantCulture);
        int at = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        int end = at + marker.Length;
        return end == url.Length || !char.IsAsciiDigit(url[end]);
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
