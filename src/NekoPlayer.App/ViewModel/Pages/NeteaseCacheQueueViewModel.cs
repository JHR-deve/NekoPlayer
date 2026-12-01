using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public sealed class NeteaseCacheQueueItem : ObservableObject
{
    internal Music Music { get; }
    internal string Format { get; }
    internal string Quality { get; }
    private NeteaseCacheStage? _stage;

    public string Title => Music.Title;
    public string Artist => Music.Author;
    public string FormatLabel { get; private set => SetProperty(ref field, value); }
    public string SourceQuality { get; private set => SetProperty(ref field, value); } = "";
    public string Status { get; private set => SetProperty(ref field, value); } = ToolUtils.GetString("CacheJobWaiting");
    public string Transfer { get; private set => SetProperty(ref field, value); } = "";
    public string ProgressText { get; private set => SetProperty(ref field, value); } = "";
    public double Percent { get; private set => SetProperty(ref field, value); }
    public bool IsIndeterminate { get; private set => SetProperty(ref field, value); }
    public bool IsRunning { get; private set => SetProperty(ref field, value); }
    public bool HasFailed { get; private set => SetProperty(ref field, value); }
    public ICommand? RetryCommand { get; }
    public ICommand? DismissCommand { get; }

    internal NeteaseCacheQueueItem(Music music, string format, string quality, Action<NeteaseCacheQueueItem> retry,
        Action<NeteaseCacheQueueItem> dismiss) : this(music, format, quality)
    {
        RetryCommand = new RelayCommand(() => retry(this));
        DismissCommand = new RelayCommand(() => dismiss(this));
    }

    private NeteaseCacheQueueItem(Music music, string format, string quality)
    {
        Music = music;
        Format = format;
        Quality = quality;
        FormatLabel = NeteaseCacheFormats.Label(format);
    }

    internal static NeteaseCacheQueueItem Completed(Music music, string format, string quality)
        => new(music, format, quality)
        {
            Status = ToolUtils.GetString("CacheQueueCompleted"),
            SourceQuality = quality,
            Percent = 100,
        };

    internal void Start()
    {
        HasFailed = false;
        _stage = null;
        IsRunning = true;
        Update(new(NeteaseCacheStage.Resolving));
    }

    internal void Update(NeteaseCacheProgress update)
    {
        if (!IsRunning) return;
        if (_stage != update.Stage)
        {
            _stage = update.Stage;
            Status = ToolUtils.GetString(update.Stage switch
            {
                NeteaseCacheStage.Downloading => "CacheJobDownloading",
                NeteaseCacheStage.Encoding => "CacheJobEncoding",
                NeteaseCacheStage.Registering => "CacheJobRegistering",
                _ => "CacheJobResolving",
            });
        }
        if (!string.IsNullOrEmpty(update.SourceQuality)) SourceQuality = update.SourceQuality;
        if (update.OutputFormat is { } format) FormatLabel = NeteaseCacheFormats.Label(format);
        IsIndeterminate = !update.Percent.HasValue;
        Percent = update.Percent ?? 0;
        ProgressText = update.Percent is double percent ? (percent / 100).ToString("P0") : "";
        if (update.Transferred <= 0) return;
        const double bytesPerMiB = 1024 * 1024;
        Transfer = update.Total > 0
            ? $"{update.Transferred / bytesPerMiB:0.0} / {update.Total / bytesPerMiB:0.0} MiB"
            : $"{update.Transferred / bytesPerMiB:0.0} MiB";
    }

    internal void Fail(string resource)
    {
        IsRunning = false;
        HasFailed = true;
        Status = ToolUtils.GetString(resource);
    }

    internal void Wait()
    {
        IsRunning = false;
        HasFailed = false;
        _stage = null;
        Percent = 0;
        SourceQuality = "";
        FormatLabel = NeteaseCacheFormats.Label(Format);
        Transfer = "";
        ProgressText = "";
        Status = ToolUtils.GetString("CacheJobWaiting");
    }

    internal void Finish() => IsRunning = false;
}

