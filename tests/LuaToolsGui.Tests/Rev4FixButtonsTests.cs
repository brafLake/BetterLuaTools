using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Rev4FixButtonsTests
{
    private static DownloadItem Item() => new(new DownloadJob(DownloadKind.DenuvoFix, "denuvo:42:test:fix", 42,
        "TestGame", "test", null, (_, _, _) => null!, (_, _, _) => null!));

    [Fact]
    public void TheButtonComesBackWhenItsDownloadFails()
    {
        var fix = new FixItemVm(new DenuvoFix { Id = "test", HasFix = true }) { GameInstalled = true };
        var item = Item();
        fix.FixItem = item;
        Assert.False(fix.CanDownloadFix);
        var told = new List<string?>();
        fix.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        item.Status = DownloadStatus.Failed;

        Assert.Contains(nameof(FixItemVm.CanDownloadFix), told);
        Assert.True(fix.CanDownloadFix);
    }
}
