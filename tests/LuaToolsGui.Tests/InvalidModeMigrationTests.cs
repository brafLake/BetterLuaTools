using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class InvalidModeMigrationTests
{
    [Theory]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("Bst, Custom")]
    [InlineData("Bst, Bst")]
    public void NonNameValues_AreClearedAndRequireOnboarding(string stored)
    {
        var (mode, reset) = ModeMigration.Migrate(stored);

        Assert.Null(mode);
        Assert.True(reset);
    }
}
