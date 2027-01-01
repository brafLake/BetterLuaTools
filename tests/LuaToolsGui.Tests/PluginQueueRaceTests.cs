using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class PluginQueueRaceTests : IDisposable
{
    private const long AppId = 220;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly TempDir _dir = new();
    private readonly Dispatcher _ui;
    private readonly DownloadQueue _queue;
    private readonly PluginAddService _service;
    private readonly LuaVault _vault;
    private readonly string _live;

    public PluginQueueRaceTests()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ui = ready.Task.WaitAsync(Limit).GetAwaiter().GetResult();
        string plugin = Path.Combine(_dir.Path, "plugin");
        Directory.CreateDirectory(plugin);
        _live = Path.Combine(plugin, $"{AppId}.lua");
        _vault = new LuaVault(() => plugin, Path.Combine(_dir.Path, "vault"));
        _queue = _ui.Invoke(() => new DownloadQueue(new CacheService(_dir.Path), NullLogger<DownloadQueue>.Instance));
        _service = _ui.Invoke(() => new PluginAddService(null!, null!, null!, null!, _queue, null!, _vault, null!)
            { WriteLog = _ => { } });
    }

    private PluginAddService.AddState Register()
    {
        var state = new PluginAddService.AddState { AppId = AppId };
        var field = typeof(PluginAddService).GetField("_states", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ConcurrentDictionary<long, PluginAddService.AddState>)field.GetValue(_service)!)[AppId] = state;
        return state;
    }

    private static DownloadJob Job() => new(DownloadKind.Manifest, $"manifest:{AppId}", AppId,
        "test", "test", null, (_, _, _) => throw new InvalidOperationException("No downloads in tests"),
        (_, _, _) => throw new InvalidOperationException("No installs in tests"));

    private async Task<ManualResetEventSlim> BlockDispatcher()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        _ = _ui.BeginInvoke(() => { entered.SetResult(); release.Wait(Limit); });
        await entered.Task.WaitAsync(Limit);
        return release;
    }

    [Fact]
    public async Task CancelBeforeDispatcherEnqueueDoesNotStartAJob()
    {
        var state = Register();
        using var release = await BlockDispatcher();
        var enqueue = _service.EnqueueIfActiveAsync(AppId, state, Job());
        try { _service.Cancel(AppId); }
        finally { release.Set(); }
        Assert.Null(await enqueue.WaitAsync(Limit));
        Assert.Empty(_ui.Invoke(() => _queue.Items.ToArray()));
    }

    [Fact]
    public async Task CancelBeforeVaultApplyDoesNotWriteTheLiveFile()
    {
        string source = Path.Combine(_dir.Path, "source.lua");
        File.WriteAllText(source, "test fixture");
        Assert.NotNull(_vault.Capture(AppId, source, LuaVariantKind.Default));
        var state = Register();
        Task<bool> apply;
        Task cancel;
        lock (state.VaultGate)
        {
            apply = _service.ApplyVaultIfActiveAsync(AppId, state);
            cancel = Task.Run(() => _service.Cancel(AppId));
            Assert.True(SpinWait.SpinUntil(() => state.Cancelled, Limit));
        }
        await cancel.WaitAsync(Limit);
        Assert.False(await apply.WaitAsync(Limit));
        Assert.False(File.Exists(_live));
    }

    [Fact]
    public async Task CancelAfterEnqueueSettlesTheRegisteredItem()
    {
        var state = Register();
        var item = Assert.IsType<DownloadItem>(await _service.EnqueueIfActiveAsync(AppId, state, Job()).WaitAsync(Limit));
        _service.Cancel(AppId);
        await item.Completion.WaitAsync(Limit);
        Assert.Equal(DownloadStatus.Cancelled, item.Snapshot.Status);
    }

    [Fact]
    public async Task UiCancelDoesNotBlockAVaultNotificationMarshallingToTheDispatcher()
    {
        string source = Path.Combine(_dir.Path, "source.lua");
        File.WriteAllText(source, "test fixture");
        Assert.NotNull(_vault.Capture(AppId, source, LuaVariantKind.Default));
        var state = Register();
        var notifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _vault.VaultChanged += _ =>
        {
            notifying.TrySetResult();
            _ui.Invoke(() => { });
        };
        using var release = await BlockDispatcher();
        var apply = _service.ApplyVaultIfActiveAsync(AppId, state);
        try
        {
            await notifying.Task.WaitAsync(Limit);
            // Cancel is already on the dispatcher when the vault's synchronous notification arrives.
            var cancel = _ui.InvokeAsync(() => _service.Cancel(AppId), DispatcherPriority.Send).Task;
            release.Set();
            await cancel.WaitAsync(Limit);
            Assert.True(await apply.WaitAsync(Limit));
            Assert.True(File.Exists(_live)); // the write had already started before Cancel
        }
        finally { release.Set(); }
    }

    public void Dispose()
    {
        _ui.InvokeShutdown();
        _dir.Dispose();
    }
}
