using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class VaultDamagedIndexTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-vault-").FullName;

    [Fact]
    public void ATornIndexIsReadFromItsBackupAndNeverReplacesIt()
    {
        string plug = Path.Combine(_root, "plug");
        string vaultDir = Path.Combine(_root, "vault");
        Directory.CreateDirectory(plug);
        string lua = Path.Combine(_root, "a.lua");
        File.WriteAllText(lua, "addappid(42)\n-- a");
        var vault = new LuaVault(() => plug, vaultDir);
        var saved = vault.Capture(42, lua, LuaVariantKind.Preset)!;
        vault.Rename(42, saved.Hash, "my preset");
        File.WriteAllText(Path.Combine(vaultDir, "42", "index.json"), "{ \"Variants\": [ ");

        Assert.Contains(vault.GetVariants(42), v => v.Hash == saved.Hash);
        vault.Rename(42, saved.Hash, "renamed");
        Assert.Contains(vault.GetVariants(42), v => v.Hash == saved.Hash && v.Label == "renamed");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
