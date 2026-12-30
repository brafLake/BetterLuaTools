using System.IO;

namespace LuaToolsGui.Services.Downloads;

/// <summary>
/// Undoes the first half of a two-step fix when the second half fails.
/// </summary>
/// <remarks>
/// A fix with files installs a version-pinned lua first and downloads the files after it. When that
/// download was refused (lua.tools' daily limit, no network, cancelled) the game stayed locked to the
/// fix's old build without having the fix. The guard remembers the lua from before the fix and puts it
/// back, unless something else has changed the file since. A later retry that succeeds pins it again.
/// </remarks>
internal sealed class FixPinGuard
{
    private readonly string _path;
    private readonly byte[]? _before; // null = the game had no lua yet
    private byte[]? _installed;
    private bool _rolledBack;

    public FixPinGuard(string luaPath)
    {
        _path = luaPath;
        _before = Read();
    }

    /// <summary>Call once the pinned lua is in place.</summary>
    public void NoteInstalled() => _installed = Read();

    /// <summary>The files did not land: go back to the previous lua. True when the file changed.</summary>
    public bool Rollback()
    {
        if (_rolledBack || _installed is null || Same(_installed, _before) || !Same(Read(), _installed)) return false;
        Write(_before);
        return _rolledBack = true;
    }

    /// <summary>The files landed on a retry after a rollback: pin the build again.</summary>
    public bool Reapply()
    {
        if (!_rolledBack || !Same(Read(), _before)) return false;
        Write(_installed);
        _rolledBack = false;
        return true;
    }

    private byte[]? Read() => File.Exists(_path) ? File.ReadAllBytes(_path) : null;

    private void Write(byte[]? content)
    {
        if (content is null) File.Delete(_path);
        else File.WriteAllBytes(_path, content);
    }

    private static bool Same(byte[]? a, byte[]? b) =>
        a is null || b is null ? a is null && b is null : a.AsSpan().SequenceEqual(b);
}
