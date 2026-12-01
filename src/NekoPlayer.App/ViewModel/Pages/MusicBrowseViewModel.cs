using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Reader;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.View;
using WinUIMusicPlayer.View.SubView;
using ZLinq;
using static WinUIMusicPlayer.Utils.ToolUtils;

namespace WinUIMusicPlayer.ViewModel
{
    public partial class MusicBrowseViewModel : ObservableObject, IDisposable
    {
        public MusicSourceFilterViewModel SourceFilter => App.Services.GetRequiredService<MusicSourceFilterViewModel>();
        public SongListViewModel SongListVM => App.Services.GetRequiredService<SongListViewModel>();

        public string GreetingDateText { get; private set => SetProperty(ref field, value); } = FormatGreetingDate(DateTime.Now);
        public string GreetingText { get; private set => SetProperty(ref field, value); } = FormatGreetingText(DateTime.Now);

        public void RefreshGreeting()
        {
            var now = DateTime.Now;
            GreetingDateText = FormatGreetingDate(now);
            GreetingText = FormatGreetingText(now);
        }

        private static string FormatGreetingDate(DateTime now)
        {
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            return $"{now.ToString("M", culture)} {now.ToString("dddd", culture)}";
        }

        private static string FormatGreetingText(DateTime now)
        {
            int hour = now.Hour;
            string key = hour switch
            {
                >= 5 and < 11 => "GreetingMorning",
                >= 11 and < 14 => "GreetingNoon",
                >= 14 and < 18 => "GreetingAfternoon",
                _ => "GreetingEvening"
            };
            return ToolUtils.GetString(key);
        }

        public Visibility SongViewToggleVisibility => SelectedPageTag == "song" ? Visibility.Visible : Visibility.Collapsed;

        public string SelectedPageTag
        {
            get => field;
            set
            {
                // 兼容旧入口调用，目录页已提升为主侧栏导航。
                if (value == "folder") { _navigation.ShowFolders(); return; }
                if (value is not ("song" or "album" or "artist" or "favourite")) return;
                if (SetProperty(ref field, value))
                {
                    OnPropertyChanged(nameof(SongViewToggleVisibility));
                    NavigateSelectedPage();
                }
            }
        } = string.Empty;
        public BassPlayerCommandService MusicPlaybackService { get; set; }
        private SystemMediaControlsService SystemMediaControlsService { get; set; }
        private readonly LibraryNavigationService _navigation;
        private readonly PlaybackCoordinator _coordinator;
        private readonly CoverPresentationService _covers;
        private bool _disposed;
        private ILogger<MusicBrowseViewModel> _logger;

        private static readonly DispatcherQueueHandler _clearUILyrics = static () =>
            App.Services.GetRequiredService<MusicBrowseViewModel>().AppViewModel.UILyrics = [];
        public PlaybackCommands Playback { get; }
        public AppViewModel AppViewModel { get; }
        public WinUIMusicPlayer.State.AppState State => AppViewModel.State;
        private MusicDatabaseService _musicDatabaseService { get; }
        public MusicBrowseViewModel(BassPlayerCommandService bassPlayerCommand, SystemMediaControlsService systemMediaControlsService, AppViewModel appViewModel, MusicDatabaseService musicDatabaseService, UsbDeviceService usbDeviceService, ILogger<MusicBrowseViewModel> logger, PlaybackCommands playback, PlaybackCoordinator coordinator, CoverPresentationService covers, LibraryNavigationService navigation)
        {
            _navigation = navigation;
            _covers = covers;
            Playback = playback;
            _coordinator = coordinator;
            coordinator.TrackStarted += OnTrackStarted;
            this.AppViewModel = appViewModel;
            _musicDatabaseService = musicDatabaseService;
            UsbDeviceService = usbDeviceService;
            MusicPlaybackService = bassPlayerCommand;
            _logger = logger;
            SystemMediaControlsService = systemMediaControlsService;
            WireAddFolderScanGuard();
        }

        public Task ConvertAudio_Click(IEnumerable<Music> music, string? tag) =>
            App.Services.GetRequiredService<AudioConversionViewModel>().ConvertAsync(music, tag);

        public void UpdateDisplayTexts()
        {
            foreach (var option in AppViewModel.SortOptions)
            {
                option.DisplayText = ToolUtils.GetString(option.UidKey);
            }
        }

        /// <summary>USB 设备生命周期由 UsbDeviceService 收敛管理（含插入后自动选中第一项）。</summary>
        public UsbDeviceService UsbDeviceService { get; }

