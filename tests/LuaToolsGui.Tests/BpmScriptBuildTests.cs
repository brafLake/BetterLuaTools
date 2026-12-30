using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>What the injector asks the Steam window, answered by a real JavaScript engine (node). Without
/// node on the machine there is nothing to run them on and they pass empty.</summary>
public class BpmScriptBuildTests
{
    // A stand-in for luatools-bpm.js with the same outside: it does nothing when another one is alive.
    private const string Script = """
        (function(){ if (window.__LuaToolsBpmReady === true) return;
          var s = { modal: null, addFlow: null, fixFlow: null, revertFlow: null, rowEl: null };
          window.__LuaToolsBpm = { state: s, destroy: function(){ log.push('destroyed ' + (s.rowEl ? 'with ' + s.rowEl.id : 'clean')); window.__LuaToolsBpmReady = false; } };
          window.__LuaToolsBpmReady = true; log.push('started'); })();
        """;

    private static string? Run(string js)
    {
        try
        {
            var psi = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            p.StandardInput.Write("var window = globalThis, log = [];\n" + js + "\nconsole.log(log.join(','));");
            p.StandardInput.Close();
            string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, error);
            return output.Trim();
        }
        catch (Win32Exception) { return null; }
    }

    private static string Ask(string build) => $"log.push({CefInjectorService.AliveCheck(build)});\n";
    private static string Inject(string build) => CefInjectorService.WithBuildMark(Script, build) + "\n";

    private static void Expect(string expected, string js)
    {
        if (Run(js) is { } actual) Assert.Equal(expected, actual);
    }

    [Fact]
    public void AnEmptyWindowGetsTheScriptOnce() =>
        Expect("false,started,true", Ask("A") + Inject("A") + Ask("A"));

    [Fact]
    public void AnUpdateReplacesTheOldScript() =>
        Expect("started,destroyed clean,false,started,true", Inject("A") + Ask("B") + Inject("B") + Ask("B"));

    [Theory]
    [InlineData("modal={}")]
    [InlineData("revertFlow={}")]
    [InlineData("addFlow={finished:false}")]
    [InlineData("fixFlow={done:false}")]
    public void AnOpenDialogOrJobIsWaitedFor(string busy) =>
        Expect("started,true,destroyed clean,false", Inject("A") + $"__LuaToolsBpm.state.{busy};\n" + Ask("B") +
            "__LuaToolsBpm.state = Object.assign(__LuaToolsBpm.state, {modal:null,revertFlow:null,addFlow:null,fixFlow:null});\n" + Ask("B"));

    [Fact]
    public void AScriptThatDidNotStartIsNotMarkedAsTheNewBuild() =>
        Expect("started,destroyed clean,false", Inject("A") + Inject("B") + Ask("B"));

    [Fact]
    public void AnOlderVersionIsNotLetNearSteamsOwnBar() =>
        Expect("started,destroyed clean,false", Script + "\n__LuaToolsBpm.state.rowEl = { id: '' };\n" + Ask("B"));

    [Fact]
    public void ARemovedScriptIsTakenOut() =>
        Expect("started,destroyed clean,false,false", Inject("A") + Ask("none") + Ask("none"));
}
