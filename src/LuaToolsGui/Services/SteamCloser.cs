using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace LuaToolsGui.Services;

/// <summary>State of the Windows service Steam installs. The numbers are those of Windows.</summary>
internal enum SteamServiceState { Missing = 0, Stopped = 1, StartPending = 2, StopPending = 3, Running = 4 }

/// <summary>
/// Closes Steam the way its own Exit does, and by force only when that does not work.
///
/// Steam updates itself when it opens, and with it the files of its Windows service. Killed right then (the
/// welcome screen used to do that seconds after our DLL had restarted Steam), the service can stay half
/// updated, and Steam opens with "the Steam service on this computer requires maintenance".
/// </summary>
internal sealed class SteamCloser(Func<SteamCloser.Look> look, Action askToClose, Action kill, Action<TimeSpan> sleep)
{
    /// <param name="Open">steam.exe or its interface is running.</param>
    /// <param name="OpenFor">Since the oldest steam.exe started.</param>
    /// <param name="HasInterface">Past its own update: the interface only opens after that.</param>
    internal readonly record struct Look(bool Open, TimeSpan OpenFor, bool HasInterface, SteamServiceState Service, bool GameRunning)
    {
        internal bool Settled => OpenFor > Opening || HasInterface && Service is SteamServiceState.Running or SteamServiceState.Missing;
    }

    /// <summary>After this long Steam is no longer opening, whatever its service says.</summary>
    internal static readonly TimeSpan Opening = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    public void Close()
    {
        var now = look();
        if (now.Open)
        {
            // With a game running the person was told that it closes too, and Steam would wait for it.
            if (now.GameRunning) kill();
            else
            {
                // Settled for a few looks in a row: the service starts, replaces its files and starts again.
                if (now.OpenFor <= Opening) Until(l => !l.Open || l.Settled, inARow: 6, TimeSpan.FromSeconds(60));
                askToClose();
                if (!Until(l => !l.Open, inARow: 1, TimeSpan.FromSeconds(20))) kill();
            }
        }
        // Opened again before the old service is gone, Steam cannot start the new one.
        Until(l => l.Service is SteamServiceState.Stopped or SteamServiceState.Missing, inARow: 1, TimeSpan.FromSeconds(8));
    }

    private bool Until(Func<Look, bool> done, int inARow, TimeSpan limit)
    {
        int row = 0;
        for (var waited = TimeSpan.Zero; ; waited += Step)
        {
            row = done(look()) ? row + 1 : 0;
            if (row >= inARow) return true;
            if (waited >= limit) return false;
            sleep(Step);
        }
    }

    // ── The real Steam ───────────────────────────────────────────────

    internal static SteamCloser For(string? steamDir) => new(
        LookAtSteam, () => AskToClose(steamDir), Kill, Thread.Sleep);

    private static Look LookAtSteam()
    {
        var steam = Process.GetProcessesByName("steam");
        var pages = Process.GetProcessesByName("steamwebhelper");
        try
        {
            TimeSpan openFor = TimeSpan.Zero;
            foreach (var p in steam)
            {
                try { if (DateTime.Now - p.StartTime is var t && t > openFor) openFor = t; }
                catch { openFor = TimeSpan.MaxValue; } // cannot be read: do not wait for it
            }
            return new Look(steam.Length + pages.Length > 0, openFor, pages.Length > 0, ServiceState(), AppUpdateWatcher.GameRunning());
        }
        finally { foreach (var p in steam.Concat(pages)) p.Dispose(); }
    }

    private static void AskToClose(string? steamDir)
    {
        if (steamDir is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(steamDir, "steam.exe"), "-shutdown")
                { UseShellExecute = true, WorkingDirectory = steamDir })?.Dispose();
        }
        catch { /* closed by force instead */ }
    }

    private static void Kill()
    {
        foreach (var proc in Process.GetProcessesByName("steam").Concat(Process.GetProcessesByName("steamwebhelper")))
        {
            try { proc.Kill(entireProcessTree: true); proc.WaitForExit(8000); }
            catch { /* already gone / access denied */ }
            finally { proc.Dispose(); }
        }
    }

    internal static SteamServiceState ServiceState()
    {
        nint manager = OpenSCManagerW(null, null, 0x0001 /* SC_MANAGER_CONNECT */);
        if (manager == 0) return SteamServiceState.Missing;
        try
        {
            nint service = OpenServiceW(manager, "Steam Client Service", 0x0004 /* SERVICE_QUERY_STATUS */);
            if (service == 0) return SteamServiceState.Missing;
            try
            {
                return QueryServiceStatus(service, out var status) && Enum.IsDefined((SteamServiceState)status.CurrentState)
                    ? (SteamServiceState)status.CurrentState : SteamServiceState.Missing;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenServiceW(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(nint service, out ServiceStatus status);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
