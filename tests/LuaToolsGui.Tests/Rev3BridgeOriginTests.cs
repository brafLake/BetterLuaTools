using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class Rev3BridgeOriginTests
{
    [Theory]
    [InlineData("https://store.steampowered.com/", true)]
    [InlineData("https://store.steampowered.com/app/620/Portal_2/", true)]
    [InlineData("https://evil.example/store.steampowered.com", false)]
    [InlineData("https://evil.example/?next=store.steampowered.com", false)]
    [InlineData("https://store.steampowered.com.evil.example/", false)]
    [InlineData("data:text/html,store.steampowered.com", false)]
    [InlineData(null, false)]
    public void Only_pages_of_the_store_host_get_the_store_script(string? url, bool expected) =>
        Assert.Equal(expected, CefInjectorService.IsStoreTab(url));
}