/// <summary>在 UI 线程接收请求和发布进度，后台每次获取和转码一首。</summary>
public sealed class NeteaseCacheQueueViewModel : ObservableObject, IDisposable
{
    private readonly record struct JobKey(string Path, string Format, string Quality);

    private readonly ObservableCollection<NeteaseCacheQueueItem> _items = [];
    private readonly ObservableCollection<NeteaseCacheQueueItem> _completed = [];
    private readonly Dictionary<string, NeteaseCacheQueueItem> _completedByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<JobKey, NeteaseCacheQueueItem> _jobs = [];
    private readonly Queue<NeteaseCacheQueueItem> _waiting = [];
    private readonly AppViewModel _app;
    private readonly NeteaseCacheService _cache;
    private readonly ApplicationTasks _lifetime;
    private readonly ILogger<NeteaseCacheQueueViewModel> _logger;
    private bool _working;
    private bool _historyActive;
    private DispatcherQueueTimer? _noticeTimer;
    private string _noticeTitle = "";
    private string _noticeMessage = "";

    public ReadOnlyObservableCollection<NeteaseCacheQueueItem> Items { get; }
    public ReadOnlyObservableCollection<NeteaseCacheQueueItem> CompletedItems { get; }
    public bool IsEmpty => _items.Count == 0;
    public bool IsCompletedEmpty => _completed.Count == 0;
    public ICommand OpenFolderCommand { get; }

    internal NeteaseCacheQueueViewModel(AppViewModel app, NeteaseCacheService cache, ApplicationTasks lifetime,
        LibraryNavigationService navigation, ILogger<NeteaseCacheQueueViewModel> logger)
    {
        _app = app;
        _cache = cache;
        _lifetime = lifetime;
        _logger = logger;
        Items = new(_items);
        CompletedItems = new(_completed);
        OpenFolderCommand = new RelayCommand(navigation.ShowNeteaseCacheFolder);
    }

    internal void ActivateHistory()
    {
        if (_historyActive) return;
        _historyActive = true;
        _app.SongsSourceChanged += RefreshCompleted;
        RefreshCompleted(verifyFiles: true);
    }

    internal void DeactivateHistory()
    {
        if (!_historyActive) return;
        _historyActive = false;
        _app.SongsSourceChanged -= RefreshCompleted;
    }

    private void RefreshCompleted() => RefreshCompleted(verifyFiles: false);

    private void RefreshCompleted(bool verifyFiles)
    {
        var removed = new HashSet<string>(_completedByPath.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var song in _app.SongsSource)
        {
            if (song.IsRemote || !song.HasNeteaseCache || song.IsMissing || song.IsDetached) continue;
            bool existsInHistory = _completedByPath.ContainsKey(song.Path);
            if ((verifyFiles || !existsInHistory) && !File.Exists(song.Path)) continue;
            if (existsInHistory)
            {
                removed.Remove(song.Path);
                continue;
            }

            string format = Path.GetExtension(song.Path).TrimStart('.').ToLowerInvariant();
            if (!NeteaseCacheFormats.IsSupported(format)) continue;
            string name = Path.GetFileNameWithoutExtension(song.Path);
            int separator = name.IndexOf('-');
            string quality = separator < 0 ? "" : name[(separator + 1)..];
            if (quality.EndsWith(NeteaseCacheService.VerifiedLosslessSuffix, StringComparison.Ordinal))
                quality = quality[..^NeteaseCacheService.VerifiedLosslessSuffix.Length];
            var item = NeteaseCacheQueueItem.Completed(song, format, quality);
            _completedByPath.Add(song.Path, item);
            _completed.Insert(0, item);
        }

        foreach (var path in removed)
            if (_completedByPath.Remove(path, out var item)) _completed.Remove(item);
        OnPropertyChanged(nameof(IsCompletedEmpty));
    }

    internal void Enqueue(Music? music)
    {
        if (music is not null) Enqueue([music]);
    }

