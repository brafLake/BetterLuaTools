using System.IO;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class FixLanguageTests : IDisposable
{
    private const string Ini = "[Main]\r\nRealAppId=620\r\nLanguage=english\r\nInstallDir=\\\r\n\r\n[Hashes]\r\n1337=\u00e9\r\nLanguage=other\r\n";
    private readonly string _dir = Directory.CreateTempSubdirectory("btl-lang-").FullName;
    private string IniPath => Path.Combine(_dir, "bin", "OnlineFix.ini");
    private string RecordPath => Path.Combine(_dir, ".luatools-fix", "fix.json");

    private void Apply(string ini = Ini)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IniPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        File.WriteAllBytes(IniPath, System.Text.Encoding.Latin1.GetBytes(ini));
        ManifestJobFactory.WriteFixRecord(RecordPath, new DenuvoFixRecord { AppId = 620, FixId = "fix",
            Files = [new() { RelativePath = "bin/OnlineFix.ini", Action = "added", HashAfter = FileHash.Sha256(IniPath) }] });
    }

    private Task<bool> Sync(string steam, bool fresh = false, string[]? has = null) =>
        FixLanguage.SyncAsync(_dir, RecordPath, steam, fresh, _ => Task.FromResult<IReadOnlyCollection<string>?>(has ?? ["english", "brazilian", "french"]));

    private string Text => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(IniPath));

    [Fact]
    public async Task OnlyTheLanguageOfTheFixChanges()
    {
        Apply();
        Assert.True(await Sync("brazilian"));
        Assert.Equal(Ini.Replace("=english", "=brazilian"), Text);
        var record = ManifestJobFactory.ReadFixRecord(RecordPath)!;
        Assert.Equal("brazilian", record.Language);
        Assert.True(FileHash.Matches(IniPath, record.Files[0].HashAfter)); // so it can still be reverted
        Assert.False(await Sync("brazilian"));
    }

    [Fact]
    public async Task ItFollowsSteamAfterwards()
    {
        Apply();
        await Sync("brazilian");
        Assert.True(await Sync("french"));
        Assert.Equal("french", FixLanguage.In(Text));
        Assert.True(await Sync("english"));
        Assert.Equal("english", FixLanguage.In(Text));
    }

    [Fact]
    public async Task ALanguageThePersonWroteStays()
    {
        Apply(Ini.Replace("=english", "=french")); // before we ever looked
        Assert.False(await Sync("brazilian"));
        Apply();
        await Sync("brazilian");
        File.WriteAllText(IniPath, Text.Replace("=brazilian", "=english")); // and after
        Assert.False(await Sync("brazilian"));
        Assert.Equal("english", FixLanguage.In(Text));
    }

    [Fact]
    public async Task AFreshFixFollowsSteamWhateverItCameWith()
    {
        Apply(Ini.Replace("=english", "=russian"));
        Assert.True(await Sync("brazilian", fresh: true));
        Assert.Equal("brazilian", FixLanguage.In(Text));
    }

    [Fact]
    public async Task ALanguageTheGameLacksIsNotWritten()
    {
        Apply();
        Assert.False(await Sync("brazilian", has: ["english"]));
        Assert.False(await FixLanguage.SyncAsync(_dir, RecordPath, "brazilian", true, _ => Task.FromResult<IReadOnlyCollection<string>?>(null)));
        Assert.Equal(Ini, Text);
    }

    [Theory]
    [InlineData("[Main]\n#Language=english\n[Misc]\nLanguage=english\n")]
    [InlineData("[Misc]\nLanguage=english\n")]
    [InlineData("fixed")]
    public async Task AFixThatDoesNotDecideTheLanguageIsLeftAlone(string ini)
    {
        Apply(ini);
        Assert.False(await Sync("brazilian", fresh: true));
        Assert.Equal(ini, Text);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
