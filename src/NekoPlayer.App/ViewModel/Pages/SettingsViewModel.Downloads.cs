using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public partial class SettingsViewModel
{
    private int _cacheStatsRevision;
    public string DownloadDirectory => State.Preferences.General.NeteaseCacheFolder;
    [ObservableProperty] private string downloadUsage = "—";
    [ObservableProperty] private string coverUsage = "—";
    [ObservableProperty] private string memoryUsage = "—";
    [ObservableProperty] private string diskUsage = "—";
    [ObservableProperty] private double diskUsedPercent;
    [ObservableProperty] private string cacheStatus = "";

    [RelayCommand]
    private async Task ChangeDownloadDirectoryAsync()
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(App.MainWindow.AppWindow.Id);
            var picked = await picker.PickSingleFolderAsync();
            if (picked is null) return;
            // Keep a dedicated directory even when the user selects a drive or general music folder.
            string directory = string.Equals(Path.GetFileName(picked.Path), "NeteaseCache", StringComparison.OrdinalIgnoreCase)
                ? picked.Path : Path.Combine(picked.Path, "NeteaseCache");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
                using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    1, FileOptions.DeleteOnClose);
                stream.WriteByte(0);
            });
            // Preserve old roots before switching: a download already running may finish there.
            State.Preferences.General.NeteaseCacheLocations = AppPaths.NeteaseCacheDirectories;
            State.Preferences.General.NeteaseCacheFolder = directory;
            AppPaths.SetNeteaseCacheDirectories(directory, State.Preferences.General.NeteaseCacheLocations);
            await App.Services.GetRequiredService<MusicDatabaseService>().SaveSettingAsync(throwOnError: true);
            App.Services.GetRequiredService<FolderViewModel>().RefreshFolders();
            OnPropertyChanged(nameof(DownloadDirectory));
            await RefreshCacheStatsAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            CacheStatus = ToolUtils.GetString("CacheActionFailed");
            App.GetLogger<SettingsViewModel>().LogWarning(ex, "Changing download directory failed");
        }
    }

    [RelayCommand]
    private async Task OpenDownloadDirectoryAsync()
    {
        try
        {
            Directory.CreateDirectory(DownloadDirectory);
            await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(DownloadDirectory));
        }
        catch (Exception ex)
        {
            CacheStatus = ToolUtils.GetString("CacheActionFailed");
            App.GetLogger<SettingsViewModel>().LogWarning(ex, "Opening download directory failed");
        }
    }

    [RelayCommand]
    private void ShowDownloadsInLibrary() => App.Services.GetRequiredService<LibraryNavigationService>().ShowNeteaseCacheFolder();

    [RelayCommand]
    private async Task RefreshCacheStatsAsync(CancellationToken token)
    {
        int revision = ++_cacheStatsRevision;
        string[] roots = AppPaths.NeteaseCacheDirectories;
        string current = DownloadDirectory;
        string covers = State.Preferences.MusicCoverCache;
        CacheStatus = "";
        try
        {
            var result = await Task.Run(() =>
            {
                long downloads = 0;
                foreach (string root in roots)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Directory.Exists(root)) continue;
                    var options = new EnumerationOptions { AttributesToSkip = System.IO.FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                    foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        try { downloads += file.Length; }
                        catch (FileNotFoundException) { }
                    }
                }
                long coverBytes = CacheSizeCalculator.GetCoverSize(covers);
                using var process = Process.GetCurrentProcess();
                var drive = new DriveInfo(Path.GetPathRoot(current)!);
                return (downloads, coverBytes, memory: process.WorkingSet64,
                    total: drive.TotalSize, free: drive.AvailableFreeSpace);
            }, token);
            token.ThrowIfCancellationRequested();
            if (revision != _cacheStatsRevision) return;
            DownloadUsage = CacheSizeCalculator.FormatSize(result.downloads);
            CoverUsage = CacheSizeCalculator.FormatSize(result.coverBytes);
            MemoryUsage = $"{CacheSizeCalculator.FormatSize(result.memory)} · {ToolUtils.GetString("DecodedCoverMemory")}: {CacheSizeCalculator.FormatSize(CoverLoadQueue.MemoryBytes)} / {CacheSizeCalculator.FormatSize(CoverLoadQueue.MemoryLimitBytes)}";
            DiskUsage = string.Format(ToolUtils.GetString("CacheDiskUsage"),
                CacheSizeCalculator.FormatSize(result.total), CacheSizeCalculator.FormatSize(result.free));
            DiskUsedPercent = result.total > 0 ? 100.0 * (result.total - result.free) / result.total : 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (revision == _cacheStatsRevision) CacheStatus = ToolUtils.GetString("CacheActionFailed");
            App.GetLogger<SettingsViewModel>().LogWarning(ex, "Reading cache statistics failed");
        }
    }
}
