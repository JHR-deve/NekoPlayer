using Microsoft.Win32;
using System.IO;
using System.Security;
using WinUIMusicPlayer.Helper;

namespace NekoPlayer.Installer;

internal sealed record ExistingInstallation(
    string InstallDirectory,
    string? Version,
    bool IsMachineScope);

internal static class InstallRegistryHelper
{
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NekoPlayer";
    private const string PublisherName = "JHR-deve";
    private const string ProjectUrl = "https://github.com/JHR-deve/NekoPlayer";

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NekoPlayer");

    public static ExistingInstallation? DetectExisting(string? candidateDir = null)
    {
        foreach (var (hive, machine) in new[] { (RegistryHive.CurrentUser, false), (RegistryHive.LocalMachine, true) })
        {
            if (TryReadFromHive(hive, machine) is { } found && LooksLikeInstall(found.InstallDirectory))
                return found;
        }

        if (!string.IsNullOrWhiteSpace(candidateDir) && LooksLikeInstall(candidateDir))
        {
            string? slot = PortableUpdateLayout.ReadSlot(candidateDir, PortableUpdateLayout.Current);
            return new ExistingInstallation(Path.GetFullPath(candidateDir), NormalizeVersion(slot), RequiresMachineScope(candidateDir));
        }

        return null;
    }

    public static string? ReadInstalledVersion(string installDir)
    {
        if (!LooksLikeInstall(installDir)) return null;
        string? slot = PortableUpdateLayout.ReadSlot(installDir, PortableUpdateLayout.Current);
        if (!string.IsNullOrEmpty(slot))
            return NormalizeVersion(slot);

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            if (TryReadFromHive(hive, hive == RegistryHive.LocalMachine) is { } found &&
                PathsEqual(found.InstallDirectory, installDir))
                return found.Version;
        }
        return null;
    }

    public static bool LooksLikeInstall(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        return File.Exists(Path.Combine(dir, PortableUpdateLayout.Entry)) &&
               (File.Exists(Path.Combine(dir, PortableUpdateLayout.Current)) ||
                Directory.Exists(Path.Combine(dir, PortableUpdateLayout.Versions)));
    }

    public static bool RequiresMachineScope(string dir)
    {
        string normalized = NormalizePath(dir);
        foreach (var folder in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.Windows,
        })
        {
            string root = NormalizePath(Environment.GetFolderPath(folder));
            if (!string.IsNullOrEmpty(root) &&
                normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static void WriteUninstallEntry(string installDir, string displayVersion, long estimatedSizeBytes, bool machineScope)
    {
        var hive = machineScope ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(UninstallSubKey, writable: true)
            ?? throw new IOException("无法写入系统卸载注册表项。");

        string normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        string mainExe = Path.Combine(normalizedDir, PortableUpdateLayout.Entry);
        string uninstaller = Path.Combine(normalizedDir, "Uninstall.exe");
        int estimatedKb = (int)Math.Clamp(estimatedSizeBytes / 1024, 1024, int.MaxValue);

        key.SetValue("DisplayName", "NekoPlayer", RegistryValueKind.String);
        key.SetValue("DisplayVersion", NormalizeVersion(displayVersion), RegistryValueKind.String);
        key.SetValue("Publisher", PublisherName, RegistryValueKind.String);
        key.SetValue("InstallLocation", normalizedDir, RegistryValueKind.String);
        key.SetValue("DisplayIcon", $"\"{mainExe}\",0", RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{uninstaller}\" --uninstall --quiet", RegistryValueKind.String);
        key.SetValue("URLInfoAbout", ProjectUrl, RegistryValueKind.String);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void DeleteUninstallEntries()
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                baseKey.DeleteSubKeyTree(UninstallSubKey, throwOnMissingSubKey: false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
            }
        }
    }

    private static ExistingInstallation? TryReadFromHive(RegistryHive hive, bool machine)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(UninstallSubKey, writable: false);
            if (key is null) return null;
            string? location = key.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(location)) return null;
            string? version = key.GetValue("DisplayVersion") as string;
            return new ExistingInstallation(Path.TrimEndingDirectorySeparator(location), version, machine);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];
        int dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed[..dash] : trimmed;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);
}
