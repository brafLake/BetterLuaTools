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
}
