using System.Diagnostics;
using System.Windows;

namespace LuaToolsGui.Views;

/// <summary>
/// One-time teaching popup for the optional Ryuu's Manifest provider (second source for manifests/luas,
/// +50 free downloads/day, optional fallback). Shown once per user (SettingsService.RyuuIntroSeen):
/// explains the three steps (Discord connect, copy auth_key, paste in Settings) and can open the
/// Discord login page and/or the Settings page directly.
/// </summary>
public partial class RyuuIntroDialog : Wpf.Ui.Controls.FluentWindow
{
    public bool OpenSettingsRequested { get; private set; }

    public RyuuIntroDialog()
    {
        InitializeComponent();
    }

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://generator.ryuu.lol/login?next=/api") { UseShellExecute = true });
        }
        catch { /* browser failure must not crash the dialog */ }
        OpenSettingsRequested = true;
        Close();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        OpenSettingsRequested = true;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}