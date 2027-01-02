using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace LuaToolsGui.Services;

/// <summary>
/// Resolves the language the user is actually running Steam in (HKCU\Software\Valve\Steam\Language,
/// e.g. "brazilian", "english", "schinese"), with a fallback to Steam's config.vdf when the registry
/// value is missing. Returned tags match the locale keys used by the embedded frontend tables
/// (luatools.js / luatools-bpm.js): en, pt-BR, pt, es, fr, de, it, ja, ko, pl, ru, zh-CN, zh-TW, ...
/// The CEF injector prepends window.__LuaToolsSteamLang = "..." to the injected scripts so the mod
/// balloons use Steam's current language instead of the OS language or a hardcoded Portuguese table.
/// </summary>
public static class SteamUiLanguage
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["english"] = "en", ["en"] = "en",
        ["brazilian"] = "pt-BR", ["pt-br"] = "pt-BR",
        ["portuguese"] = "pt", ["pt"] = "pt", ["pt-pt"] = "pt",
        ["spanish"] = "es", ["es"] = "es", ["latam"] = "es", ["es-419"] = "es",
        ["french"] = "fr", ["fr"] = "fr",
        ["german"] = "de", ["de"] = "de",
        ["italian"] = "it", ["it"] = "it",
        ["japanese"] = "ja", ["ja"] = "ja",
        ["koreana"] = "ko", ["ko"] = "ko",
        ["polish"] = "pl", ["pl"] = "pl",
        ["russian"] = "ru", ["ru"] = "ru",
        ["schinese"] = "zh-CN", ["zh-cn"] = "zh-CN", ["zh-hans"] = "zh-CN",
        ["tchinese"] = "zh-TW", ["zh-tw"] = "zh-TW", ["zh-hant"] = "zh-TW",
        ["thai"] = "th", ["th"] = "th",
        ["turkish"] = "tr", ["tr"] = "tr",
        ["ukrainian"] = "uk", ["uk"] = "uk",
        ["vietnamese"] = "vi", ["vi"] = "vi",
        ["bulgarian"] = "bg", ["bg"] = "bg",
        ["czech"] = "cs", ["cs"] = "cs",
        ["danish"] = "da", ["da"] = "da",
        ["dutch"] = "nl", ["nl"] = "nl",
        ["finnish"] = "fi", ["fi"] = "fi",
        ["greek"] = "el", ["el"] = "el",
        ["hungarian"] = "hu", ["hu"] = "hu",
        ["indonesian"] = "id", ["id"] = "id",
        ["norwegian"] = "no", ["no"] = "no", ["nb"] = "no", ["nb-no"] = "no",
        ["romanian"] = "ro", ["ro"] = "ro",
        ["swedish"] = "sv", ["sv"] = "sv",
        ["arabic"] = "ar", ["ar"] = "ar",
        ["hebrew"] = "he", ["he"] = "he", ["iw"] = "he",
    };

    public static string? Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string key = raw.Trim();
        if (Map.TryGetValue(key, out string? exact)) return exact;
        int dash = key.IndexOf('-');
        if (dash > 0 && Map.TryGetValue(key[..dash], out string? parent)) return parent;
        return null;
    }

    /// <summary>Locale tag for the Steam client currently configured on this machine (default "en").</summary>
    public static string CurrentLocale()
    {
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "Language", null) is string reg)
            {
                string? hit = Resolve(reg);
                if (hit is not null) return hit;
            }
        }
        catch { }

        // Registry missing: read "Language" from Steam's config.vdf ("Language" "brazilian").
        try
        {
            string? steamDir = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (string.IsNullOrWhiteSpace(steamDir)) steamDir = @"C:\Program Files (x86)\Steam";
            string cfg = Path.Combine(steamDir, "config", "config.vdf");
            if (File.Exists(cfg))
            {
                foreach (string line in File.ReadLines(cfg))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, "^\\s*\"Language\"\\s+\"([^\"]+)\"");
                    if (m.Success)
                    {
                        string? hit = Resolve(m.Groups[1].Value);
                        if (hit is not null) return hit;
                    }
                }
            }
        }
        catch { }
        return "en";
    }

    /// <summary>JavaScript snippet injected before the frontend scripts.</summary>
    public static string JsAssignment()
    {
        string locale = CurrentLocale();
        return "window.__LuaToolsSteamLang=" + JsonSerializer.Serialize(locale) + ";";
    }
}