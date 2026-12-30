using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using LuaToolsGui.Services;
using LuaToolsGui.Services.AppInfo;
using LuaToolsGui.Services.GameData;
using LuaToolsGui.ViewModels;
using SAM.Game;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Rev6SteamFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rev6").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_launch_value_Steam_stored_as_a_number_can_still_be_written()
    {
        var config = new VdfTable();
        config.Items.Add(new VdfProperty("ownsdlc", VdfType.Int32, 1234));
        config.Items.Add(new VdfProperty("osarch", VdfType.Int32, 64));
        var table = new VdfTable();
        table.Items.Add(VdfProperty.Text("executable", "a.exe"));
        table.Items.Add(VdfProperty.Table("config", config));

        var option = LaunchOption.FromTable("0", table);
        option.OsArch = "32";
        var written = option.ToTable(table);

        using var stream = new MemoryStream();
        BinaryVdf.Write(stream, written, _ => 0, indexedKeys: false);
        var after = written.GetTable("config")!;
        Assert.Equal(VdfType.Int32, after.Find("ownsdlc")!.Type);
        Assert.Equal("32", after.GetText("osarch"));
    }

    [Fact]
    public void Saving_playtime_keeps_bytes_that_are_not_UTF8()
    {
        string config = Path.Combine(_dir, "userdata", "1", "config");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(_dir, "config"));
        File.WriteAllText(Path.Combine(_dir, "config", "loginusers.vdf"),
            "\"users\" { \"76561197960265729\" { \"MostRecent\" \"1\" } }");
        const string head = "\"UserLocalConfigStore\" { \"friends\" { \"name\" \"";
        const string tail = "\" } \"Software\" { \"Valve\" { \"Steam\" { \"apps\" { \"10\" { \"Playtime\" \"5\" } } } } } }";
        byte[] Make(string minutes) => [.. Encoding.ASCII.GetBytes(head), 0xC3, 0xFF, .. Encoding.ASCII.GetBytes(tail.Replace("\"5\"", $"\"{minutes}\""))];
        string file = Path.Combine(config, "localconfig.vdf");
        File.WriteAllBytes(file, Make("5"));

        Assert.Null(new PlaytimeService(() => _dir, () => false).SetMinutes(10, 90));

        Assert.Equal(Make("90"), File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData(false, "3000000000")]
    [InlineData(false, "-3000000000")]
    [InlineData(true, "1e39")]
    [InlineData(true, "NaN")]
    public void A_stat_value_Steam_cannot_hold_is_refused(bool isFloat, string typed)
    {
        var row = new StatRowViewModel(new StatInfo(1, "s", "s", isFloat, 1, false, false));
        row.Text = typed;
        Assert.False(row.IsValid);
    }

    [Fact]
    public void A_stats_file_with_an_unreadable_section_is_refused()
    {
        // cache { <unknown type 9> "x" } : the rest of the file still ends like a valid one.
        byte[] bytes = [0, .. "cache\0"u8, 9, .. "x\0"u8, 8];
        string path = Path.Combine(_dir, "UserGameStats_1_10.bin");
        File.WriteAllBytes(path, bytes);

        Assert.Null(KeyValue.LoadAsBinary(path));
    }

    [Fact]
    public void A_quote_in_a_game_name_does_not_cut_it()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "steamapps", "common", "g"));
        File.WriteAllText(Path.Combine(_dir, "steamapps", "appmanifest_10.acf"),
            "\"AppState\" { \"appid\" \"10\" \"name\" \"The \\\"Best\\\" Game\" \"installdir\" \"g\" }");
        var settings = new SettingsService(_dir) { SteamPathOverride = _dir };
        var library = new SteamLibraryService(new SteamService(settings));

        Assert.Equal("The \"Best\" Game", library.GetInstalledName(10));
    }

    private sealed class Gated(TaskCompletionSource both) : HttpMessageHandler
    {
        private int _calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 6) both.SetResult();
            await both.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4_000_000]) };
        }
    }

    [Fact]
    public async Task Rows_sharing_an_icon_all_get_it()
    {
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new AchievementIconCache(_dir, new HttpClient(new Gated(all)));

        var paths = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => cache.GetAsync("https://host/apps/10/abc.jpg"))));

        Assert.All(paths, Assert.NotNull);
    }
}
