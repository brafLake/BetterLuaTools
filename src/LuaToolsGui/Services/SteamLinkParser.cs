using System.Text.RegularExpressions;

namespace LuaToolsGui.Services;

/// <summary>
/// Pulls a Steam appid out of a link: what makes dragging a SteamDB/store URL onto the drop box install
/// that game.
/// </summary>
public static partial class SteamLinkParser
{
    // Every pattern requires the id to sit in an "/app/" (or steam:// verb) slot. That's load-bearing:
    // steamdb.info/depot/<id> and /sub/<id> are a DEPOT and a PACKAGE id, and installing either as an
    // appid would quietly fetch the wrong game. The id must also END there: "/app/220abc" names nothing.
    private const string End = @"(?![\w-])";
    private const string Start = @"(?<![\w.-])(?:www\.)?"; // "notsteamdb.info" is another site

    [GeneratedRegex(Start + @"steamdb\.info/app/(\d+)" + End, RegexOptions.IgnoreCase)]
    private static partial Regex SteamDbRegex();

    [GeneratedRegex(Start + @"store\.steampowered\.com/(?:agecheck/|gamepad/)?app/(\d+)" + End, RegexOptions.IgnoreCase)]
    private static partial Regex StoreRegex();

    [GeneratedRegex(Start + @"steamcommunity\.com/app/(\d+)" + End, RegexOptions.IgnoreCase)]
    private static partial Regex CommunityRegex();

    [GeneratedRegex(@"steam://(?:store|install|run|rungameid)/(\d+)" + End, RegexOptions.IgnoreCase)]
    private static partial Regex SteamProtocolRegex();

    /// <summary>
    /// The appid a dragged or pasted link refers to, or null when there isn't one.
    ///
    /// <para>
    /// A BARE number is deliberately not accepted: dragged text is often incidental, and turning any
    /// stray digits into an install is too easy to do by accident. The link has to name an app.
    /// </para>
    /// </summary>
    public static long? AppIdFrom(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // Dragged text can carry more than one URL (a selection, a multi-line paste). The first valid one
        // in reading order wins, whatever kind of link it is.
        long? first = null;
        int firstAt = int.MaxValue;
        foreach (var regex in new[] { SteamDbRegex(), StoreRegex(), CommunityRegex(), SteamProtocolRegex() })
        {
            foreach (Match match in regex.Matches(text))
            {
                if (match.Index >= firstAt) break;
                // SteamAppId also rejects the composite ids steam://rungameid/ uses for shortcuts and mods.
                if (!SteamAppId.TryParse(match.Groups[1].Value, out long appId)) continue;
                first = appId;
                firstAt = match.Index;
                break;
            }
        }
        return first;
    }
}
