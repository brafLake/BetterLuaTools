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

    /// <summary>Every released DLC of the game, filled when its details are open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDlc))]
    [NotifyPropertyChangedFor(nameof(AllDlcIncluded))]
    [NotifyPropertyChangedFor(nameof(HasDlcToInstall))]
    private IReadOnlyList<DlcChoice> _dlcChoices = [];

    public bool HasDlc => DlcChoices.Count > 0;
    public bool AllDlcIncluded => HasDlc && DlcChoices.All(c => !c.CanChoose);
    public bool HasDlcToInstall => HasDlc && !AllDlcIncluded;

    public bool NotUpdatingDlc => !IsUpdatingDlc;
    public bool HasNewDlc => NewDlc.Count > 0;
    public string NewDlcLabel => NewDlc.Count == 1
        ? Resources.Strings.Manage_Dlc_One
        : string.Format(Resources.Strings.Manage_Dlc_Many, NewDlc.Count);
}

/// <summary>One line of the DLC list in a game's details.</summary>
public partial class DlcChoice(DlcItem dlc) : ObservableObject
{
    public long AppId => dlc.AppId;
    public string Name => dlc.Name;
    public string State => dlc.State;
    public bool CanChoose => dlc.State != DlcItem.Included;
    public string StateLabel => dlc.State switch
    {
        DlcItem.Included => Resources.Strings.Dlc_State_Included,
        DlcItem.Off => Resources.Strings.Dlc_State_Off,
        _ => Resources.Strings.Dlc_State_Missing,
    };

    /// <summary>Missing ones start ticked; one the person switched off does not.</summary>
    [ObservableProperty] private bool _isChosen = dlc.State == DlcItem.Missing;
}

/// <summary>The "new DLC" notice on the Manage page and the DLC list and button in a game's details.</summary>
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

    /// <summary>Fill the DLC list of the open game.</summary>
    internal async Task LoadDlcAsync(LuaTileViewModel tile)
    {
        if (_dlc is not { } dlc) return;
        try
        {
            await Task.Run(() => dlc.CheckAsync(tile.AppId));
            tile.DlcChoices = dlc.KnownAll(tile.AppId).Select(d => new DlcChoice(d)).ToList();
            tile.NewDlc = dlc.Known(tile.AppId);
        }
        catch (Exception ex) { PluginLog.Log($"NewDlc appid={tile.AppId}: list not loaded ({ex.Message})"); }
    }

    [RelayCommand(AllowConcurrentExecutions = true)] // one per game: IsUpdatingDlc guards each
    private async Task UpdateDlc(LuaTileViewModel tile)
    {
        if (_dlc is not { } dlc || tile.IsUpdatingDlc) return;
        var chosen = tile.DlcChoices.Where(c => c.CanChoose && c.IsChosen).ToList();
        if (chosen.Count == 0) return;
        string title = Resources.Strings.Manage_Action_UpdateDlc;
        // Only missing DLCs need a download; a switched-off one is already in the files.
        string format = chosen.Any(c => c.State == DlcItem.Missing)
            ? Resources.Strings.Manage_Dlc_Confirm_Body : Resources.Strings.Manage_Dlc_Confirm_Free;
        string body = string.Format(format, tile.Name, string.Join("\n", chosen.Select(c => "• " + c.Name)));
        if (!ConfirmDlcUpdate(body, title)) return;

        tile.IsUpdatingDlc = true;
        try
        {
            if (await dlc.StartAsync(tile.AppId, chosen.Select(c => c.AppId).ToHashSet(), autoPick: true) is { } code)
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
            await LoadDlcAsync(tile);
        }
        catch (Exception ex) { _toast.Show(title, ex.Message, error: true); }
        finally { tile.IsUpdatingDlc = false; }
    }
}