        public async Task LoadPlayStateToMusicBrowsePage()
        {
            if (AppViewModel.CurrentPlayingMusic is not null)
            {
                _ = UpdatePlayBar(AppViewModel.CurrentPlayingMusic);
                App.MainWindow.DispatcherQueue.TryEnqueue(_clearUILyrics);
                AppViewModel.LoadLyricsToUI(AppViewModel.CurrentPlayingMusic);
            }
        }

        public Task UpdatePlayBar(Music music, CancellationToken token = default) => _covers.UpdatePlayBar(music, token);
        public void ThemeChangedUpdateCover() => _covers.ThemeChangedUpdateCover();

        // 音乐库页拖放：文件夹走扫描根入库，音频文件走「外部导入」入库。
        // 接收区覆盖整页内容区，库非空时同样可用；扫描进行中禁用入口。
        [RelayCommand(CanExecute = nameof(CanStartFolderScan))]
        private async Task EmptyAddFolderAsync()
        {
            await App.Services.GetRequiredService<AddFolderViewModel>().AddFolderWithLoadingAsync();
        }

        [RelayCommand(CanExecute = nameof(CanStartFolderScan))]
        private async Task DropItemsAsync(IReadOnlyList<Windows.Storage.IStorageItem> items)
        {
            if (items is null || items.Count == 0) return;
            var folders = new List<Windows.Storage.IStorageItem>();
            var files = new List<string>();
            foreach (var item in items)
            {
                // WinRT 接口包装对象不保证能通过 CLR 类型判断，按 IsOfType 分流。
                if (item.IsOfType(Windows.Storage.StorageItemTypes.Folder)) folders.Add(item);
                else if (MusicFileTypes.Contains(System.IO.Path.GetExtension(item.Path))) files.Add(item.Path);
            }
            var addFolder = App.Services.GetRequiredService<AddFolderViewModel>();
            if (folders.Count > 0) await addFolder.DropFoldersAsync(folders);
            if (files.Count > 0) await addFolder.DropFilesAsync(files);
        }

        private bool CanStartFolderScan => !App.Services.GetRequiredService<AddFolderViewModel>().IsScanning;

