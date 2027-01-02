using System.IO;
using System.IO.Compression;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class FixExtractionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("night-fix-").FullName;

    [Theory]
    [InlineData("deflate")]
    [InlineData("length")]
    [InlineData("cancel")]
    [InlineData("revert")]
    public void OriginalFileSurvivesFailedCancelledOrRevertedFix(string scenario)
    {
        string steam = Path.Combine(_root, "steam");
        string apps = Path.Combine(steam, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        string original = Path.Combine(game, "existing.txt");
        File.WriteAllText(original, "original content");

        string archive = Path.Combine(_root, "fix.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("existing.txt", CompressionLevel.Optimal).Open()))
            writer.Write(new string('x', 10000));

        byte[] bytes = File.ReadAllBytes(archive);
        if (scenario == "length")
        {
            // Change the uncompressed size in the central directory, keeping the data valid.
            int central = -1;
            for (int i = bytes.Length - 4; i >= 0; i--)
                if (BitConverter.ToUInt32(bytes, i) == 0x02014b50) { central = i; break; }
            Assert.True(central >= 0);
            uint size = BitConverter.ToUInt32(bytes, central + 24);
            Array.Copy(BitConverter.GetBytes(size + 1), 0, bytes, central + 24, 4);
        }
        else if (scenario == "deflate")
        {
            // Keep the directory intact but invalidate the first DEFLATE block.
            int dataOffset = 30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28);
            bytes[dataOffset] = 0x07;
        }
        File.WriteAllBytes(archive, bytes);

        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = steam };
        var library = new SteamLibraryService(new SteamService(settings));
        Assert.Equal(game, library.GetInstallDir(42));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        var apply = typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var result = (JobResult)apply.Invoke(factory,
            [new DownloadedFile(archive, "fix.zip"), 42L, "test", "TestGame", new CancellationToken(scenario == "cancel")])!;

        if (scenario == "revert")
        {
            Assert.True(result.Ok, result.Message);
            Assert.Equal(new string('x', 10000), File.ReadAllText(original));
            var reverted = factory.RevertDenuvoFix(42, "test", "TestGame");
            Assert.True(reverted.Ok, reverted.Message);
        }
        else Assert.False(result.Ok);
        Assert.Equal("original content", File.ReadAllText(original));
        Assert.Empty(Directory.EnumerateFiles(game, ".luatools-*.tmp", SearchOption.AllDirectories));
        Assert.False(File.Exists(ManifestJobFactory.GetFixRecordPath(game, "test")));
    }

    [Theory]
    [InlineData("betteronline:42", true)]
    [InlineData("test", false)]
    public void ReadOnlyNumberFileIsAppliedTwiceAndRemoved(string fixId, bool readOnly)
    {
        string apps = Path.Combine(_root, "steamapps"), game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        var apply = typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        string number = Path.Combine(game, "steam_appid.txt");
        for (int i = 0; i < 2; i++)
        {
            string archive = Path.Combine(_root, i + ".zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("steam_appid.txt");
                entry.ExternalAttributes = (int)FileAttributes.ReadOnly;
                using var w = new StreamWriter(entry.Open());
                w.Write("42");
            }
            var result = (JobResult)apply.Invoke(factory, [new DownloadedFile(archive, "fix.zip"), 42L, fixId, "TestGame", CancellationToken.None])!;
            Assert.True(result.Ok, result.Message);
            Assert.Equal(readOnly, File.GetAttributes(number).HasFlag(FileAttributes.ReadOnly));
        }
        var reverted = factory.RevertDenuvoFix(42, fixId, "TestGame");
        Assert.True(reverted.Ok, reverted.Message);
        Assert.False(File.Exists(number));
    }

    [Fact]
    public void UnfinishedPlanCannotDeleteAnUnrelatedFile()
    {
        string apps = Path.Combine(_root, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        string record = ManifestJobFactory.GetFixRecordPath(game, "test");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        File.WriteAllText(record, """{"appId":42,"fixId":"test","pendingId":"11111111111111111111111111111111","files":[{"action":"added","relativePath":"later.txt"}]}""");
        var unrelated = Path.Combine(game, "later.txt");
        File.WriteAllText(unrelated, "created after cancellation");
        var settings = new SettingsService(_root) { SteamPathOverride = _root };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        var result = factory.RevertDenuvoFix(42, "test", "TestGame");
        Assert.True(File.Exists(unrelated));
        Assert.False(result.Ok);
        Assert.True(File.Exists(record));
    }

    [Fact]
    public void LockedPlanUsesOnlyTheSettledEntriesForThisAttempt()
    {
        var path = ManifestJobFactory.GetFixRecordPath(_root, "test");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var plan = new LuaToolsGui.Models.DenuvoFixRecord
        {
            AppId = 42, FixId = "test", PendingId = Guid.NewGuid(),
            Files = [new() { RelativePath = "applied.txt" }, new() { RelativePath = "never-written.txt" }]
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(plan));
        using (var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            plan.Files.RemoveAt(1);
            ManifestJobFactory.SettleFixRecord(path, plan);
        }
        var settled = ManifestJobFactory.ReadFixRecord(path);
        Assert.Equal("applied.txt", Assert.Single(settled!.Files).RelativePath);
        plan.PendingId = Guid.NewGuid();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(plan));
        Assert.Null(ManifestJobFactory.ReadFixRecord(path));
    }

    [Fact]
    public void FixInterruptedByTheAppClosingCanStillBeReverted()
    {
        string apps = Path.Combine(_root, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        string original = Path.Combine(game, "existing.txt");
        File.WriteAllText(original, "original content");
        string archive = Path.Combine(_root, "fix.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("existing.txt").Open())) writer.Write("patched");
            using (var writer = new StreamWriter(zip.CreateEntry("new.txt").Open())) writer.Write("added");
        }
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        factory.BeforeSettle = () => throw new InvalidOperationException("process died");
        typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(factory, [new DownloadedFile(archive, "fix.zip"), 42L, "test", "TestGame", CancellationToken.None]);
        Assert.Equal("patched", File.ReadAllText(original));

        var reverted = factory.RevertDenuvoFix(42, "test", "TestGame");

        Assert.True(reverted.Ok, reverted.Message);
        Assert.Equal("original content", File.ReadAllText(original));
        Assert.False(File.Exists(Path.Combine(game, "new.txt")));
        Assert.False(File.Exists(ManifestJobFactory.GetFixRecordPath(game, "test")));
    }

    /// <summary>A first attempt that stops half way: existing.txt and new.txt land, blocked.txt cannot.</summary>
    private (ManifestJobFactory Factory, string Game, Func<CancellationToken, JobResult> Apply) PartlyApplied()
    {
        string apps = Path.Combine(_root, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(Path.Combine(game, "blocked.txt"));
        File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        File.WriteAllText(Path.Combine(game, "existing.txt"), "original content");
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        var method = typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int attempt = 0;
        Func<CancellationToken, JobResult> apply = ct =>
        {
            string archive = Path.Combine(_root, $"fix{++attempt}.zip"); // the apply consumes its download
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                foreach (var name in new[] { "existing.txt", "new.txt", "blocked.txt" })
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("patched");
            return (JobResult)method.Invoke(factory, [new DownloadedFile(archive, "fix.zip"), 42L, "test", "TestGame", ct])!;
        };
        Assert.False(apply(CancellationToken.None).Ok);
        return (factory, game, apply);
    }

    private static void AssertClean(ManifestJobFactory factory, string game)
    {
        var reverted = factory.RevertDenuvoFix(42, "test", "TestGame");
        Assert.True(reverted.Ok, reverted.Message);
        Assert.Equal("original content", File.ReadAllText(Path.Combine(game, "existing.txt")));
        Assert.False(File.Exists(Path.Combine(game, "new.txt")));
    }

    [Fact]
    public void RetriedFixStillRemovesTheFilesItAdded()
    {
        var (factory, game, apply) = PartlyApplied();
        Directory.Delete(Path.Combine(game, "blocked.txt"));
        Assert.True(apply(CancellationToken.None).Ok);
        AssertClean(factory, game);
        Assert.False(File.Exists(Path.Combine(game, "blocked.txt")));
    }

    [Fact]
    public void CancelledRetryKeepsTheOriginalsOfTheFirstAttempt()
    {
        var (factory, game, apply) = PartlyApplied();
        Assert.False(apply(new CancellationToken(true)).Ok);
        AssertClean(factory, game);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
