using System.Globalization;
using System.IO;
using System.IO.Compression;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class BrokenManifestAndDateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-manifest-").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // half a manifest already left by an older version
    public void AddingAgainRepairsAManifestFromADamagedDownload(bool alreadyBroken)
    {
        string steam = Path.Combine(_root, "steam");
        Directory.CreateDirectory(steam);
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = steam };
        var installer = new LuaInstaller(new SteamService(settings), settings, null!, null!);
        string good = Path.Combine(_root, "good.zip");
        using (var zip = ZipFile.Open(good, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("43_123.manifest", CompressionLevel.Optimal).Open()))
            writer.Write(new string('m', 10000));
        byte[] bytes = File.ReadAllBytes(good);
        bytes[30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28)] = 0x07;
        string bad = Path.Combine(_root, "bad.zip");
        File.WriteAllBytes(bad, bytes);
        string manifest = Path.Combine(steam, "depotcache", "43_123.manifest");

        Assert.True(installer.InstallZip(bad, 42).AnyFailed);
        if (alreadyBroken) File.WriteAllText(manifest, "half");

        Assert.False(installer.InstallZip(good, 42).AnyFailed);
        Assert.Equal(10000, new FileInfo(manifest).Length);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(manifest)!, "*.tmp"));
    }

    [Theory]
    [InlineData("th-TH")]
    [InlineData("fi-FI")]
    public void TheUsageDateDoesNotFollowTheInterfaceLanguage(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            Assert.Equal("2026-12-26T00:00:00Z",
                LuaToolsApiClient.StartOfDayUtc(new DateTime(2026, 12, 26, 9, 30, 0, DateTimeKind.Utc)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
