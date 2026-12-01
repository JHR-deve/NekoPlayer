using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace NekoPlayer.Installer;

internal static class ShellShortcutHelper
{
    private const int ShcneCreate = 0x00000002;
    private const int ShcneDelete = 0x00000004;
    private const int ShcneRmdir = 0x00000010;
    private const int ShcneUpdatedir = 0x00001000;
    private const int ShcneUpdateitem = 0x00002000;
    private const uint ShcnfPathWFlush = 0x0005 | 0x1000;

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NekoPlayer.lnk");

    public static string PublicDesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "NekoPlayer.lnk");

    public static string StartMenuFolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NekoPlayer");

    public static string StartMenuShortcutPath =>
        Path.Combine(StartMenuFolderPath, "NekoPlayer.lnk");

    public static void CreateShortcut(
        string shortcutPath,
        string targetPath,
        string workingDirectory,
        string description,
        string iconPath,
        int iconIndex = 0)
    {
        string? parent = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var link = (IShellLinkW)new ShellLinkCoClass();
        try
        {
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription(description);
            link.SetIconLocation(iconPath, iconIndex);
            link.SetShowCmd(1); // SW_SHOWNORMAL

            var file = (IPersistFile)link;
            file.Save(shortcutPath, true);
        }
        finally
        {
            if (Marshal.IsComObject(link))
                Marshal.FinalReleaseComObject(link);
        }

        NotifyShellPath(ShcneCreate, shortcutPath);
        NotifyShellPath(ShcneUpdateitem, shortcutPath);
        if (!string.IsNullOrEmpty(parent))
            NotifyShellPath(ShcneUpdatedir, parent);
    }

    public static void DeleteShortcut(string shortcutPath)
    {
        if (!File.Exists(shortcutPath)) return;
        File.Delete(shortcutPath);
        NotifyShellPath(ShcneDelete, shortcutPath);
        string? parent = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(parent))
            NotifyShellPath(ShcneUpdatedir, parent);
    }

    public static void DeleteDirectoryIfEmpty(string directoryPath)
    {
        if (!Directory.Exists(directoryPath)) return;
        try
        {
            if (Directory.EnumerateFileSystemEntries(directoryPath).Any()) return;
            Directory.Delete(directoryPath, recursive: false);
            NotifyShellPath(ShcneRmdir, directoryPath);
            string? parent = Path.GetDirectoryName(directoryPath);
            if (!string.IsNullOrEmpty(parent))
                NotifyShellPath(ShcneUpdatedir, parent);
        }
        catch
        {
        }
    }

    private static void NotifyShellPath(int eventId, string path)
    {
        IntPtr ptr = Marshal.StringToHGlobalUni(path);
        try
        {
            SHChangeNotify(eventId, ShcnfPathWFlush, ptr, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
