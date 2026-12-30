using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Which stored lua may replace a failed download (<see cref="ManifestJobFactory.PickFallbackVariant"/>).</summary>
public class VaultFallbackTests
{
    private static LuaVariant Variant(string hash, string kind, string? buildId = null) =>
        new(hash, kind, buildId, null, DateTime.UnixEpoch, null, new Dictionary<string, string>(), 0, 0);

    [Fact]
    public void Plain_add_uses_the_default_variant_even_when_a_build_is_newer()
    {
        var pick = ManifestJobFactory.PickFallbackVariant(
            [Variant("b", LuaVariantKind.Build, "19000000"), Variant("d", LuaVariantKind.Default)], null);

        Assert.Equal("d", pick?.Hash);
    }

    [Fact]
    public void Plain_add_never_falls_back_to_a_pinned_build_or_preset()
    {
        Assert.Null(ManifestJobFactory.PickFallbackVariant(
            [Variant("b", LuaVariantKind.Build, "19000000"), Variant("p", LuaVariantKind.Preset)], null));
        Assert.Null(ManifestJobFactory.PickFallbackVariant([], null));
    }

    [Fact]
    public void A_requested_build_must_match_exactly()
    {
        LuaVariant[] stored = [Variant("d", LuaVariantKind.Default), Variant("b", LuaVariantKind.Build, "19000000")];

        Assert.Equal("b", ManifestJobFactory.PickFallbackVariant(stored, "19000000")?.Hash);
        Assert.Null(ManifestJobFactory.PickFallbackVariant(stored, "18000000"));
    }
}
