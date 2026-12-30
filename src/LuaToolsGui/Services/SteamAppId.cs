namespace LuaToolsGui.Services;

/// <summary>What counts as a real Steam appid, for ids that arrive from outside (links, local HTTP calls).</summary>
public static class SteamAppId
{
    /// <summary>
    /// Appids are well under this. Non-Steam shortcuts and mods use far larger composite ids, which are
    /// not appids: handing one to the installer would look for a game that cannot exist.
    /// </summary>
    public const long Max = 2_000_000_000;

    public static bool IsValid(long id) => id is > 0 and < Max;

    /// <summary>Digits only: no sign, no spaces, no thousands separators.</summary>
    public static bool TryParse(string? text, out long id) =>
        long.TryParse(text, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out id) && IsValid(id);
}
