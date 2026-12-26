using System.IO;

namespace LuaToolsGui.Services;

/// <summary>
/// Big Picture mod: drop an app's cached PICS appinfo shard so the next Steam start refetches it.
///
/// Current Steam clients cache appinfo in <c>appcache\appinfo\appinfo_XX.vdf</c> shards (binary VDF with
/// a key table; each record's value stream starts with the int32 field <c>appid</c>). When the running
/// client caches an app's appinfo around a LuaTools add, Steam's CClientAppManager::BuildDepotDependency
/// comes back with an empty own-depot list for that app at the next startup: content_log.txt logs
/// <c>Failed building depot dependency (Invalid content configuration)</c> and BetterSteamTools' guard
/// logs <c>app &lt;id&gt; has 0 usable depots</c>, so the install never starts. Deleting the shard(s)
/// holding the app's record makes the next Steam startup fetch fresh appinfo; the install then builds
/// its depot list normally (verified with Hades II 1145350 and How to Fish 4001890).
/// </summary>
internal static class SteamAppInfoShardCache
{
    public static void Invalidate(string? steamDir, long appId)
    {
        if (appId <= 0 || appId > int.MaxValue || string.IsNullOrWhiteSpace(steamDir)) return;
        try
        {
            string dir = Path.Combine(steamDir, "appcache", "appinfo");
            if (!Directory.Exists(dir)) return;

            // Record KV stream starts with: 02 01 00 00 00 <appid LE 4 bytes> (type 2 = int, key index 1 =
            // "appid"), preceded by five zero bytes after the record's SHA-1. A relaxed plain-byte match
            // covers shard layouts that pad differently.
            byte[] strict = new byte[9];
            strict[0] = 0x02; strict[1] = 0x01;
            strict[5] = (byte)(appId & 0xFF);
            strict[6] = (byte)((appId >> 8) & 0xFF);
            strict[7] = (byte)((appId >> 16) & 0xFF);
            strict[8] = (byte)((appId >> 24) & 0xFF);
            byte[] loose = new byte[5];
            loose[0] = 0x02; loose[1] = 0x01;
            loose[2] = strict[5]; loose[3] = strict[6]; loose[4] = strict[7];
            // The 4th appid byte lives at strict[8]; the loose pattern needs 6 bytes.
            byte[] looseNeedle = new byte[6];
            looseNeedle[0] = 0x02; looseNeedle[1] = 0x01;
            looseNeedle[2] = strict[5]; looseNeedle[3] = strict[6]; looseNeedle[4] = strict[7]; looseNeedle[5] = strict[8];

            foreach (string file in Directory.EnumerateFiles(dir, "*.vdf"))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    if (!Contains(bytes, strict, strictPrefix: true) && !Contains(bytes, looseNeedle, strictPrefix: false)) continue;
                    File.Delete(file);
                }
                catch { /* locked or unreadable cache shard: the next start can still refetch it */ }
            }
        }
        catch { /* best effort: never fail an add/restart over cache invalidation */ }
    }

    private static bool Contains(byte[] bytes, byte[] needle, bool strictPrefix)
    {
        int len = needle.Length;
        int last = bytes.Length - len;
        for (int i = strictPrefix ? 5 : 0; i <= last; i++)
        {
            bool match = true;
            for (int j = 0; j < len; j++)
            {
                if (bytes[i + j] != needle[j]) { match = false; break; }
            }
            if (!match) continue;
            if (!strictPrefix) return true;
            if (bytes[i - 5] == 0 && bytes[i - 4] == 0 && bytes[i - 3] == 0 && bytes[i - 2] == 0 && bytes[i - 1] == 0) return true;
        }
        return false;
    }
}