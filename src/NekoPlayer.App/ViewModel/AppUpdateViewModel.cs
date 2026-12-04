using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using System;
using System.Globalization;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.State;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public partial class AppUpdateViewModel : ObservableObject
{
    private readonly AppUpdateService _updateService;
    private readonly AppState _state;
    private AppUpdateSnapshot _snapshot;

    public AppUpdateViewModel(AppUpdateService updateService, AppState state, ShutdownCoordinator shutdown)
    {
        _updateService = updateService;
        _state = state;
        _snapshot = updateService.CurrentSnapshot;

        _updateService.SnapshotChanged += OnSnapshotChanged;
        _state.Preferences.PropertyChanged += OnPreferencesChanged;
        shutdown.RegisterCleanup(() =>
        {
            _updateService.SnapshotChanged -= OnSnapshotChanged;
            _state.Preferences.PropertyChanged -= OnPreferencesChanged;
        });
    }

    public string CurrentVersionTag => _updateService.CurrentVersionTag;
    public AppUpdateStatus Status => _snapshot.Status;
    public bool IsChecking => _snapshot.Status == AppUpdateStatus.Checking;
    public bool IsDownloading => _snapshot.Status == AppUpdateStatus.Downloading;
    public bool IsPreparingInstall => _snapshot.Status == AppUpdateStatus.PreparingInstall;
    public bool IsDownloadingOrPreparing => IsDownloading || IsPreparingInstall;
    public bool IsBusy => IsChecking || IsDownloadingOrPreparing;
    public bool CanCheckUpdates => !IsBusy;
    public bool IsUpToDate => _snapshot.Status == AppUpdateStatus.UpToDate;
    public bool HasError => !string.IsNullOrWhiteSpace(_snapshot.ErrorMessage);
    public string ErrorMessage => _snapshot.ErrorMessage;
    public bool HasUpdate => _snapshot.LatestRelease is { } r
        && AppVersionComparer.IsNewer(r.NormalizedVersion, _snapshot.CurrentVersion);
    public bool CanSelfUpdate => _snapshot.CanSelfUpdate;

    public string LatestVersionTag => _snapshot.LatestRelease?.VersionTag ?? string.Empty;
    public string LatestReleaseTitle => _snapshot.LatestRelease?.Title ?? string.Empty;
    public string LatestReleaseNotes => _snapshot.LatestRelease?.ReleaseNotes ?? string.Empty;
    public string VersionTransitionText => HasUpdate
        ? $"v{_snapshot.CurrentVersion} → {LatestVersionTag}"
        : CurrentVersionTag;

    public string LatestPublishedText
    {
        get
        {
            if (_snapshot.LatestRelease?.PublishedAt is not { } dt) return string.Empty;
            string date = dt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture);
            return string.Format(ToolUtils.GetString("UpdatePublishedFormat"), date);
        }
    }

    public string LatestAssetSizeText
    {
        get
        {
            long bytes = _snapshot.LatestRelease?.AssetSizeBytes ?? 0;
            if (bytes <= 0) return string.Empty;
            return FormatSize(bytes);
        }
    }

    private static string FormatSize(long bytes) => $"{bytes / (1024.0 * 1024.0):F1} MiB";

    public string PrimaryActionText => CanSelfUpdate
        ? ToolUtils.GetString("UpdateDownloadAndInstall")
        : ToolUtils.GetString("UpdateOpenGitHubRelease");

    public double DownloadProgress => _snapshot.DownloadProgress;
    public bool IsDownloadIndeterminate => IsPreparingInstall || (IsDownloading && _snapshot.TotalBytes <= 0);

    public string DownloadProgressText
    {
        get
        {
            if (IsPreparingInstall)
                return ToolUtils.GetString("UpdatePreparingInstall");
            if (!IsDownloading)
                return string.Empty;
            string downloaded = FormatSize(_snapshot.DownloadedBytes);
            if (_snapshot.TotalBytes > 0)
            {
                string total = FormatSize(_snapshot.TotalBytes);
                return $"{downloaded} / {total} ({_snapshot.DownloadProgress:0}%)";
            }
            return downloaded;
        }
    }

    public string LastCheckedText
    {
        get
        {
            if (_snapshot.LastCheckedAt is not { } dt) return string.Empty;
            return string.Format(ToolUtils.GetString("UpdateLastCheckedFormat"),
                dt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture));
        }
    }

    public string StatusGlyph => _snapshot.Status switch
    {
        AppUpdateStatus.UpdateAvailable or AppUpdateStatus.Downloading or AppUpdateStatus.PreparingInstall => "\uE896",
        AppUpdateStatus.UpToDate => "\uE73E",
        AppUpdateStatus.Error => "\uE7BA",
        _ => "\uE895",
    };

    public string StatusTitle => _snapshot.Status switch
    {
        AppUpdateStatus.Checking => ToolUtils.GetString("UpdateChecking"),
        AppUpdateStatus.UpdateAvailable => string.Format(ToolUtils.GetString("UpdateAvailableTitle"), LatestVersionTag),
        AppUpdateStatus.Downloading => ToolUtils.GetString("UpdateDownloading"),
        AppUpdateStatus.PreparingInstall => ToolUtils.GetString("UpdatePreparingInstall"),
        AppUpdateStatus.UpToDate => ToolUtils.GetString("UpdateUpToDate"),
        AppUpdateStatus.Error => ToolUtils.GetString("UpdateErrorTitle"),
        _ => string.Format(ToolUtils.GetString("UpdateCurrentVersionFormat"), CurrentVersionTag),
    };

    public string StatusSubtitle
    {
        get
        {
            if (IsChecking) return ToolUtils.GetString("UpdateCheckingSubtitle");
            if (IsDownloading || IsPreparingInstall) return DownloadProgressText;
            if (HasUpdate)
            {
                string title = string.IsNullOrWhiteSpace(LatestReleaseTitle) ? LatestVersionTag : LatestReleaseTitle;
                return $"{VersionTransitionText} · {title}";
            }
            if (IsUpToDate)
            {
                string baseText = ToolUtils.GetString("UpdateUpToDateSubtitle");
                return string.IsNullOrEmpty(LastCheckedText) ? baseText : $"{baseText} · {LastCheckedText}";
            }
            if (HasError) return ErrorMessage;
            return string.IsNullOrEmpty(LastCheckedText)
                ? ToolUtils.GetString("UpdateIdleSubtitle")
                : LastCheckedText;
        }
    }

    public bool IsPushBannerVisible => _snapshot.IsPushBannerVisible && HasUpdate;
    public string PushBannerSummary => HasUpdate
        ? string.IsNullOrWhiteSpace(LatestReleaseTitle) || string.Equals(LatestReleaseTitle, LatestVersionTag, StringComparison.OrdinalIgnoreCase)
            ? VersionTransitionText
            : $"{VersionTransitionText} · {LatestReleaseTitle}"
        : string.Empty;

    public bool AutoCheckUpdates
    {
        get => _state.Preferences.General.AutoCheckUpdates;
        set
        {
            if (_state.Preferences.General.AutoCheckUpdates == value) return;
            _state.Preferences.General.AutoCheckUpdates = value;
        }
    }

    private void OnPreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GeneralPreferencesState.AutoCheckUpdates))
            DispatchNotify(() => OnPropertyChanged(nameof(AutoCheckUpdates)));
    }

    private void OnSnapshotChanged(AppUpdateSnapshot snapshot)
    {
        DispatchNotify(() =>
        {
            _snapshot = snapshot;
            OnPropertyChanged(string.Empty);
        });
    }

    private static void DispatchNotify(Action action)
    {
        DispatcherQueue? dq = App.MainWindow?.DispatcherQueue;
        if (dq is null || dq.HasThreadAccess)
            action();
        else
            dq.TryEnqueue(() => action());
    }

    [RelayCommand]
    private Task CheckForUpdatesAsync() => _updateService.CheckForUpdatesAsync(manual: true);

    [RelayCommand]
    private Task DownloadOrOpenReleaseAsync() => _updateService.DownloadAndInstallAsync();

    [RelayCommand]
    private void CancelDownload() => _updateService.CancelDownload();

    [RelayCommand]
    private void SkipVersion() => _updateService.SkipLatestVersion();

    [RelayCommand]
    private void DismissBanner() => _updateService.DismissBanner();

    [RelayCommand]
    private Task OpenReleasePageAsync() => _updateService.OpenReleasePageAsync(_snapshot.LatestRelease?.HtmlUrl);
}
