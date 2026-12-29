using System.IO;
using LuaToolsGui.Models;

namespace LuaToolsGui.Services;

/// <summary>Ryuu's public fix list in the shape the rest of the app already uses for lua.tools fixes, so the
/// Fixes page and the in-Steam menu show both providers side by side.</summary>
internal static class RyuuFixes
{
    public const string IdPrefix = "ryuu:";

    public static bool Enabled(SettingsService settings) =>
        !string.IsNullOrWhiteSpace(settings.RyuuAuthKey)
        && !string.Equals(settings.RyuuMode, "off", StringComparison.OrdinalIgnoreCase);

    public static bool IsRyuu(string? fixId) =>
        fixId?.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase) == true;

    public static DenuvoFix ToFix(RyuuFixEntry e, IReadOnlyList<DenuvoTag>? known = null) => new()
    {
        Id = IdPrefix + e.Filename,
        Title = Path.GetFileNameWithoutExtension(e.Filename),
        // Data only. The Big Picture script adds the explanation in Steam's language.
        Description = e.Size,
        HasFix = true,
        HasManifest = false,
        FixFilename = e.Filename,
        Tags = e.Badges.Select(b => ToTag(b, known)).ToList(),
    };

    /// <summary>Ryuu's "Online" is what lua.tools calls "Online Fix": same tag, so one filter finds both.</summary>
    internal static DenuvoTag ToTag(string badge, IReadOnlyList<DenuvoTag>? known)
    {
        bool online = badge.Equals("Online", StringComparison.OrdinalIgnoreCase);
        string slug = online ? "online-fix" : badge.ToLowerInvariant().Replace(' ', '-');
        return known?.FirstOrDefault(t => string.Equals(t.Slug, slug, StringComparison.OrdinalIgnoreCase))
            ?? new DenuvoTag { Id = slug, Name = online ? "Online Fix" : badge, Slug = slug };
    }

    /// <summary>Add Ryuu's games and counts to the lua.tools listing. Either side may be missing.</summary>
    public static DenuvoListingsResponse Merge(
        DenuvoListingsResponse? listing, IReadOnlyDictionary<long, List<RyuuFixEntry>> ryuu)
    {
        listing ??= new DenuvoListingsResponse();
        var byId = new Dictionary<string, DenuvoGameListing>();
        foreach (var g in listing.Games) byId.TryAdd(g.AppId, g);
        foreach (var (appId, entries) in ryuu)
        {
            if (entries.Count == 0) continue;
            string id = appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!byId.TryGetValue(id, out var game))
            {
                game = new DenuvoGameListing
                {
                    AppId = id,
                    Name = string.IsNullOrWhiteSpace(entries[0].GameName) ? id : entries[0].GameName,
                    HeaderImage = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/header.jpg",
                };
                byId[id] = game;
                listing.Games.Add(game);
            }
            game.FixCount += entries.Count;
            foreach (var tag in entries.SelectMany(e => ToFix(e, listing.Tags).Tags))
            {
                if (game.Tags.All(t => t.Id != tag.Id)) game.Tags.Add(tag);
                if (listing.Tags.All(t => t.Id != tag.Id)) listing.Tags.Add(tag);
            }
        }
        return listing;
    }
}
