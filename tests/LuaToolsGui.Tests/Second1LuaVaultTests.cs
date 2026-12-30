using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second1LuaVaultTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-second1-vault-").FullName;
    private string Dir => Path.Combine(_root, "stplug-in");
    private string Live => Path.Combine(Dir, "42.lua");

    private LuaVault Vault()
    {
        Directory.CreateDirectory(Dir);
        return new LuaVault(() => Dir, Path.Combine(_root, "vault"));
    }

    [Fact]
    public void AnUnsavedEditKeptBeforeTheDlcUpdateIsNotSavedOverItsBuildAfterwards()
    {
        var vault = Vault();
        File.WriteAllText(Live, "addappid(42)");
        var build = vault.Capture(42, Live, LuaVariantKind.Build, "100")!;
        vault.SetEditBase(42, build.Hash);
        Assert.True(vault.WriteLive(42, "addappid(42)\n-- addappid(43)"));

        // What adding new DLCs does.
        Assert.True(vault.KeepAsPreset(42, "before"));
        File.WriteAllText(Live, "addappid(42)\naddappid(44)");
        vault.SyncDefaultFromLive(42);

        Assert.Null(vault.GetEditBase(42));
        Assert.Equal(LuaVariantKind.Default, vault.GetActiveVariant(42)?.Kind);
    }

    [Fact]
    public void ABuildStoredFromAReadOnlyFileLeavesALuaThatCanStillBeWritten()
    {
        var vault = Vault();
        string loose = Path.Combine(Dir, "42_100.lua");
        File.WriteAllText(loose, "addappid(42)");
        File.SetAttributes(loose, FileAttributes.ReadOnly);
        vault.AdoptLooseBuildLuas(42);

        Assert.NotNull(vault.ApplyBuildIfNothingLive(42));

        Assert.True(vault.WriteLive(42, "addappid(42)\naddappid(43)"));
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
