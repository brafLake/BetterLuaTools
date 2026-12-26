using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaToolsGui.Services;

namespace LuaToolsGui.ViewModels;

public partial class LuaTileViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewDlc))]
    [NotifyPropertyChangedFor(nameof(NewDlcLabel))]
    private IReadOnlyList<NewDlc> _newDlc = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotUpdatingDlc))]
    private bool _isUpdatingDlc;

    public bool NotUpdatingDlc => !IsUpdatingDlc;
    public bool HasNewDlc => NewDlc.Count > 0;
    public string NewDlcLabel => NewDlc.Count == 1
        ? Resources.Strings.Manage_Dlc_One
        : string.Format(Resources.Strings.Manage_Dlc_Many, NewDlc.Count);
}

/// <summary>The "new DLC" notice on the Manage page and the button that adds it.</summary>
public partial class ManageViewModel
{
    private readonly DlcUpdateService? _dlc;
    private CancellationTokenSource? _dlcCts;

    /// <summary>Test seam: stands in for the confirmation dialog.</summary>
    internal Func<string, string, bool> ConfirmDlcUpdate { get; set; } = (body, title) =>
        MessageBox.Show(body, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    /// <summary>Fill the notices in the background, one game at a time (each at most once a day).</summary>
    private void StartDlcCheck(IReadOnlyList<LuaTileViewModel> tiles)
    {
        if (_dlc is not { } dlc) return;
        _dlcCts?.Cancel();
        var cts = _dlcCts = new CancellationTokenSource();
        var games = tiles.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                // What is already known first: no waiting behind the rest of the library.
                foreach (var tile in games) Show(tile, dlc.Known(tile.AppId));
                foreach (var tile in games)
                {
                    if (cts.Token.IsCancellationRequested) return;
                    if (!dlc.IsDue(tile.AppId)) continue;
                    Show(tile, await dlc.CheckAsync(tile.AppId, cts.Token));
                    await Task.Delay(500, cts.Token);
                }
            }
            catch (OperationCanceledException) { /* superseded by a newer load */ }
            catch (Exception ex) { PluginLog.Log($"NewDlc: library check stopped ({ex.Message})"); }
        });

        static void Show(LuaTileViewModel tile, IReadOnlyList<NewDlc> found)
        {
            if (!tile.NewDlc.SequenceEqual(found)) OnUi(() => tile.NewDlc = found);
        }
    }

    [RelayCommand]
    private async Task UpdateDlc(LuaTileViewModel tile)
    {
        if (_dlc is not { } dlc || tile.IsUpdatingDlc || !tile.HasNewDlc) return;
        string title = Resources.Strings.Manage_Action_UpdateDlc;
        string body = string.Format(Resources.Strings.Manage_Dlc_Confirm_Body, tile.Name,
            string.Join("\n", tile.NewDlc.Select(d => "• " + d.Name)));
        if (!ConfirmDlcUpdate(body, title)) return;

        tile.IsUpdatingDlc = true;
        try
        {
            if (await dlc.StartAsync(tile.AppId, autoPick: true) is { } code)
            {
                _toast.Show(title, code switch
                {
                    "fix" => Resources.Strings.Dlc_Err_Fix,
                    "busy" => Resources.Strings.Dlc_Err_Busy,
                    _ => Resources.Strings.Manage_Toast_NotFound_Body,
                }, error: true);
                return;
            }
            var (message, failed) = await dlc.WaitAsync(tile.AppId);
            if (message is not null) _toast.Show(title, message, error: failed);
            tile.NewDlc = dlc.Known(tile.AppId);
        }
        catch (Exception ex) { _toast.Show(title, ex.Message, error: true); }
        finally { tile.IsUpdatingDlc = false; }
    }
}
