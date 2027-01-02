using System.IO;
using System.IO.Compression;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class AccessCodeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("accesscode-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Lua(string text) { string f = Path.Combine(_root, "42.lua"); File.WriteAllText(f, text); return f; }

    private string Zip(params (string Name, string Text)[] entries)
    {
        string f = Path.Combine(_root, "42.zip");
        using var zip = ZipFile.Open(f, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
        return f;
    }

    [Theory]
    [InlineData("addappid(42)\naddtoken(42,\"123\")", "addtoken(42,\"123\")")]
    [InlineData("  AddToken( 42 , \"123\" ) -- x", "addtoken(42,\"123\")")]
    [InlineData("-- addtoken(42,\"123\")", null)]
    [InlineData("addtoken(43,\"123\")", null)]
    [InlineData("addtoken(42,\"0\")", null)]
    [InlineData("addappid(42)", null)]
    public void OnlyTheGamesOwnActiveLineCounts(string lua, string? line) => Assert.Equal(line, AccessCode.LineIn(lua, 42));

    [Fact]
    public void AddedToALuaAndToAnArchiveWithoutTouchingTheRest()
    {
        string lua = Lua("addappid(42)");
        AccessCode.Append(lua, 42, "addtoken(42,\"9\")");
        Assert.Equal("addappid(42)\r\naddtoken(42,\"9\")\r\n", File.ReadAllText(lua));
        string zip = Zip(("7.lua", "addappid(7)"), ("42.lua", "addappid(42)"), ("43_1.manifest", "m"));
        AccessCode.Append(zip, 42, "addtoken(42,\"9\")");
        Assert.Equal("addappid(42)\r\naddtoken(42,\"9\")\r\n", AccessCode.ReadLua(zip, 42));
        Assert.Equal("addappid(7)", AccessCode.ReadLua(zip, 7));
        Assert.Null(AccessCode.ReadLua(zip, 8));
    }

    [Fact]
    public async Task FileThatCannotBeReadGoesOnToTheInstall()
    {
        string file = Lua("PK this is no archive");
        Assert.Equal(file, (await Complete(file, needed: true)).FilePath);
        Assert.True(File.Exists(file));
    }

    private static async Task<DownloadedFile> Complete(string file, bool needed)
    {
        var jobs = new ManifestJobFactory(null!, null!, new SettingsService(Path.Combine(Path.GetTempPath(), "accesscode-settings")), null!, null!, null!, null!, null!, null!, null!, null!, null!)
            { NeedsAccessCode = (_, _) => Task.FromResult(needed) };
        return await (Task<DownloadedFile>)typeof(ManifestJobFactory).GetMethod("WithAccessCodeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(jobs, [42L, new DownloadedFile(file, "42.lua") { Provider = "Ryuu's Manifest" }, CancellationToken.None])!;
    }

    [Fact]
    public async Task GameThatNeedsACodeNobodyHasIsNotAdded()
    {
        string file = Lua("addappid(42)");
        var error = await Assert.ThrowsAsync<ApiException>(() => Complete(file, needed: true));
        Assert.Equal(LuaToolsGui.Resources.Strings.Add_Err_AccessCode, error.Message);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("addappid(42)", false)]
    [InlineData("addtoken(42,\"5\")", true)]
    public async Task OtherGamesAreAddedAsTheyCame(string lua, bool needed)
    {
        string file = Lua(lua);
        Assert.Equal(file, (await Complete(file, needed)).FilePath);
        Assert.Equal(lua, File.ReadAllText(file));
    }
}
