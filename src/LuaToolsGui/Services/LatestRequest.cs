namespace LuaToolsGui.Services;

/// <summary>
/// Keeps one screen showing the answer to the LAST thing asked. Starting a request cancels the one
/// before it, and an answer may only be shown while its request is still the current one: cancelling a
/// token does not stop an answer (or an error) that had already arrived.
/// </summary>
/// <remarks>Not thread-safe on purpose: it belongs to a view model, so to the dispatcher.</remarks>
internal sealed class LatestRequest
{
    private CancellationTokenSource? _current;

    /// <summary>Start a request, superseding the previous one.</summary>
    public CancellationToken Begin()
    {
        Cancel();
        _current = new CancellationTokenSource();
        return _current.Token;
    }

    /// <summary>Supersede the current request without starting another.</summary>
    public void Cancel()
    {
        var old = _current;
        _current = null;
        old?.Cancel();
    }

    /// <summary>True while nothing newer has started since this token was handed out.</summary>
    public bool IsCurrent(CancellationToken token) => _current is { } c && c.Token == token;
}