    internal void Enqueue(IEnumerable<Music> selection)
    {
        if (!_app.CanPublishState) return;
        var settings = _app.State.Preferences.General;
        string format = settings.NeteaseCacheFormat;
        string quality = settings.NeteaseCacheQuality;
        bool accepted = false;
        foreach (var music in selection)
        {
            if (!NeteaseCacheService.CanCache(music)) continue;
            var key = new JobKey(music.Path, format, quality);
            if (!_jobs.TryGetValue(key, out var item))
            {
                item = new(music, format, quality, Retry, Dismiss);
                _jobs.Add(key, item);
                _items.Add(item);
            }
            else if (!item.HasFailed)
            {
                continue;
            }
            item.Wait();
            _waiting.Enqueue(item);
            accepted = true;
        }

        if (!accepted) return;
        OnPropertyChanged(nameof(IsEmpty));
        ShowEnqueueNotice();
        EnsureWorker();
    }

    private void ShowEnqueueNotice()
    {
        _noticeTitle = ToolUtils.GetString("CacheQueueTitle");
        _noticeMessage = ToolUtils.GetString("CacheQueueAdded");
        _app.InfoBarTitle = _noticeTitle;
        _app.InfoBarMessage = _noticeMessage;
        _app.InfoBarIsOpen = true;
        if (_noticeTimer is null)
        {
            _noticeTimer = App.MainWindow.DispatcherQueue.CreateTimer();
            _noticeTimer.Interval = TimeSpan.FromSeconds(3);
            _noticeTimer.IsRepeating = false;
            _noticeTimer.Tick += DismissEnqueueNotice;
        }
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void DismissEnqueueNotice(DispatcherQueueTimer sender, object args)
    {
        if (_app.CanPublishState && _app.InfoBarTitle == _noticeTitle && _app.InfoBarMessage == _noticeMessage)
            _app.InfoBarIsOpen = false;
    }

    public void Dispose()
    {
        DeactivateHistory();
        if (_noticeTimer is null) return;
        _noticeTimer.Stop();
        _noticeTimer.Tick -= DismissEnqueueNotice;
        _noticeTimer = null;
    }

    private void Retry(NeteaseCacheQueueItem item)
    {
        if (!item.HasFailed || !_app.CanPublishState) return;
        item.Wait();
        _waiting.Enqueue(item);
        EnsureWorker();
    }

    private void Dismiss(NeteaseCacheQueueItem item)
    {
        if (item.HasFailed) Remove(item);
    }

    private void Remove(NeteaseCacheQueueItem item)
    {
        _jobs.Remove(new(item.Music.Path, item.Format, item.Quality));
        _items.Remove(item);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void EnsureWorker()
    {
        if (_working) return;
        _working = true;
        _ = RunWorkerAsync();
    }

    private async Task RunWorkerAsync()
    {
        try { await _lifetime.RunAsync(DrainAsync); }
        catch (Exception exception) { _logger.LogError(exception, "缓存队列异常退出"); }
        finally
        {
            _working = false;
            if (_waiting.Count > 0 && _app.CanPublishState) EnsureWorker();
        }
    }

    private async Task DrainAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _waiting.TryDequeue(out var item))
        {
            try
            {
                item.Start();
                var progress = new Progress<NeteaseCacheProgress>(item.Update);
                var cached = await _cache.CacheAsync(item.Music, item.Format, item.Quality, progress, token);
                if (token.IsCancellationRequested) return;
                if (cached is null)
                {
                    item.Fail("NeteaseCacheUnavailable");
                    continue;
                }

                if (_app.FindById(cached.Id) is { } existing)
                    existing.IsMissing = false;
                else
                    _app.AppendSongsBatch([cached]);
                _app.NotifySongsSourceChanged();
                item.Finish();
                Remove(item);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                _logger.LogWarning("网易云缓存失败: MusicId={MusicId}, ErrorType={ErrorType}",
                    item.Music.Id, exception.GetType().Name);
                if (!token.IsCancellationRequested) item.Fail("NeteaseCacheFailed");
            }
        }
    }
}
