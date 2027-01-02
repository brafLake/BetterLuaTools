using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LuaToolsGui.Services.AppInfo;

/// <summary>
/// One piece of Steam's app info. Newer clients no longer keep one <c>appcache\appinfo.vdf</c>: the apps are
/// spread over up to 256 small files, <c>appcache\appinfo\appinfo_XX.vdf</c>. Small, so read whole.
///
/// <para>Layout, all numbers u32:</para>
/// <code>
/// magic 0x0756442A | universe | shard | 256 | app count | index bytes | string count | string bytes | data bytes
/// crc32 of index + strings | crc32 of the 40 bytes before it
/// index:   appid | offset in data | size | meta length | meta (change number first, then as in the old file)
/// strings: the keys, NUL-terminated
/// data:    for each app sha1(blob) + blob, the blob being the same binary VDF as in the old file
/// </code>
/// </summary>
public sealed class AppInfoShard
{
    public const uint Magic = 0x0756442A;
    private const int HeaderLength = 44, Sha1Length = 20;

    private sealed record App(byte[] Meta, byte[] Data);

    private readonly byte[] _header;
    private readonly List<byte[]> _keys = [];
    private readonly List<string> _names = [];
    private readonly List<(int AppId, App App)> _apps = [];

    public AppInfoShard(byte[] file)
    {
        if (file.Length < HeaderLength || U32(file, 0) != Magic)
            throw new AppInfoFormatException("Unknown appinfo version.");
        _header = file[..HeaderLength];
        int count = Size(16), index = Size(20), keys = Size(24), keyBytes = Size(28), dataBytes = Size(32);
        if ((long)HeaderLength + index + keyBytes + dataBytes != file.Length
            || U32(file, 36) != Crc(file.AsSpan(HeaderLength, index + keyBytes)) || U32(file, 40) != Crc(file.AsSpan(0, 40)))
            throw new AppInfoFormatException("Damaged appinfo file.");

        int keysAt = HeaderLength + index, data = keysAt + keyBytes, at = HeaderLength;
        for (int i = 0; i < count; i++)
        {
            int offset = Number(at + 4), size = Number(at + 8), meta = Number(at + 12);
            if (offset > dataBytes - size || size < Sha1Length || at + 16 > keysAt - meta) throw new AppInfoFormatException("Damaged appinfo file.");
            _apps.Add(((int)U32(file, at), new App(file[(at + 16)..(at + 16 + meta)], file[(data + offset)..(data + offset + size)])));
            at += 16 + meta;
        }
        using var stream = new MemoryStream(file, keysAt, keyBytes);
        for (int i = 0; i < keys; i++)
        {
            byte[] raw = BinaryVdf.ReadCStringBytes(stream);
            _keys.Add(raw);
            _names.Add(Encoding.UTF8.GetString(raw));
        }

        int Size(int position) => Number(position);
        int Number(int position) => U32(file, position) is var n && n <= file.Length ? (int)n : throw new AppInfoFormatException("Damaged appinfo file.");
    }

    public bool Has(int appId) => _apps.Any(a => a.AppId == appId);

    public uint ChangeNumber(int appId) => U32(_apps.First(a => a.AppId == appId).App.Meta, 0);

    public VdfTable ReadApp(int appId)
    {
        byte[] data = _apps.First(a => a.AppId == appId).App.Data;
        using var stream = new MemoryStream(data, Sha1Length, data.Length - Sha1Length);
        return BinaryVdf.Read(stream, _names, indexedKeys: true);
    }

    /// <summary>The file with these apps replaced. Everything else keeps its bytes.</summary>
    public byte[] With(IReadOnlyDictionary<int, VdfTable> edits)
    {
        var keys = new List<byte[]>(_keys);
        var known = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (int i = 0; i < _names.Count; i++) known.TryAdd(_names[i], (uint)i);

        using MemoryStream index = new(), data = new(), table = new();
        foreach (var (appId, app) in _apps)
        {
            byte[] record = app.Data;
            if (edits.TryGetValue(appId, out var replacement))
            {
                using var blob = new MemoryStream();
                BinaryVdf.Write(blob, replacement, Key, indexedKeys: true);
                record = [.. SHA1.HashData(blob.ToArray()), .. blob.ToArray()];
            }
            foreach (int n in new[] { appId, (int)data.Length, record.Length, app.Meta.Length }) BinaryVdf.WriteInt32(index, n);
            index.Write(app.Meta);
            data.Write(record);
        }
        foreach (byte[] key in keys) BinaryVdf.WriteCString(table, key);

        byte[] header = [.. _header], body = [.. index.ToArray(), .. table.ToArray()];
        Put(20, (uint)index.Length); Put(24, (uint)keys.Count); Put(28, (uint)table.Length); Put(32, (uint)data.Length);
        Put(36, Crc(body));
        Put(40, Crc(header.AsSpan(0, 40)));
        return [.. header, .. body, .. data.ToArray()];

        void Put(int position, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(position), value);
        uint Key(string name)
        {
            if (known.TryGetValue(name, out uint i)) return i;
            keys.Add(Encoding.UTF8.GetBytes(name));
            return known[name] = (uint)keys.Count - 1;
        }
    }

    private static uint U32(byte[] bytes, int position) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position));

    /// <summary>The usual CRC-32 (zlib).</summary>
    internal static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    // ── The folder ───────────────────────────────────────────────────

    /// <summary>The files beside an <c>appinfo.vdf</c> path, empty on a client that still has the single file.</summary>
    public static IReadOnlyList<string> FilesFor(string appInfoPath)
    {
        string dir = Path.Combine(Path.GetDirectoryName(appInfoPath)!, "appinfo");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "appinfo_??.vdf") : [];
    }

    /// <summary>The apps that are cached, with the piece they are in. A piece that cannot be read is skipped:
    /// it says nothing about the others. When none can, Steam changed the format: that is said, not taken for
    /// "the game is not there".</summary>
    public static Dictionary<int, (string File, AppInfoShard Shard)> Find(IEnumerable<string> files, IReadOnlyCollection<int> appIds)
    {
        var found = new Dictionary<int, (string, AppInfoShard)>();
        bool anyRead = false;
        AppInfoFormatException? unknown = null;
        foreach (string file in files)
        {
            if (found.Count == appIds.Count) break;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var shard = new AppInfoShard(BinaryVdf.ReadExactly(stream, (int)stream.Length));
                anyRead = true;
                foreach (int id in appIds)
                    if (shard.Has(id)) found[id] = (file, shard);
            }
            catch (AppInfoFormatException ex) { unknown = ex; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (!anyRead && unknown is not null) throw unknown;
        return found;
    }
}
