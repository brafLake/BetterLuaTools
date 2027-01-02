using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace LuaToolsGui.Services;

/// <summary>The shortcuts of the original LuaTools. Somebody who had it clicks on the icon they know, and that
/// one opened the original again: its plugin in Steam, and none of our functions. They open this program for
/// as long as it is installed. The original itself is not touched.</summary>
internal static class OriginalShortcuts
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string OriginalStub => Path.Combine(Local, "LuaTools", "LuaTools.exe");

    private static IEnumerable<string> Folders =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
    ];

    /// <summary>Only an installed copy: a portable one being tried does not take them.</summary>
    public static void PointHere()
    {
        if (Environment.ProcessPath is not { } exe || ProtocolService.IsPortableCopy(exe)) return;
        Retarget(Folders, [OriginalStub, ProtocolService.OriginalExe], exe);
    }

    /// <summary>Uninstalling: back to the original, when it is still there. Ours are the installer's to remove.</summary>
    public static void GiveBack()
    {
        if (Environment.ProcessPath is { } exe && File.Exists(OriginalStub))
            Retarget(Folders, [exe], OriginalStub, name => !name.Contains("Better", StringComparison.OrdinalIgnoreCase));
    }

    internal static int Retarget(IEnumerable<string> folders, IReadOnlyList<string> from, string to, Func<string, bool>? wanted = null)
    {
        int changed = 0;
        foreach (string folder in folders.Where(Directory.Exists))
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*LuaTools*.lnk"))
            {
                try
                {
                    if (wanted?.Invoke(Path.GetFileName(file)) == false) continue;
                    if (!from.Contains(TargetOf(file), StringComparer.OrdinalIgnoreCase)) continue;
                    Write(file, to);
                    changed++;
                }
                catch { /* read only, or not a shortcut: the others still count */ }
            }
        }
        return changed;
    }

    internal static string TargetOf(string file)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(file, 0);
            var path = new StringBuilder(1024);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 4 /* SLGP_RAWPATH */);
            return Environment.ExpandEnvironmentVariables(path.ToString());
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>Changes an existing shortcut, or makes one.</summary>
    internal static void Write(string file, string target)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            if (File.Exists(file)) ((IPersistFile)link).Load(file, 2 /* read and write */);
            Marshal.ThrowExceptionForHR(link.SetPath(target));
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(file, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    // Every method up to the last one used, in the order of the system's own declaration.
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
