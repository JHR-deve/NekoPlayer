using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using WinUIMusicPlayer.Helper;

namespace NekoPlayer.Installer;

internal sealed record InstallOptions(
    string InstallDirectory,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    bool SkipShortcuts = false,
    bool SkipRegistry = false);

internal sealed record UninstallOptions(
    string InstallDirectory,
    bool RemoveUserData,
    bool SkipRegistry = false);

internal sealed record InstallProgress(
    double Percent,
    string StatusText,
    int StageIndex); // 0: 准备/校验, 1: 写入组件, 2: 配置收尾

internal sealed record PathValidationResult(
    bool IsValid,
    string? ErrorMessage,
    string NormalizedPath,
    long FreeBytes,
    bool RequiresElevation,
    bool IsUpgrade,
    bool IsSameVersion,
    string? ExistingVersion);

internal static class InstallerEngine
{
    public static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string ReadEmbeddedLicenseText()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NekoPlayer.LICENSE.txt");
        if (stream is null)
            return "GNU Affero General Public License v3.0 (AGPL-3.0)\r\nhttps://www.gnu.org/licenses/agpl-3.0.html";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static PathValidationResult ValidateInstallDirectory(
        string? rawPath,
        long requiredBytes,
        string targetVersion)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return Invalid(string.Empty, "请选择有效的安装目录。");

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
        }
        catch
        {
            return Invalid(rawPath, "安装路径包含无效字符或格式不正确。");
        }

        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) ||
            string.Equals(fullPath + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase) ||
            !fullPath.Contains(':') && !fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return Invalid(fullPath, "不能直接安装到磁盘根目录，请选择具体文件夹。");
        }

        long freeBytes = 0;
        try
        {
            if (root.Length >= 2 && root[1] == ':')
            {
                var drive = new DriveInfo(root[..2]);
                if (!drive.IsReady)
                    return Invalid(fullPath, "目标磁盘当前不可用。");
                freeBytes = drive.AvailableFreeSpace;
            }
        }
        catch
        {
            return Invalid(fullPath, "无法访问目标磁盘空间信息。");
        }

        long minNeeded = Math.Max(requiredBytes, 64L * 1024 * 1024) + 32L * 1024 * 1024;
        if (freeBytes > 0 && freeBytes < minNeeded)
            return Invalid(fullPath, $"目标磁盘可用空间不足（至少需要 {FormatSize(minNeeded)}）。", freeBytes);

        bool writable = CanWriteToTarget(fullPath);
        bool requiresElevation = !IsCurrentProcessElevated() &&
                                 (InstallRegistryHelper.RequiresMachineScope(fullPath) || !writable);

        string? existingVersion = InstallRegistryHelper.ReadInstalledVersion(fullPath);
        bool isUpgrade = existingVersion is not null;
        string normalizedTarget = targetVersion.TrimStart('v', 'V');
        bool isSameVersion = isUpgrade &&
                             string.Equals(existingVersion, normalizedTarget, StringComparison.OrdinalIgnoreCase);

        return new PathValidationResult(
            IsValid: true,
            ErrorMessage: null,
            NormalizedPath: fullPath,
            FreeBytes: freeBytes,
            RequiresElevation: requiresElevation,
            IsUpgrade: isUpgrade,
            IsSameVersion: isSameVersion,
            ExistingVersion: existingVersion);

        static PathValidationResult Invalid(string path, string msg, long free = 0) =>
            new(false, msg, path, free, false, false, false, null);
    }

    public static async Task<string> InstallAsync(
        PayloadDescriptor descriptor,
        InstallOptions options,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        string installDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.InstallDirectory));
        string txId = Guid.NewGuid().ToString("N");
        string stagingRoot = Path.Combine(installDir, ".installer-staging");
        string stagingDir = Path.Combine(stagingRoot, txId);
        string? backupSlotDir = null;
        string? installedSlotDir = null;
        string? backupDestination = null;

        progress.Report(new InstallProgress(3, "正在检查运行中的 NekoPlayer 进程...", 0));
        await ProcessControlHelper.CloseRunningAppAsync(installDir, cancellationToken).ConfigureAwait(false);

        progress.Report(new InstallProgress(8, "正在校验安装包数字摘要...", 0));
        await PayloadArchive.VerifyIntegrityAsync(
            descriptor,
            new Progress<double>(pct => progress.Report(new InstallProgress(8 + pct * 0.20, "正在校验安装包数字摘要...", 0))),
            cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(stagingDir);

        bool committed = false;
        try
        {
            progress.Report(new InstallProgress(30, "正在解压核心组件与音频引擎...", 1));
            await ExtractZipWithProgressAsync(descriptor, stagingDir, pct =>
            {
                progress.Report(new InstallProgress(30 + pct * 0.48, "正在解压核心组件与音频引擎...", 1));
            }, cancellationToken).ConfigureAwait(false);

            string newSlot = PortableUpdateLayout.ReadSlot(stagingDir, PortableUpdateLayout.Current)
                ?? throw new InvalidDataException("安装包中缺少有效的版本清单。");
            string stagedVersionDir = Path.Combine(stagingDir, PortableUpdateLayout.Versions, newSlot);
            string stagedLauncher = Path.Combine(stagingDir, PortableUpdateLayout.Entry);

            if (!PortableUpdateLayout.HasPayload(stagedVersionDir) || !File.Exists(stagedLauncher))
                throw new InvalidDataException("解压后的组件结构不完整。");

            progress.Report(new InstallProgress(82, "正在部署版本目录与启动器...", 1));
            string versionsRoot = Path.Combine(installDir, PortableUpdateLayout.Versions);
            Directory.CreateDirectory(versionsRoot);

            string? previousSlot = PortableUpdateLayout.ReadSlot(installDir, PortableUpdateLayout.Current);
            string destVersionDir = Path.Combine(versionsRoot, newSlot);
            if (Directory.Exists(destVersionDir))
            {
                backupSlotDir = Path.Combine(versionsRoot, $"{newSlot}.bak-{txId}");
                Directory.Move(destVersionDir, backupSlotDir);
                backupDestination = destVersionDir;
            }

            Directory.Move(stagedVersionDir, destVersionDir);
            installedSlotDir = destVersionDir;

            string destLauncher = Path.Combine(installDir, PortableUpdateLayout.Entry);
            string tmpLauncher = destLauncher + $".tmp-{txId}";
            File.Move(stagedLauncher, tmpLauncher, overwrite: true);
            File.Move(tmpLauncher, destLauncher, overwrite: true);

            progress.Report(new InstallProgress(90, "正在生成卸载程序与系统登记...", 2));
            string uninstallerPath = Path.Combine(installDir, "Uninstall.exe");
            if (!string.Equals(Path.GetFullPath(descriptor.ExecutablePath), uninstallerPath, StringComparison.OrdinalIgnoreCase))
                await PayloadArchive.CopyStubToAsync(descriptor, uninstallerPath, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(previousSlot) &&
                !string.Equals(previousSlot, newSlot, StringComparison.Ordinal))
            {
                WriteSlotFile(Path.Combine(installDir, PortableUpdateLayout.Previous), previousSlot);
            }

            WriteSlotFile(Path.Combine(installDir, PortableUpdateLayout.Current), newSlot);

            committed = true;

            if (backupSlotDir is not null && Directory.Exists(backupSlotDir))
                TryDeleteDirectory(backupSlotDir);

            if (!options.SkipShortcuts)
            {
                progress.Report(new InstallProgress(95, "正在创建快捷方式...", 2));
                if (options.CreateDesktopShortcut)
                {
                    ShellShortcutHelper.CreateShortcut(
                        ShellShortcutHelper.DesktopShortcutPath,
                        destLauncher,
                        installDir,
                        "NekoPlayer - 现代桌面音乐播放器",
                        destLauncher,
                        0);
                }

                if (options.CreateStartMenuShortcut)
                {
                    ShellShortcutHelper.CreateShortcut(
                        ShellShortcutHelper.StartMenuShortcutPath,
                        destLauncher,
                        installDir,
                        "NekoPlayer - 现代桌面音乐播放器",
                        destLauncher,
                        0);
                }
            }

            if (!options.SkipRegistry)
            {
                long installedSize = ComputeDirectoryBytes(destVersionDir) + new FileInfo(destLauncher).Length;
                bool machineScope = IsCurrentProcessElevated() && InstallRegistryHelper.RequiresMachineScope(installDir);
                InstallRegistryHelper.WriteUninstallEntry(installDir, newSlot, installedSize, machineScope);
            }

            progress.Report(new InstallProgress(100, "安装就绪。", 2));
            return newSlot;
        }
        catch
        {
            if (!committed)
            {
                if (installedSlotDir is not null && Directory.Exists(installedSlotDir))
                    TryDeleteDirectory(installedSlotDir);
                if (backupSlotDir is not null && Directory.Exists(backupSlotDir) && backupDestination is not null && !Directory.Exists(backupDestination))
                {
                    try { Directory.Move(backupSlotDir, backupDestination); } catch { }
                }
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
            TryDeleteIfEmpty(stagingRoot);
        }
    }

    public static async Task UninstallAsync(
        UninstallOptions options,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        string installDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.InstallDirectory));

        progress.Report(new InstallProgress(15, "正在关闭运行中的 NekoPlayer...", 0));
        await ProcessControlHelper.CloseRunningAppAsync(installDir, cancellationToken).ConfigureAwait(false);

        progress.Report(new InstallProgress(40, "正在移除快捷方式与系统注册表项...", 1));
        try { ShellShortcutHelper.DeleteShortcut(ShellShortcutHelper.DesktopShortcutPath); } catch { }
        try { ShellShortcutHelper.DeleteShortcut(ShellShortcutHelper.PublicDesktopShortcutPath); } catch { }
        try
        {
            ShellShortcutHelper.DeleteShortcut(ShellShortcutHelper.StartMenuShortcutPath);
            ShellShortcutHelper.DeleteDirectoryIfEmpty(ShellShortcutHelper.StartMenuFolderPath);
        }
        catch
        {
        }

        if (!options.SkipRegistry)
            InstallRegistryHelper.DeleteUninstallEntries();

        progress.Report(new InstallProgress(68, "正在移除应用程序文件...", 1));
        foreach (string sub in new[] { PortableUpdateLayout.Versions, PortableUpdateLayout.Staging, ".installer-staging" })
            TryDeleteDirectory(Path.Combine(installDir, sub));

        foreach (string file in new[]
        {
            PortableUpdateLayout.Entry,
            PortableUpdateLayout.Current,
            PortableUpdateLayout.Previous,
            "update-errors.log",
        })
        {
            string target = Path.Combine(installDir, file);
            if (File.Exists(target))
            {
                try { File.Delete(target); } catch { }
            }
        }

        if (options.RemoveUserData)
        {
            progress.Report(new InstallProgress(88, "正在清理用户配置与本地缓存...", 2));
            string localData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoPlayer");
            TryDeleteDirectory(localData);

            string docsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NekoPlayer");
            TryDeleteDirectory(docsRoot);
        }

        ScheduleSelfCleanup(installDir);
        progress.Report(new InstallProgress(100, "卸载已完成。", 2));
    }

    public static bool TryRelaunchElevated(InstallOptions options)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        psi.ArgumentList.Add("--elevated");
        psi.ArgumentList.Add("--dir");
        psi.ArgumentList.Add(options.InstallDirectory);
        psi.ArgumentList.Add("--desktop");
        psi.ArgumentList.Add(options.CreateDesktopShortcut ? "1" : "0");
        psi.ArgumentList.Add("--startmenu");
        psi.ArgumentList.Add(options.CreateStartMenuShortcut ? "1" : "0");

        try
        {
            using var _ = Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRelaunchUninstallElevated(UninstallOptions options)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        psi.ArgumentList.Add("--uninstall");
        psi.ArgumentList.Add("--elevated");
        psi.ArgumentList.Add("--dir");
        psi.ArgumentList.Add(options.InstallDirectory);
        if (options.RemoveUserData)
            psi.ArgumentList.Add("--remove-data");

        try
        {
            using var _ = Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool LaunchInstalledApp(string installDir)
    {
        string exe = Path.Combine(installDir, PortableUpdateLayout.Entry);
        if (!File.Exists(exe)) return false;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = installDir,
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
        return $"{Math.Max(1, bytes / (1024.0 * 1024)):F0} MB";
    }

    private static async Task ExtractZipWithProgressAsync(
        PayloadDescriptor descriptor,
        string destinationDir,
        Action<double> onPercent,
        CancellationToken cancellationToken)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDir)) + Path.DirectorySeparatorChar;
        using var stream = PayloadArchive.OpenPayloadStream(descriptor);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

        long totalBytes = 0;
        foreach (var entry in archive.Entries) totalBytes += entry.Length;

        long extractedBytes = 0;
        byte[] buffer = new byte[131072];

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string targetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!targetPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || targetPath.AsSpan(prefix.Length).Contains(':'))
                throw new InvalidDataException("安装包条目路径异常，已中止解压。");

            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            await using var entryStream = entry.Open();
            await using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
            int read;
            while ((read = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                extractedBytes += read;
                if (totalBytes > 0)
                    onPercent(Math.Clamp(extractedBytes * 100.0 / totalBytes, 0, 100));
            }
        }
        onPercent(100);
    }

    private static void WriteSlotFile(string path, string slot)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, slot + "\r\n", Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    private static bool CanWriteToTarget(string dir)
    {
        try
        {
            string probeDir = dir;
            while (!Directory.Exists(probeDir))
            {
                string? parent = Path.GetDirectoryName(probeDir);
                if (string.IsNullOrEmpty(parent)) return false;
                probeDir = parent;
            }

            string probeFile = Path.Combine(probeDir, $".neko-write-probe-{Guid.NewGuid():N}");
            using (File.Create(probeFile, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static long ComputeDirectoryBytes(string root)
    {
        if (!Directory.Exists(root)) return 0;
        long total = 0;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; } catch { }
        }
        return total;
    }

    private static void ScheduleSelfCleanup(string installDir)
    {
        string? self = Environment.ProcessPath;
        if (string.IsNullOrEmpty(self)) return;
        string normalizedInstall = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        string normalizedSelfDir = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(self)) ?? string.Empty);

        // Only auto-delete the running executable if we are Uninstall.exe inside installDir
        // and no unrelated files are touched (rmdir fails safely if directory is not empty).
        if (!string.Equals(normalizedSelfDir, normalizedInstall, StringComparison.OrdinalIgnoreCase))
            return;

        string command = $"timeout /t 2 /nobreak >nul & del /f /q \"{self}\" >nul 2>&1 & rmdir \"{normalizedInstall}\" >nul 2>&1";
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}")
            {
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); } catch { }
    }

    private static void TryDeleteIfEmpty(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            if (!Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch
        {
        }
    }
}
