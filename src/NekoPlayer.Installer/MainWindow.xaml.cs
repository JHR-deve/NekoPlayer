using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace NekoPlayer.Installer;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int DwmwaBorderColor = 34;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly LaunchArguments _launchArgs;
    private readonly PayloadDescriptor? _descriptor;
    private readonly PayloadMetadata? _metadata;
    private readonly Brush _limeBrush;
    private readonly Brush _dimDotBrush;
    private readonly Brush _mutedBrush;
    private readonly Brush _dangerBrush;
    private readonly Brush _warningBrush;
    private readonly Brush _emeraldNoticeBrush;

    private string _uninstallTargetDir = string.Empty;
    private PathValidationResult? _currentValidation;
    private string _installedTargetDir = string.Empty;
    private bool _isUninstallingMode;
    private bool _isBusy;

    public MainWindow(LaunchArguments launchArgs)
    {
        _launchArgs = launchArgs;
        InitializeComponent();

        _limeBrush = (Brush)FindResource("AccentLimeBrush");
        _dimDotBrush = new SolidColorBrush(Color.FromRgb(0x42, 0x46, 0x52));
        _mutedBrush = (Brush)FindResource("TextMutedBrush");
        _dangerBrush = (Brush)FindResource("DangerRedBrush");
        _warningBrush = (Brush)FindResource("WarningAmberBrush");
        _emeraldNoticeBrush = new SolidColorBrush(Color.FromRgb(0x9E, 0xE8, 0x38));

        SourceInitialized += (_, _) => ApplyWindowChromeAttributes();

        bool embedded = PayloadArchive.TryOpenDescriptor(out _descriptor);
        if (embedded && _descriptor is not null)
        {
            _metadata = PayloadArchive.ReadMetadata(_descriptor);
            VersionPillText.Text = _metadata.VersionTag;
        }

        if (_launchArgs.Uninstall || !embedded)
        {
            EnterUninstallMode();
            return;
        }

        InitializeConfigurePage();

        if (_launchArgs.Elevated && !string.IsNullOrWhiteSpace(_launchArgs.Directory))
        {
            InstallPathTextBox.Text = _launchArgs.Directory;
            DesktopShortcutCheckBox.IsChecked = _launchArgs.DesktopShortcut ?? true;
            StartMenuShortcutCheckBox.IsChecked = _launchArgs.StartMenuShortcut ?? true;
            Loaded += async (_, _) => await StartInstallAsync();
        }
    }

    private void ApplyWindowChromeAttributes()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        int corner = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        int borderColor = 0x003B322F; // #2F323B in COLORREF (0x00BBGGRR)
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    private void InitializeConfigurePage()
    {
        var existing = InstallRegistryHelper.DetectExisting();
        string initialDir = existing?.InstallDirectory ?? InstallRegistryHelper.DefaultInstallDirectory;
        InstallPathTextBox.Text = initialDir;
        UpdatePathValidation();
    }

    private void EnterUninstallMode()
    {
        _isUninstallingMode = true;
        Title = "NekoPlayer 卸载程序";
        WindowTitleText.Text = "NekoPlayer 卸载程序";

        string? detectedDir = _launchArgs.Directory;
        if (string.IsNullOrWhiteSpace(detectedDir))
        {
            string? selfDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (InstallRegistryHelper.LooksLikeInstall(selfDir))
                detectedDir = selfDir;
            else
                detectedDir = InstallRegistryHelper.DetectExisting()?.InstallDirectory;
        }

        if (string.IsNullOrWhiteSpace(detectedDir) || !InstallRegistryHelper.LooksLikeInstall(detectedDir))
        {
            ShowError("未检测到可卸载的安装目录", "未能定位到已安装的 NekoPlayer 目录。如果已被手动删除，可直接关闭此窗口。", allowBack: false);
            return;
        }

        _uninstallTargetDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(detectedDir));
        UninstallPathText.Text = $"将从以下目录卸载：{ShortenPath(_uninstallTargetDir, 44)}";
        RemoveUserDataCheckBox.IsChecked = _launchArgs.RemoveUserData;

        ShowPage(UninstallPage);

        if (_launchArgs.Elevated)
        {
            Loaded += async (_, _) => await StartUninstallAsync();
        }
    }

    private void UpdatePathValidation()
    {
        if (_metadata is null) return;
        var result = InstallerEngine.ValidateInstallDirectory(
            InstallPathTextBox.Text,
            _metadata.TotalUncompressedBytes,
            _metadata.VersionTag);
        _currentValidation = result;

        string reqText = InstallerEngine.FormatSize(_metadata.TotalUncompressedBytes);
        string freeText = result.FreeBytes > 0 ? InstallerEngine.FormatSize(result.FreeBytes) : "--";
        SpaceInfoText.Text = $"所需空间 {reqText} · 可用 {freeText}";

        if (!result.IsValid)
        {
            SpaceInfoText.Foreground = _dangerBrush;
            PathNoticeText.Foreground = _dangerBrush;
            PathNoticeText.Text = result.ErrorMessage ?? "路径无效";
            PathNoticeText.Visibility = Visibility.Visible;
            InstallPrimaryButton.IsEnabled = false;
            InstallPrimaryButton.Content = "立即安装";
            VersionPillText.Text = _metadata.VersionTag;
            return;
        }

        SpaceInfoText.Foreground = _mutedBrush;
        InstallPrimaryButton.IsEnabled = true;

        if (result.IsUpgrade)
        {
            string existingLabel = string.IsNullOrEmpty(result.ExistingVersion) ? "旧版本" : $"v{result.ExistingVersion}";
            VersionPillText.Text = result.IsSameVersion
                ? $"{_metadata.VersionTag} · 修复"
                : $"{existingLabel} → {_metadata.VersionTag}";
            HeroSubtitleText.Text = result.IsSameVersion
                ? "已安装当前版本 · 可修复或重新安装"
                : "升级安装将保留歌单、设置与本地缓存";
            InstallPrimaryButton.Content = result.IsSameVersion ? "重新安装" : "立即升级";
            PathNoticeText.Foreground = result.RequiresElevation ? _warningBrush : _emeraldNoticeBrush;
            PathNoticeText.Text = result.RequiresElevation
                ? "检测到已安装版本；写入此系统目录需要管理员权限。"
                : "检测到已安装的 NekoPlayer，将保留个人数据并更新程序组件。";
            PathNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            VersionPillText.Text = _metadata.VersionTag;
            HeroSubtitleText.Text = "现代桌面音乐播放器";
            InstallPrimaryButton.Content = "立即安装";
            if (result.RequiresElevation)
            {
                PathNoticeText.Foreground = _warningBrush;
                PathNoticeText.Text = "所选目录需要管理员权限，点击安装后将弹出系统授权确认。";
                PathNoticeText.Visibility = Visibility.Visible;
            }
            else
            {
                PathNoticeText.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        Close();
    }

    private void InstallPathTextBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePathValidation();

    private void BrowsePathButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 NekoPlayer 安装目录",
            Multiselect = false,
        };

        string current = InstallPathTextBox.Text.Trim();
        if (Directory.Exists(current))
            dialog.InitialDirectory = current;
        else if (Directory.GetParent(current) is { Exists: true } parent)
            dialog.InitialDirectory = parent.FullName;

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        string chosen = Path.TrimEndingDirectorySeparator(dialog.FolderName);
        if (!Path.GetFileName(chosen).Equals("NekoPlayer", StringComparison.OrdinalIgnoreCase) &&
            !InstallRegistryHelper.LooksLikeInstall(chosen))
        {
            chosen = Path.Combine(chosen, "NekoPlayer");
        }
        InstallPathTextBox.Text = chosen;
    }

    private void LicenseLink_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(LicenseBodyText.Text))
            LicenseBodyText.Text = InstallerEngine.ReadEmbeddedLicenseText();
        ModalOverlay.Visibility = Visibility.Visible;
        LicenseModal.Visibility = Visibility.Visible;
        RunningAppModal.Visibility = Visibility.Collapsed;
    }

    private void CloseLicenseModal_Click(object sender, RoutedEventArgs e)
    {
        LicenseModal.Visibility = Visibility.Collapsed;
        ModalOverlay.Visibility = Visibility.Collapsed;
    }

    private async void InstallPrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        UpdatePathValidation();
        if (_currentValidation is not { IsValid: true } v || _descriptor is null)
            return;

        var options = new InstallOptions(
            v.NormalizedPath,
            DesktopShortcutCheckBox.IsChecked == true,
            StartMenuShortcutCheckBox.IsChecked == true);

        if (v.RequiresElevation)
        {
            if (InstallerEngine.TryRelaunchElevated(options))
                Close();
            else
                ShowError("未获取管理员权限", "无法在所选的系统受保护目录写入文件。你可以授予管理员权限重试，或改选用户目录安装。", allowBack: true);
            return;
        }

        if (ProcessControlHelper.HasRunningAppInstances(v.NormalizedPath))
        {
            ModalOverlay.Visibility = Visibility.Visible;
            RunningAppModal.Visibility = Visibility.Visible;
            LicenseModal.Visibility = Visibility.Collapsed;
            return;
        }

        await StartInstallAsync();
    }

    private void CancelRunningPrompt_Click(object sender, RoutedEventArgs e)
    {
        RunningAppModal.Visibility = Visibility.Collapsed;
        ModalOverlay.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmCloseAndContinue_Click(object sender, RoutedEventArgs e)
    {
        RunningAppModal.Visibility = Visibility.Collapsed;
        ModalOverlay.Visibility = Visibility.Collapsed;
        if (_isUninstallingMode)
            await StartUninstallAsync();
        else
            await StartInstallAsync();
    }

    private async Task StartInstallAsync()
    {
        if (_descriptor is null || _currentValidation is not { IsValid: true } v)
            return;

        _isBusy = true;
        CloseButton.IsEnabled = false;
        _installedTargetDir = v.NormalizedPath;

        ProgressHeadingText.Text = v.IsUpgrade && !v.IsSameVersion
            ? "正在升级 NekoPlayer"
            : "正在安装 NekoPlayer";
        UpdateProgressUi(new InstallProgress(2, "正在准备安装...", 0));
        ShowPage(ProgressPage);

        var options = new InstallOptions(
            v.NormalizedPath,
            DesktopShortcutCheckBox.IsChecked == true,
            StartMenuShortcutCheckBox.IsChecked == true);

        var progress = new Progress<InstallProgress>(UpdateProgressUi);

        try
        {
            string installedSlot = await Task.Run(() => InstallerEngine.InstallAsync(
                _descriptor,
                options,
                progress,
                CancellationToken.None));

            CompleteHeadingText.Text = v.IsUpgrade && !v.IsSameVersion ? "升级完成" : "安装完成";
            CompletePathText.Text = v.IsUpgrade && !v.IsSameVersion && !string.IsNullOrEmpty(v.ExistingVersion)
                ? $"v{v.ExistingVersion} → {installedSlot} · 已安装至 {ShortenPath(v.NormalizedPath, 38)}"
                : $"已安装至 {ShortenPath(v.NormalizedPath, 42)}";
            LaunchOnFinishCheckBox.Visibility = Visibility.Visible;
            LaunchOnFinishCheckBox.IsChecked = true;
            CompletePrimaryButton.Content = "开始使用";
            ShowPage(CompletePage);
        }
        catch (Exception ex)
        {
            ShowError("安装过程中发生错误", $"{ex.Message}\n\n已安全清理临时文件，不会影响现有数据。", allowBack: true);
        }
        finally
        {
            _isBusy = false;
            CloseButton.IsEnabled = true;
        }
    }

    private async void UninstallConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_uninstallTargetDir)) return;

        bool needsElevation = !InstallerEngine.IsCurrentProcessElevated() &&
                              InstallRegistryHelper.RequiresMachineScope(_uninstallTargetDir);
        var options = new UninstallOptions(_uninstallTargetDir, RemoveUserDataCheckBox.IsChecked == true);

        if (needsElevation)
        {
            if (InstallerEngine.TryRelaunchUninstallElevated(options))
                Close();
            else
                ShowError("需要管理员权限", "NekoPlayer 安装在系统受保护目录，卸载需要管理员权限。", allowBack: true);
            return;
        }

        if (ProcessControlHelper.HasRunningAppInstances(_uninstallTargetDir))
        {
            ModalOverlay.Visibility = Visibility.Visible;
            RunningAppModal.Visibility = Visibility.Visible;
            LicenseModal.Visibility = Visibility.Collapsed;
            return;
        }

        await StartUninstallAsync();
    }

    private async Task StartUninstallAsync()
    {
        _isBusy = true;
        CloseButton.IsEnabled = false;
        ProgressHeadingText.Text = "正在卸载 NekoPlayer";
        UpdateProgressUi(new InstallProgress(8, "正在准备卸载...", 0));
        ShowPage(ProgressPage);

        var options = new UninstallOptions(_uninstallTargetDir, RemoveUserDataCheckBox.IsChecked == true);
        var progress = new Progress<InstallProgress>(UpdateProgressUi);

        try
        {
            await Task.Run(() => InstallerEngine.UninstallAsync(options, progress, CancellationToken.None));
            CompleteHeadingText.Text = "卸载完成";
            CompletePathText.Text = RemoveUserDataCheckBox.IsChecked == true
                ? "已移除 NekoPlayer 程序文件与本地缓存数据"
                : "已移除 NekoPlayer 程序文件（个人歌单与设置已保留）";
            LaunchOnFinishCheckBox.Visibility = Visibility.Collapsed;
            LaunchOnFinishCheckBox.IsChecked = false;
            CompletePrimaryButton.Content = "完成";
            ShowPage(CompletePage);
        }
        catch (Exception ex)
        {
            ShowError("卸载未完全成功", ex.Message, allowBack: true);
        }
        finally
        {
            _isBusy = false;
            CloseButton.IsEnabled = true;
        }
    }

    private void CompletePrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUninstallingMode && LaunchOnFinishCheckBox.IsChecked == true && !string.IsNullOrEmpty(_installedTargetDir))
            InstallerEngine.LaunchInstalledApp(_installedTargetDir);
        Close();
    }

    private void ErrorBackButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(_isUninstallingMode ? UninstallPage : ConfigurePage);
    }

    private void UpdateProgressUi(InstallProgress state)
    {
        double clamped = Math.Clamp(state.Percent, 0, 100);
        ProgressPercentText.Text = $"{Math.Round(clamped):0}%";
        ProgressStatusText.Text = state.StatusText;
        ProgressFillBar.Width = 360.0 * (clamped / 100.0);

        StageDot0.Fill = state.StageIndex >= 0 ? _limeBrush : _dimDotBrush;
        StageDot1.Fill = state.StageIndex >= 1 ? _limeBrush : _dimDotBrush;
        StageDot2.Fill = state.StageIndex >= 2 ? _limeBrush : _dimDotBrush;
    }

    private void ShowError(string heading, string detail, bool allowBack)
    {
        ErrorHeadingText.Text = heading;
        ErrorDetailText.Text = detail;
        ErrorBackButton.Visibility = allowBack ? Visibility.Visible : Visibility.Collapsed;
        ShowPage(ErrorPage);
    }

    private void ShowPage(UIElement target)
    {
        ConfigurePage.Visibility = ReferenceEquals(target, ConfigurePage) ? Visibility.Visible : Visibility.Collapsed;
        ProgressPage.Visibility = ReferenceEquals(target, ProgressPage) ? Visibility.Visible : Visibility.Collapsed;
        CompletePage.Visibility = ReferenceEquals(target, CompletePage) ? Visibility.Visible : Visibility.Collapsed;
        UninstallPage.Visibility = ReferenceEquals(target, UninstallPage) ? Visibility.Visible : Visibility.Collapsed;
        ErrorPage.Visibility = ReferenceEquals(target, ErrorPage) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ShortenPath(string path, int maxLength)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLength) return path;
        int tailKeep = Math.Max(14, maxLength - 12);
        return string.Concat(path.AsSpan(0, 9), "...", path.AsSpan(path.Length - tailKeep));
    }
}