        // 与 AddFolderPage 添加按钮同步：IsScanning 翻转时刷新占位按钮可用态
        private AddFolderViewModel? _addFolderVm;
        private void WireAddFolderScanGuard()
        {
            _addFolderVm = App.Services.GetRequiredService<AddFolderViewModel>();
            _addFolderVm.PropertyChanged += FolderScanChanged;
        }
        private void FolderScanChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(AddFolderViewModel.IsScanning)) return;
            EmptyAddFolderCommand.NotifyCanExecuteChanged();
            DropItemsCommand.NotifyCanExecuteChanged();
        }
        public void Dispose()
        {
            _disposed = true;
            if (_addFolderVm is not null) _addFolderVm.PropertyChanged -= FolderScanChanged;
            _coordinator.TrackStarted -= OnTrackStarted;
        }

        [RelayCommand]
        public void OnPlayModeChanged()
        {
            switch (AppViewModel.CurrentPlayMode)
            {
                case PlayMode.SingleLoop:
                    AppViewModel.CurrentPlayMode = PlayMode.ListLoop;
                    break;
                case PlayMode.ListLoop:
                    AppViewModel.CurrentPlayMode = PlayMode.RandomLoop;
                    break;
                case PlayMode.RandomLoop:
                    AppViewModel.CurrentPlayMode = PlayMode.RepeatOff;
                    break;
                case PlayMode.RepeatOff:
                    AppViewModel.CurrentPlayMode = PlayMode.SingleLoop;
                    break;
            }
            MusicPlaybackService.UpdateSettings();
        }
        [RelayCommand]
        public void OnPlayButtonChanged()
        {
            PlayButton_Click();
        }

        public void PlayButton_Click()
        {
            Playback.ToggleCommand.Execute(null);
        }

        [RelayCommand]
        public void OnNextMusicButtonChanged()
        {
            NextMusicButton_Click();
        }

        [RelayCommand]
        public void OnLastMusicButtonChanged()
        {
            LastMusicButton_Click();
        }

        public void NextMusicButton_Click()
        {
            Playback.NextCommand.Execute(null);
        }

        public void LastMusicButton_Click()
        {
            PlayLastTrack();
        }

        private void PlayLastTrack() => Playback.PreviousCommand.Execute(null);

        [RelayCommand]
        private void OnAlbumCoverImage()
        {
            _navigation.ShowPlayingDetail();
        }
        [RelayCommand]
        private async Task OnEqualizerButton() => await _navigation.ShowEqualizerAsync();

        public void NavigateSelectedPage()
        {
            // 各 tab 的 detail 状态(CurrentXxxObj)在切换时保留,切回时由
            // ReceiveNavigation/RefreshFromAppState 按 PageType 恢复;退出详情
            // 由各页返回按钮(CollapseDetail)显式清空。

            AppData.CurrentPage = typeof(SongListPage);
            switch (SelectedPageTag)
            {
                case "song":
                    AppViewModel.PageType = "song";
                    AppData.CurrentPage = typeof(SongListPage);
                    break;
                case "album":
                    AppData.CurrentPage = typeof(AlbumPage);
                    AppViewModel.PageType = AppViewModel.CurrentAlbumObj is { } a && !string.IsNullOrEmpty(a.Album)
                        ? "album" : "albumBrowse";
                    break;
                case "artist":
                    AppData.CurrentPage = typeof(ArtistPage);
                    AppViewModel.PageType = AppViewModel.CurrentArtistObj is { } ar && !string.IsNullOrEmpty(ar.Author)
                        ? "artist" : "artistBrowse";
                    break;
                case "favourite":
                    AppViewModel.PageType = "favourite";
                    AppData.CurrentPage = typeof(FavouritePlayListPage);
                    break;
            }
            var pageType = AppData.CurrentPage;
            _navigation.NavigatePage(pageType, null, new SuppressNavigationTransitionInfo());
            App.MainWindow.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!_disposed && AppViewModel.CanPublishState && AppData.CurrentPage == pageType &&
                    _navigation.IsMusicBrowseActive)
                    AppViewModel.RefreshDataSource();
            });
        }

        public Task PlayMusic(Music music, TimeSpan currentPos = new TimeSpan(), bool isSettingChanged = false, bool IsChangeList = false, long entryId = 0)
            => _coordinator.PlayAsync(music, entryId);

        private void OnTrackStarted(Music music, CancellationToken token)
        {
            if (_disposed) return;
            _ = UpdatePlayBar(music, token);
        }

        /// <summary>
        /// 外部文件匹配库内条目后的播放入口：播放队列替换为同文件夹曲目（文件夹语义与
        /// 目录浏览一致，按来源与完整目录路径聚合、沿用库内顺序），从匹配曲目开始；
        /// 匹配条目尚未同步进 SongsSource（如同文件夹刚扫描入库）时不替换队列，仅替换当前曲。
        /// </summary>
        public void PlayMusicWithFolderQueue(Music music)
        {
            if (!AppViewModel.CanStartPlayback) return;
            if (string.IsNullOrEmpty(music.FolderPath))
            {
                _ = _coordinator.PlayAsync(music, exactVersion: true);
                return;
            }

            var source = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(AppViewModel.SongsSource);
            List<Music> folderSongs = [];
            for (int i = 0; i < source.Length; i++)
            {
                var m = source[i];
                if (m.SourceId == music.SourceId
                    && string.Equals(FolderLocation.Normalize(m.FolderPath, m.SourceId), FolderLocation.Normalize(music.FolderPath, music.SourceId),
                        music.IsRemote ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                {
                    folderSongs.Add(m);
                }
            }
            if (folderSongs.Count == 0)
            {
                _ = _coordinator.PlayAsync(music, exactVersion: true);
                return;
            }

            // SequentialPlayingList 是唯一状态源：赋值后 CurrentPlayingList 自动跟随（随机模式自动洗牌）。
            AppViewModel.SetBrowseQueue(new(folderSongs), exactFiles: true, sourceScope: music.SourceId);
            _ = _coordinator.PlayAsync(music, exactVersion: true);
        }

        [RelayCommand]
        private void OnArtistButton(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return;
            SelectBarArtist(artist);
        }
        [RelayCommand]
        private void OnAlbumButton(string? album)
        {
            if (string.IsNullOrWhiteSpace(album)) return;
            SelectBarAlbum(album);
        }

        public void SelectBarArtist(string artist) => _ = _navigation.SelectArtistAsync(artist);

        public void SelectBarAlbum(string album) => _navigation.SelectAlbum(album);

        public Task<bool> AreUSureDeleteFromDisk() => _navigation.ConfirmDeleteFromDiskAsync();

        public void NavigatePage(Type pageType, object? parameter = null, NavigationTransitionInfo? navigationTransitionInfo = null)
            => _navigation.NavigatePage(pageType, parameter, navigationTransitionInfo);

        public void BackButton() => _navigation.Back();

    }
}
