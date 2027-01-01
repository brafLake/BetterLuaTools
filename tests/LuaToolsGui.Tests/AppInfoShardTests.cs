using System.IO;
using System.Security.Cryptography;
using System.Text;
using LuaToolsGui.Services.AppInfo;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Launch options on a Steam that keeps its app info in appcache\appinfo\appinfo_XX.vdf.</summary>
public sealed class AppInfoShardTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-shard-").FullName;
    private string Folder => Path.Combine(_root, "appinfo");
    private readonly LaunchOptionsService _service;

    public AppInfoShardTests()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "appinfo_0a.vdf"), Shard((10, "a.exe"), (20, "b.exe")));
        File.WriteAllBytes(Path.Combine(Folder, "appinfo_0b.vdf"), Shard((30, "c.exe")));
        File.WriteAllBytes(Path.Combine(Folder, "appinfo_0c.vdf"), [1, 2, 3]); // a broken one hides nothing
        _service = new LaunchOptionsService(() => Path.Combine(_root, "appinfo.vdf"), () => false, () => { }, () => { },
            new LaunchModStore(Path.Combine(_root, "mods.json")), null);
    }

    private static byte[] Shard(params (int Id, string Exe)[] apps)
    {
        string[] keys = ["appinfo", "appid", "config", "launch", "0", "executable", "installdir"];
        using MemoryStream index = new(), data = new(), table = new();
        foreach (var (id, exe) in apps)
        {
            VdfTable entry = new(), launch = new(), config = new(), info = new(), root = new();
            entry.SetText("executable", exe);
            launch.Items.Add(VdfProperty.Table("0", entry));
            config.SetText("installdir", "Game " + id);
            config.Items.Add(VdfProperty.Table("launch", launch));
            info.Items.Add(new VdfProperty("appid", VdfType.Int32, id));
            info.Items.Add(VdfProperty.Table("config", config));
            root.Items.Add(VdfProperty.Table("appinfo", info));
            using var blob = new MemoryStream();
            BinaryVdf.Write(blob, root, k => (uint)Array.IndexOf(keys, k), true);
            byte[] meta = new byte[id == 20 ? 68 : 64]; // seen in both lengths
            BitConverter.GetBytes(1000 + id).CopyTo(meta, 0);
            foreach (int n in new[] { id, (int)data.Length, 20 + (int)blob.Length, meta.Length }) BinaryVdf.WriteInt32(index, n);
            index.Write(meta);
            data.Write(SHA1.HashData(blob.ToArray()));
            data.Write(blob.ToArray());
        }
        foreach (string k in keys) BinaryVdf.WriteCString(table, Encoding.UTF8.GetBytes(k));
        byte[] body = [.. index.ToArray(), .. table.ToArray()];
        using var file = new MemoryStream();
        foreach (uint n in new[] { AppInfoShard.Magic, 1u, 10u, 256u, (uint)apps.Length, (uint)index.Length, (uint)keys.Length, (uint)table.Length, (uint)data.Length, AppInfoShard.Crc(body) })
            BinaryVdf.WriteUInt32(file, n);
        BinaryVdf.WriteUInt32(file, AppInfoShard.Crc(file.ToArray()));
        return [.. file.ToArray(), .. body, .. data.ToArray()];
    }

    [Fact]
    public void TheChecksumIsTheUsualCrc32() => Assert.Equal(0xCBF43926, AppInfoShard.Crc("123456789"u8));

    [Fact]
    public void NothingEditedIsTheSameFile()
    {
        byte[] file = Shard((10, "a.exe"), (20, "b.exe"));
        Assert.Equal(file, new AppInfoShard(file).With(new Dictionary<int, VdfTable>()));
    }

    [Fact]
    public void AFormatSteamChangedIsSaidAndNotTakenForAMissingGame()
    {
        string dir = Directory.CreateTempSubdirectory("btl-shard-").FullName;
        try
        {
            string good = Path.Combine(dir, "a.vdf"), odd = Path.Combine(dir, "b.vdf");
            File.WriteAllBytes(good, Shard((10, "game.exe")));
            byte[] other = Shard((20, "game.exe"));
            other[0]++; // the next version
            File.WriteAllBytes(odd, other);

            Assert.Throws<AppInfoFormatException>(() => AppInfoShard.Find([odd], [20]));
            Assert.Empty(AppInfoShard.Find([good, odd], [20])); // one broken piece says nothing about the rest
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ADamagedFileIsRefused()
    {
        byte[] file = Shard((10, "a.exe"));
        foreach (int at in new[] { 0, 16, 40, 60 })
        {
            byte[] bad = [.. file];
            bad[at] ^= 1;
            Assert.Throws<AppInfoFormatException>(() => new AppInfoShard(bad));
        }
        Assert.Throws<AppInfoFormatException>(() => new AppInfoShard(file[..^1]));
    }

    [Fact]
    public void AnEditIsAppliedNoticedWhenLostAndRestored()
    {
        Assert.True(_service.IsAvailable);
        Assert.Null(_service.Read(99));
        var state = _service.Read(20)!;
        Assert.Equal((1020u, "Game 20", "b.exe"), (state.ChangeNumber, state.InstallDir, state.Current[0].Executable));

        string file = Path.Combine(Folder, "appinfo_0a.vdf"), other = Path.Combine(Folder, "appinfo_0b.vdf");
        byte[] before = File.ReadAllBytes(file), untouched = File.ReadAllBytes(other);
        var desired = state.Current.Select(o => o.Clone()).ToList();
        desired[0].Executable = "novo.exe";
        desired[0].Arguments = "-windowed"; // a key this file did not have
        _service.Stage(20, state.ChangeNumber, state.Current, desired);
        Assert.Equal([20], _service.FindDrifted());
        Assert.True(_service.Reapply([20]).Ok);

        var after = _service.Read(20)!;
        Assert.Equal(("novo.exe", "-windowed", true), (after.Current[0].Executable, after.Current[0].Arguments, after.IsModded));
        Assert.Equal("a.exe", _service.Read(10)!.Current[0].Executable);
        Assert.Equal(untouched, File.ReadAllBytes(other));
        Assert.Empty(_service.FindDrifted());

        File.WriteAllBytes(file, before); // Steam fetched it again
        Assert.Equal([20], _service.FindDrifted());
        Assert.True(_service.Reapply([20]).Ok);
        Assert.True(_service.RestoreAll().Ok);
        Assert.Equal("b.exe", _service.Read(20)!.Current[0].Executable);
        Assert.DoesNotContain(Directory.GetFiles(Folder), f => f.EndsWith(".tmp"));
    }

    [Fact]
    public void HiddenDetailsStayWithTheirOptionThroughEditsAndTheReturn()
    {
        // Steam numbers with gaps (Portal 2: 0, 2, 3).
        string file = Path.Combine(Folder, "appinfo_0b.vdf");
        var shard = new AppInfoShard(File.ReadAllBytes(file));
        var root = shard.ReadApp(30);
        var launch = root.GetTable("appinfo")!.GetTable("config")!.GetTable("launch")!;
        launch.Items.Clear();
        foreach (string n in new[] { "0", "2", "3" })
        {
            var e = new VdfTable();
            e.SetText("executable", n + ".exe");
            e.SetText("hidden", "of " + n);
            launch.Items.Add(VdfProperty.Table(n, e));
        }
        root.GetTable("appinfo")!.GetTable("config")!.SetText("after", "launch");
        File.WriteAllBytes(file, shard.With(new Dictionary<int, VdfTable> { [30] = root }));
        byte[] original = Blob(file);

        for (int round = 0; round < 2; round++) // the second edit starts from the first, as the editor does
        {
            var state = _service.Read(30)!;
            var desired = (_service.Store.Get(30)?.Desired ?? state.Current).Select(o => o.Clone()).Reverse().ToList();
            desired.Insert(0, new LaunchOption { Executable = $"new{round}.exe" });
            LaunchOption.Renumber(desired);
            _service.Stage(30, state.ChangeNumber, state.Current, desired);
            Assert.True(_service.Reapply([30]).Ok);
            foreach (var e in new AppInfoShard(File.ReadAllBytes(file)).ReadApp(30).GetTable("appinfo")!.GetTable("config")!.GetTable("launch")!.Items)
            {
                string exe = e.AsTable()!.GetText("executable")!;
                Assert.Equal(exe.StartsWith("new") ? null : "of " + exe[..1], e.AsTable()!.GetText("hidden"));
            }
        }

        Assert.True(_service.RestoreAll().Ok);
        Assert.Equal(original, Blob(file));

        static byte[] Blob(string path)
        {
            using var s = new MemoryStream();
            BinaryVdf.Write(s, new AppInfoShard(File.ReadAllBytes(path)).ReadApp(30), _ => 0, indexedKeys: false);
            return s.ToArray();
        }
    }

    [Fact]
    public void AGameUpdatedSinceTheEditIsNotSentBackToItsOldVersion()
    {
        var state = _service.Read(30)!;
        _service.Stage(30, state.ChangeNumber, state.Current, [new LaunchOption { Executable = "mine.exe" }]);
        Assert.True(_service.Reapply([30]).Ok);
        byte[] updated = Shard((30, "updated.exe"));
        BitConverter.GetBytes(5000).CopyTo(updated, 60); // change number
        int body = 44 + BitConverter.ToInt32(updated, 20) + BitConverter.ToInt32(updated, 28);
        BitConverter.GetBytes(AppInfoShard.Crc(updated.AsSpan(44, body - 44))).CopyTo(updated, 36);
        BitConverter.GetBytes(AppInfoShard.Crc(updated.AsSpan(0, 40))).CopyTo(updated, 40);
        File.WriteAllBytes(Path.Combine(Folder, "appinfo_0b.vdf"), updated);

        Assert.True(_service.RestoreAll().Ok);
        Assert.Equal("updated.exe", _service.Read(30)!.Current[0].Executable);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
