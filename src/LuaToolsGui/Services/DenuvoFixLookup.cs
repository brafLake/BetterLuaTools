using System.Collections.Concurrent;
using LuaToolsGui.Models;

namespace LuaToolsGui.Services;

/// <summary>
/// The lua.tools fixes of a game for the pages inside Steam, which ask often and give up after a few seconds.
/// One request per game at a time: a page that asks again joins the one still running instead of starting over,
/// so a slow server still gets to answer.
/// </summary>
internal sealed class DenuvoFixLookup(Func<long, CancellationToken, Task<DenuvoFixesResponse?>> fetch, TimeProvider? time = null)
{
    // The API client's own limit is 5 minutes, meant for big downloads.
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FreshList = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FreshNothing = TimeSpan.FromSeconds(15); // no fixes, or no answer
    private static readonly TimeSpan KeepOldList = TimeSpan.FromMinutes(10);

    private sealed record Entry(DateTimeOffset At, DateTimeOffset AskAgainAt, bool Ok, DenuvoFixesResponse? Data);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<long, Entry> _known = new();
    private readonly Dictionary<long, Task<Entry>> _running = [];

    /// <summary>Ok = lua.tools answered (Data null: it has nothing for this game). Not Ok = no answer within
    /// <paramref name="patience"/>, and none recent enough to show instead.</summary>
    public async Task<(bool Ok, DenuvoFixesResponse? Data)> GetAsync(long appId, TimeSpan patience)
    {
        if (_known.TryGetValue(appId, out var known) && _time.GetUtcNow() < known.AskAgainAt) return (known.Ok, known.Data);

        Task<Entry> request;
        lock (_running)
            if (!_running.TryGetValue(appId, out request!))
                _running[appId] = request = Task.Run(() => FetchAsync(appId));

        if (await Task.WhenAny(request, Task.Delay(patience)) == request)
        {
            var entry = await request;
            return (entry.Ok, entry.Data);
        }
        return known is { Ok: true } && _time.GetUtcNow() - known.At < KeepOldList ? (true, known.Data) : (false, null);
    }

    private async Task<Entry> FetchAsync(long appId)
    {
        Entry entry;
        try
        {
            using var limit = new CancellationTokenSource(RequestLimit);
            var data = await fetch(appId, limit.Token);
            var now = _time.GetUtcNow();
            entry = new Entry(now, now + (data is null ? FreshNothing : FreshList), true, data);
        }
        catch
        {
            // Unreachable is not "this game has no fixes": a recent list stays on screen.
            var now = _time.GetUtcNow();
            entry = _known.TryGetValue(appId, out var old) && old.Ok && now - old.At < KeepOldList
                ? old with { AskAgainAt = now + FreshNothing }
                : new Entry(now, now + FreshNothing, false, null);
        }

        // Otherwise it grows with every game looked at.
        if (_known.Count > 200)
            foreach (var (id, e) in _known)
                if (_time.GetUtcNow() - e.At > KeepOldList) _known.TryRemove(id, out _);
        _known[appId] = entry;
        lock (_running) _running.Remove(appId);
        return entry;
    }
}
