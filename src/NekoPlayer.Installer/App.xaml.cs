using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace NekoPlayer.Installer;

public sealed record LaunchArguments(
    bool SelfTest,
    bool Silent,
    bool Uninstall,
    bool Quiet,
    bool Elevated,
    bool SkipShortcuts,
    bool SkipRegistry,
    bool RemoveUserData,
    string? Directory,
    bool? DesktopShortcut,
    bool? StartMenuShortcut);

public partial class App : Application
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = ParseArgs(e.Args);

        if (args.SelfTest)
        {
            AttachConsole(-1);
            int code = await RunSelfTestAsync();
            Shutdown(code);
            return;
        }

        if (args.Silent)
        {
            AttachConsole(-1);
            int code = await RunSilentInstallAsync(args);
            Shutdown(code);
            return;
        }

        if (args.Uninstall && args.Quiet)
        {
            AttachConsole(-1);
            int code = await RunQuietUninstallAsync(args);
            Shutdown(code);
            return;
        }

        var window = new MainWindow(args);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown(0);
        window.Show();
    }

    private static async Task<int> RunSelfTestAsync()
    {
        try
        {
            var descriptor = PayloadArchive.RequireDescriptor();
            await PayloadArchive.VerifyIntegrityAsync(descriptor, null, CancellationToken.None).ConfigureAwait(false);
            var meta = PayloadArchive.ReadMetadata(descriptor);
            Console.WriteLine($"[self-test] OK version={meta.VersionTag} entries={meta.EntryCount} payloadBytes={descriptor.PayloadLength} uncompressedBytes={meta.TotalUncompressedBytes}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[self-test] FAILED: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunSilentInstallAsync(LaunchArguments args)
    {
        try
        {
            var descriptor = PayloadArchive.RequireDescriptor();
            var meta = PayloadArchive.ReadMetadata(descriptor);
            string targetDir = string.IsNullOrWhiteSpace(args.Directory)
                ? InstallRegistryHelper.DefaultInstallDirectory
                : args.Directory;

            var validation = InstallerEngine.ValidateInstallDirectory(targetDir, meta.TotalUncompressedBytes, meta.VersionTag);
            if (!validation.IsValid)
            {
                Console.Error.WriteLine($"[silent-install] INVALID PATH: {validation.ErrorMessage}");
                return 2;
            }
            if (validation.RequiresElevation)
            {
                Console.Error.WriteLine("[silent-install] Target path requires administrator elevation.");
                return 3;
            }

            var options = new InstallOptions(
                validation.NormalizedPath,
                args.DesktopShortcut ?? true,
                args.StartMenuShortcut ?? true,
                args.SkipShortcuts,
                args.SkipRegistry);

            string slot = await InstallerEngine.InstallAsync(
                descriptor,
                options,
                new Progress<InstallProgress>(),
                CancellationToken.None);

            Console.WriteLine($"[silent-install] OK slot={slot} dir={validation.NormalizedPath}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[silent-install] FAILED: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunQuietUninstallAsync(LaunchArguments args)
    {
        try
        {
            string? dir = args.Directory;
            if (string.IsNullOrWhiteSpace(dir))
            {
                string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
                if (InstallRegistryHelper.LooksLikeInstall(exeDir))
                    dir = exeDir;
                else
                    dir = InstallRegistryHelper.DetectExisting()?.InstallDirectory;
            }

            if (string.IsNullOrWhiteSpace(dir) || !InstallRegistryHelper.LooksLikeInstall(dir))
            {
                Console.Error.WriteLine("[quiet-uninstall] Could not locate NekoPlayer installation.");
                return 2;
            }

            await InstallerEngine.UninstallAsync(
                new UninstallOptions(dir, args.RemoveUserData, args.SkipRegistry),
                new Progress<InstallProgress>(),
                CancellationToken.None);

            Console.WriteLine($"[quiet-uninstall] OK dir={dir}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[quiet-uninstall] FAILED: {ex.Message}");
            return 1;
        }
    }

    private static LaunchArguments ParseArgs(string[] rawArgs)
    {
        bool selfTest = false;
        bool silent = false;
        bool uninstall = false;
        bool quiet = false;
        bool elevated = false;
        bool skipShortcuts = false;
        bool skipRegistry = false;
        bool removeData = false;
        string? dir = null;
        bool? desktop = null;
        bool? startMenu = null;

        for (int i = 0; i < rawArgs.Length; i++)
        {
            string a = rawArgs[i];
            if (a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)) selfTest = true;
            else if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            else if (a.Equals("--quiet", StringComparison.OrdinalIgnoreCase)) quiet = true;
            else if (a.Equals("--elevated", StringComparison.OrdinalIgnoreCase)) elevated = true;
            else if (a.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase)) skipShortcuts = true;
            else if (a.Equals("--no-registry", StringComparison.OrdinalIgnoreCase)) skipRegistry = true;
            else if (a.Equals("--remove-data", StringComparison.OrdinalIgnoreCase)) removeData = true;
            else if (a.Equals("--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < rawArgs.Length)
                dir = rawArgs[++i];
            else if (a.Equals("--desktop", StringComparison.OrdinalIgnoreCase) && i + 1 < rawArgs.Length)
                desktop = rawArgs[++i] == "1";
            else if (a.Equals("--startmenu", StringComparison.OrdinalIgnoreCase) && i + 1 < rawArgs.Length)
                startMenu = rawArgs[++i] == "1";
        }

        return new LaunchArguments(
            selfTest,
            silent,
            uninstall,
            quiet,
            elevated,
            skipShortcuts,
            skipRegistry,
            removeData,
            dir,
            desktop,
            startMenu);
    }
}
