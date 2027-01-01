using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Someone who already had a DLL configuration keeps it, and the file stays valid.</summary>
public class LuaPathRegistrationTests
{
    [Theory]
    [InlineData("[lua]\npaths = [\"C:/mine\"]\n", "[lua]\npaths = [\"config/stplug-in\", \"C:/mine\"]\n")]
    [InlineData("[lua]\npaths = []\n", "[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("[lua]\npaths = [\"C:/mine\", ]\n", "[lua]\npaths = [\"config/stplug-in\", \"C:/mine\", ]\n")]
    [InlineData("[lua]\npaths = [\n  \"C:/mine\", # [old]\n]\n", "[lua]\npaths = [\"config/stplug-in\", \n  \"C:/mine\", # [old]\n]\n")]
    [InlineData("[lua]\npaths = [\n]\n", "[lua]\npaths = [\"config/stplug-in\"\n]\n")]
    [InlineData("# note\n[stats]\nenable_api = true\n", "# note\n[stats]\nenable_api = true\n\n[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("[lua]\npaths = [\"C:/mine\", \"config\\\\stplug-in\"]\n", "[lua]\npaths = [\"C:/mine\", \"config\\\\stplug-in\"]\n")]
    public void Adds_our_folder_and_keeps_the_rest(string before, string after)
    {
        string steam = Directory.CreateTempSubdirectory("btl-toml-").FullName;
        try
        {
            string toml = Path.Combine(steam, "opensteamtool.toml");
            File.WriteAllText(toml, before);
            UnlockerService.EnsureOpenSteamToolLuaPath(steam);
            Assert.Equal(after, File.ReadAllText(toml).Replace("\r\n", "\n"));
            UnlockerService.EnsureOpenSteamToolLuaPath(steam); // a second start changes nothing
            Assert.Equal(after, File.ReadAllText(toml).Replace("\r\n", "\n"));
        }
        finally { Directory.Delete(steam, recursive: true); }
    }
}
