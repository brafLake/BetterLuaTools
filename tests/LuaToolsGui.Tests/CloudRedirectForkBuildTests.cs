using System.IO;
using System.Text;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>
/// The startup CloudRedirect migration replaces only non-fork builds, so this check decides whether a
/// user's cloud_redirect.dll is overwritten. Fork builds embed their releases URL as UTF-16 (it is passed
/// to WinHttp); upstream builds embed upstream's.
/// </summary>
public class CloudRedirectForkBuildTests
{
    private static byte[] DllWith(string updateUrl) =>
        [.. Encoding.ASCII.GetBytes("MZ\0\0padding"), .. Encoding.Unicode.GetBytes(updateUrl), 0, 0];

    [Fact]
    public void ForkBuild_IsRecognised() =>
        Assert.True(UnlockerService.IsForkBuild(DllWith($"/repos/{AppConfig.CloudRedirectRepo}/releases")));

    [Theory]
    [InlineData("/repos/crghofficial/cloudredirect/releases")]
    [InlineData("/repos/Selectively11/CloudRedirect/releases")]
    public void UpstreamBuild_IsNotAForkBuild(string url) =>
        Assert.False(UnlockerService.IsForkBuild(DllWith(url)));

    [Theory]
    [InlineData("/repos/crghofficial/cloudredirect/releases/latest", true)]
    [InlineData("/repos/Selectively11/CloudRedirect/releases", true)]
    [InlineData("", true)] // from before it could update itself
    [InlineData("/repos/madoiscool/CloudRedirect/releases", false)]
    [InlineData("/repos/Vigno04/CloudRedirect/releases/latest", false)]
    [InlineData("/repos/huanyuejue/CloudRedirect/releases?per_page=10", false)]
    public async Task OnlyARetiredBuildThatIsTurnedOnIsReplaced(string url, bool retired)
    {
        Assert.Equal(retired, UnlockerService.IsRetiredBuild(DllWith(url)));
        Assert.Equal(retired, UnlockerService.IsRetiredBuild([1, .. DllWith(url)])); // odd offset
        using var steam = new TempDir();
        Assert.False(await UnlockerService.NeedsCloudRedirectMigrationAsync(steam.Path));
        File.WriteAllBytes(steam.File("cloud_redirect.dll"), DllWith(url));
        Assert.False(await UnlockerService.NeedsCloudRedirectMigrationAsync(steam.Path));
        File.WriteAllText(steam.File("opensteamtool.toml"), "[cloud]\nenabled = false\n");
        Assert.False(await UnlockerService.NeedsCloudRedirectMigrationAsync(steam.Path));
        File.WriteAllText(steam.File("opensteamtool.toml"), "[cloud]\nenabled = true\n");
        Assert.Equal(retired, await UnlockerService.NeedsCloudRedirectMigrationAsync(steam.Path));
    }

    [Fact]
    public void Utf8CopyOfTheUrl_DoesNotCount() =>
        // The updater's URL is a wide string; an incidental narrow copy elsewhere must not match.
        Assert.False(UnlockerService.IsForkBuild(
            [.. Encoding.UTF8.GetBytes($"/repos/{AppConfig.CloudRedirectRepo}/releases")]));
}
