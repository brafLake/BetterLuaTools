using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class CefScriptReloadTests
{
    [Fact]
    public async Task Missing_script_on_startup_checks_for_and_removes_an_old_instance()
    {
        var expressions = new List<string>();
        var injections = new List<string>();
        await CefInjectorService.KeepBpmScriptAsync("", "", expression =>
        {
            expressions.Add(expression);
            return Task.FromResult("false");
        }, script =>
        {
            injections.Add(script);
            return Task.CompletedTask;
        });
        Assert.Equal(CefInjectorService.AliveCheck("none"), Assert.Single(expressions));
        Assert.Empty(injections);
    }

    [Fact]
    public async Task Unknown_script_state_does_not_check_the_page()
    {
        var calls = 0;
        await CefInjectorService.KeepBpmScriptAsync(null, "", _ =>
        {
            calls++;
            return Task.FromResult("false");
        }, _ => throw new InvalidOperationException());
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("false", true)]
    [InlineData("true", false)]
    [InlineData("", false)]
    public async Task Only_a_clear_false_injects_the_current_script(string result, bool expectedInjection)
    {
        var injections = new List<string>();
        await CefInjectorService.KeepBpmScriptAsync("abc", "script", expression =>
        {
            Assert.Equal(CefInjectorService.AliveCheck("abc"), expression);
            return Task.FromResult(result);
        }, script =>
        {
            injections.Add(script);
            return Task.CompletedTask;
        });
        if (expectedInjection) Assert.Equal("script", Assert.Single(injections));
        else Assert.Empty(injections);
    }
}
