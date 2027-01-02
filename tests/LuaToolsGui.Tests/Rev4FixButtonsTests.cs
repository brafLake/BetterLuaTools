using System.IO;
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

    [Fact]
    public void TheAddPageButtonComesBackWhenItsDownloadEnds()
    {
        var row = new SourceRowViewModel(null!, "source", "available");
        var item = Item();
        row.QueueItem = item;
        Assert.False(row.CanDownload);
        var told = new List<string?>();
        row.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        item.Status = DownloadStatus.Cancelled;

        Assert.Contains(nameof(SourceRowViewModel.CanDownload), told);
        Assert.True(row.CanDownload);
    }

    [Fact]
    public void AHalfAppliedFixOffersItsRevertRightAway()
    {
        string game = Directory.CreateTempSubdirectory("btl-rev4-button-").FullName;
        try
        {
            var fix = new FixItemVm(new DenuvoFix { Id = "test", HasFix = true }) { GameInstalled = true, InstallDir = game };
            var item = Item();
            fix.FixItem = item;
            // What a partial apply leaves: a failed item and the revert record.
            string record = ManifestJobFactory.GetFixRecordPath(game, "test");
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
            File.WriteAllText(record, "{}");

            item.Status = DownloadStatus.Failed;

            Assert.True(fix.IsApplied);
        }
        finally { Directory.Delete(game, recursive: true); }
    }
}
