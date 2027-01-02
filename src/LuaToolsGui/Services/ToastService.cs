using System.Windows;
using System.Windows.Controls;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace LuaToolsGui.Services;

/// <summary>
/// App-wide bottom-right toast feedback. Thin wrapper over Wpf.Ui's SnackbarService. The presenter
/// is attached once from MainWindow (see App.OnStartup). Safe to call from any thread.
/// </summary>
public class ToastService
{
    private readonly SnackbarService _snackbar = new();
    private SnackbarPresenter? _presenter;

    // The prompt still waiting for an answer, and the bar showing it (null while a toast is over it).
    private Action? _showPrompt;
    private Snackbar? _promptBar;
    private System.Windows.Threading.DispatcherTimer? _promptReturn;
    private static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(3);

    /// <summary>Wire the presenter that hosts the toasts (called once after the window is built).</summary>
    public void Attach(SnackbarPresenter presenter)
    {
        _presenter = presenter;
        _snackbar.SetSnackbarPresenter(presenter);
    }

    /// <summary>Show a transient toast (auto-dismiss). Marshals to the UI thread; no-ops if unattached.</summary>
    public void Show(string title, string message, bool error = false)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        void Post()
        {
            // A toast takes the place of whatever is showing. The prompt comes back after it: the user has
            // not answered it, and nothing else would offer it again.
            if (_showPrompt is not null)
            {
                _promptBar = null;
                _promptReturn ??= new(ToastTime + TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Normal,
                    (_, _) => { _promptReturn!.Stop(); if (_promptBar is null) _showPrompt?.Invoke(); }, dispatcher);
                _promptReturn.Stop();
                _promptReturn.Start();
            }
            _snackbar.Show(
                title, message,
                error ? ControlAppearance.Caution : ControlAppearance.Secondary,
                null,
                ToastTime);
        }

        if (dispatcher.CheckAccess()) Post();
        else dispatcher.Invoke(Post);
    }

    /// <summary>
    /// Show a PERSISTENT toast with an action button (no auto-dismiss; user-closable). Used for the
    /// "update ready" prompt: the action runs <paramref name="onAction"/> (e.g. restart).
    /// </summary>
    public void ShowAction(string title, string message, string actionLabel, Action onAction, bool error = false)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        void Ask()
        {
            _showPrompt = Post; // only one prompt at a time: the newest
            Post();
        }

        void Post()
        {
            if (_presenter is null) return;
            var bar = new Snackbar(_presenter)
            {
                Title = title,
                Appearance = error ? ControlAppearance.Caution : ControlAppearance.Secondary,
                Icon = new SymbolIcon(SymbolRegular.ArrowSync24),
                // No "infinite" sentinel exists: Timeout is how long it's VISIBLE (Zero = dismiss
                // instantly), so use a very large value to effectively persist until acted on / closed.
                Timeout = TimeSpan.FromDays(1),
                IsCloseButtonEnabled = true,
            };

            // Build the body: message + a real action button we fully control (TemplateButtonCommand
            // is read-only in this Wpf.Ui version, and its label isn't settable, so use our own button).
            var actionBtn = new Wpf.Ui.Controls.Button
            {
                Content = actionLabel,
                Appearance = ControlAppearance.Primary,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            // One answer per prompt: a second click would start the action twice (two restarts).
            actionBtn.Click += (_, _) =>
            {
                actionBtn.IsEnabled = false;
                _showPrompt = null;
                _ = _presenter.HideCurrent();
                onAction();
            };
            // Closed by the user, as opposed to replaced by a toast.
            bar.Closed += (_, _) => { if (ReferenceEquals(_promptBar, bar)) { _promptBar = null; _showPrompt = null; } };

            bar.Content = new StackPanel
            {
                Children =
                {
                    new System.Windows.Controls.TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    actionBtn,
                },
            };
            _promptBar = bar;
            bar.Show();
        }

        if (dispatcher.CheckAccess()) Ask();
        else dispatcher.Invoke(Ask);
    }
}
