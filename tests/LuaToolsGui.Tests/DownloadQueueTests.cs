using System.IO;
using System.Windows.Threading;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>The queue on a dispatcher of its own, as in the app.</summary>
public sealed class DownloadQueueTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dispatcher _ui;
    private readonly CacheService _cache;
    private readonly DownloadQueue _queue;

    public DownloadQueueTests()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ui = ready.Task.Result;
        _cache = new CacheService(_dir.Path);
        _queue = _ui.Invoke(() => new DownloadQueue(_cache, NullLogger<DownloadQueue>.Instance));
        _ui.Invoke(() => _queue.StartAsync(default)).Wait();
    }

    public void Dispose()
    {
        _ui.InvokeShutdown();
        _dir.Dispose();
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static DownloadJob Job(string key,
        Func<DownloadItem, IProgress<DownloadProgress>, CancellationToken, Task<DownloadedFile>> download,
        Func<DownloadedFile, DownloadItem, CancellationToken, Task<JobResult>>? install = null,
        DownloadKind kind = DownloadKind.Manifest) =>
        new(kind, key, 220, "Half-Life 2", "test", null, download,
            install ?? ((_, _, _) => Task.FromResult(new JobResult(true, "done"))));

    private static Task<DownloadedFile> File(string name = "x") =>
        Task.FromResult(new DownloadedFile(Path.Combine(Path.GetTempPath(), "btl-none-" + name), name));

    [Fact]
    public async Task TheHistoryRecordsTheWholeSizeEvenIfTheLastReadingWasLate()
    {
        var item = _queue.Enqueue(Job("a", (_, progress, _) =>
        {
            progress.Report(new DownloadProgress(10, 1000));
            progress.Report(new DownloadProgress(400, 1000)); // throttled away, and then the download ends
            return File();
        }));
        await item.Completion.WaitAsync(Limit);
        Assert.Equal(400, _ui.Invoke(() => _queue.History[0].Record.Bytes));
    }

    [Fact]
    public async Task ClosingWaitsForAnInstallToStopAndRecordsIt()
    {
        var installing = new TaskCompletionSource();
        bool wroteRecord = false;
        var item = _queue.Enqueue(Job("a", (_, _, _) => File(), async (_, _, ct) =>
        {
            installing.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            await Task.Delay(300, CancellationToken.None); // finishing the file it was on
            wroteRecord = true;
            return new JobResult(false, null);
        }));
        await installing.Task.WaitAsync(Limit);

        await _queue.StopAsync(default).WaitAsync(Limit);

        Assert.True(wroteRecord);
        Assert.Equal(DownloadStatus.Cancelled, item.Snapshot.Status);
        var saved = Assert.Single(new CacheService(_dir.Path).GetDownloadHistory());
        Assert.Equal("Cancelled", saved.Status);
        Assert.Equal(LuaToolsGui.Resources.Strings.Downloads_Err_Interrupted, saved.Message);
    }

    [Fact]
    public async Task CancellingAPausedDownloadWaitsForItToLetGo()
    {
        var started = new TaskCompletionSource();
        bool released = false;
        var item = _queue.Enqueue(Job("depot:1", async (_, _, ct) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { await Task.Delay(300, CancellationToken.None); released = true; }
            return await File();
        }, kind: DownloadKind.Depot));
        await started.Task.WaitAsync(Limit);

        _queue.Pause(item);
        _queue.Cancel(item);
        await item.Completion.WaitAsync(Limit);

        Assert.True(released);
        Assert.Equal(DownloadStatus.Cancelled, item.Snapshot.Status);
    }

    [Fact]
    public async Task RetryDoesNotMixItselfIntoADownloadAlreadyRunning()
    {
        var failed = _queue.Enqueue(Job("depot:1", (_, _, _) => throw new DownloadAbortedException("no"), kind: DownloadKind.Depot));
        await failed.Completion.WaitAsync(Limit);
        _ui.Invoke(() => { failed.CompletedDepots.Add(111); failed.CreatedFiles.Add("old.bin"); });

        var running = _queue.Enqueue(Job("depot:1", async (_, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return await File(); }, kind: DownloadKind.Depot));
        Assert.Same(running, _queue.Retry(failed));
        _ui.Invoke(() =>
        {
            Assert.Empty(running.CompletedDepots);
            Assert.Empty(running.CreatedFiles);
            Assert.Contains(failed, _queue.Items); // still there to retry later
        });

        _queue.Cancel(running);
        await running.Completion.WaitAsync(Limit);
        var fresh = _queue.Retry(failed);
        Assert.NotSame(running, fresh);
        _ui.Invoke(() => Assert.Contains(111L, fresh.CompletedDepots));
    }
}
