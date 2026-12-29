using Microsoft.Win32;

namespace LuaToolsGui.Services;

/// <summary>
/// Brings a new release to people who leave the app open. The other triggers are Steam opening and the
/// Settings button, so an app that stays in the tray for days would never notice one.
/// </summary>
/// <remarks>
/// The restart takes a few seconds and nobody asked for it, so it waits for a moment when it cannot be
/// noticed: window hidden, nothing downloading or installing, no game running. Closing the app or opening
/// Steam still applies the update as before.
/// </remarks>
public sealed class AppUpdateWatcher(UpdateService updates)
{
    /// <summary>Tells the relaunched process that it was not started by the user or by Steam.</summary>
    public const string BackgroundArg = "--background-update";

    internal static readonly TimeSpan CheckEvery = TimeSpan.FromHours(2);
    internal static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(1);

    /// <summary>State of the app at the moment a restart is considered.</summary>
    internal readonly record struct Situation(bool WindowOpen, bool Busy, bool GameRunning)
    {
        public bool CanRestart => !WindowOpen && !Busy && !GameRunning;
    }

    /// <summary>Dispatches the restart decision and action to the UI thread.</summary>
    internal static bool TryRestartIfIdle(Func<Situation> look, Func<Func<bool>, bool> onUi, Action restart)
    {
        return onUi(() =>
        {
            // The user can open the window or start work while dispatch is pending.
            if (!look().CanRestart) return false;
            restart();
            return true;
        });
    }

    private readonly SemaphoreSlim _hurry = new(0, 1);

    /// <summary>Look again now instead of at the next turn: an update is ready but had to wait.</summary>
    internal void Hurry()
    {
        try { _hurry.Release(); } catch (SemaphoreFullException) { /* already on its way */ }
    }

    /// <summary>Runs for the life of the app. <paramref name="offer"/> is called once when the update is ready
    /// but the window is open, so the user can choose to restart now.</summary>
    internal async Task RunAsync(Func<Situation> look, Action offer, Action restart, CancellationToken ct = default)
    {
        // Random, so that not every copy asks GitHub at the same minute after a release.
        var delay = TimeSpan.FromMinutes(10 + Random.Shared.Next(20));
        bool offered = false;
        while (!ct.IsCancellationRequested)
        {
            try { await _hurry.WaitAsync(delay, ct); } catch (OperationCanceledException) { return; }
            delay = CheckEvery;
            try
            {
                if (await updates.CheckAndStageAsync() != UpdateCheckResult.Ready) continue;
                delay = RetryEvery;
                var now = look();
                if (now.CanRestart && !updates.StagedVersionFailed) restart();
                else if (now.WindowOpen && !offered) { offered = true; offer(); }
            }
            catch (Exception ex) { PluginLog.Log($"Background update check failed: {ex.Message}"); }
        }
    }

    internal static readonly string[] OverlayProcesses = ["gameoverlayui64", "gameoverlayui"];

    private static bool IsRunning(string name)
    {
        var found = System.Diagnostics.Process.GetProcessesByName(name);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    internal static bool GameRunning()
    {
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "RunningAppID", 0) is int id && id != 0) return true;
        }
        catch { /* look at the overlay */ }
        // A game with an online fix tells Steam it is Spacewar, and the number above goes back to 0 while it
        // is still open. Steam's overlay runs next to every game, that one included.
        return OverlayProcesses.Any(IsRunning);
    }
}
