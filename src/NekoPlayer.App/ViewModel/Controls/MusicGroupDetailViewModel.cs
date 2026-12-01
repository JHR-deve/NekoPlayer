using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.View;
using WinUIMusicPlayer.View.Controls;
using WinUIMusicPlayer.View.SubView;
using ZLinq;

namespace WinUIMusicPlayer.ViewModel.Controls
{
    public partial class MusicGroupDetailViewModel : ObservableObject, IDisposable
    {
        public enum GroupKind { None, Album, Artist, Folder }

        private bool _active;

        public AppViewModel AppViewModel { get; }
        public WinUIMusicPlayer.State.AppState State => AppViewModel.State;
        public MusicBrowseViewModel MusicBrowseViewModel { get; }
        private MusicDatabaseService _db;
        private readonly ApplicationTasks _tasks;
        private readonly NeteaseCacheQueueViewModel _cacheQueue;
        private readonly HashSet<Music> _cacheSelection = [];
        private string? _cacheFolderIdentity;
        private readonly ILogger<MusicGroupDetailViewModel> _logger;

        private GroupKind _kind = GroupKind.None;
        private bool _songsBound;

        public GroupKind PageKind { get; private set; } = GroupKind.None;

        private readonly HashSet<string> _seenAlbums = new(StringComparer.Ordinal);
        private readonly HashSet<string> _seenAuthors = new(StringComparer.Ordinal);
        private readonly List<string> _authorsList = new(8);

        public Music? CoverSource { get; set => SetProperty(ref field, value); }
        public string Title { get; set => SetProperty(ref field, value); } = string.Empty;
        public string SecondTitle { get; set => SetProperty(ref field, value); } = string.Empty;
        public string ThirdTitle { get; set => SetProperty(ref field, value); } = string.Empty;
        public string CoverGlyph { get; set => SetProperty(ref field, value); } = "\uE93C";
        public CornerRadius CoverCornerRadius { get; set => SetProperty(ref field, value); } = new CornerRadius(5);
        public bool IsAlbumDetail { get; set => SetProperty(ref field, value); }
        public bool IsClosingForTransition { get; set; }

        public BulkObservableCollection<Music> Songs { get; set => SetProperty(ref field, value); } = [];
        private readonly ObservableCollection<MenuModel> _standardMenuOptions = [];
        public IEnumerable<MenuModel> MenuOptions { get; }
        public Music SelectedMusic { get; set => SetProperty(ref field, value); }
        public List<Music> SelectedMusics { get; } = [];

        public bool IsSelectingCache { get; private set => SetProperty(ref field, value); }
        public ListViewSelectionMode SongSelectionMode => IsSelectingCache
            ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Extended;
        public bool HasCacheSelection => _cacheSelection.Count > 0;
        public bool AreAllCacheSongsSelected => HasCacheSelection && _cacheSelection.Count == Songs.Count;
        public string CacheSelectAllLabel => ToolUtils.GetString(AreAllCacheSongsSelected ? "CacheClearSelection" : "CacheSelectAll");
        public string CacheSelectionLabel => string.Format(ToolUtils.GetString("CacheBatchConfirm"), _cacheSelection.Count);

        public IRelayCommand StartCacheSelectionCommand { get; }
        public IRelayCommand ConfirmCacheSelectionCommand { get; }
        public IRelayCommand CancelCacheSelectionCommand { get; }
        public IAsyncRelayCommand PlayAllCommand { get; }
        public IRelayCommand AlbumInfoChangedCommand { get; }
        public IAsyncRelayCommand PlayCommand { get; }
        public IRelayCommand AddMusicToCurrentPlayListCommand { get; }
        public IRelayCommand UpdateFavouriteCommand { get; }
        public IRelayCommand AddToFavourCommand { get; }
        public IRelayCommand AddToPlayListCommand { get; }
        public IAsyncRelayCommand DeleteMenuItemCommand { get; }
        public IAsyncRelayCommand ConvertAudioCommand { get; }
        public IRelayCommand OpenInExplorerCommand { get; }
        public IRelayCommand MusicDetailCommand { get; }
        public IAsyncRelayCommand ReGetLyricsCommand { get; }
        public IAsyncRelayCommand TransmitFileToUsbCommand { get; }

        internal MusicGroupDetailViewModel(
            MusicBrowseViewModel musicBrowseViewModel,
            AppViewModel appViewModel,
            MusicDatabaseService db,
            ILogger<MusicGroupDetailViewModel> logger, ApplicationTasks tasks, NeteaseCacheQueueViewModel cacheQueue,
            NeteaseSongCollections cloudPlaylists, Func<IReadOnlyList<NeteasePlaylist>, Task<long?>> pickCloudPlaylist)
        {
            MusicBrowseViewModel = musicBrowseViewModel;
            AppViewModel = appViewModel;
            _db = db;
            _logger = logger;
            _tasks = tasks;
            _cacheQueue = cacheQueue;
            _cloudPlaylists = cloudPlaylists;
            _pickCloudPlaylist = pickCloudPlaylist;
            InitializeCloudPlaylistCommands();

            StartCacheSelectionCommand = new RelayCommand(StartCacheSelection);
            ConfirmCacheSelectionCommand = new RelayCommand(ConfirmCacheSelection, () => HasCacheSelection && IsSelectingCache);
            CancelCacheSelectionCommand = new RelayCommand(CancelCacheSelection);



            PlayAllCommand = new AsyncRelayCommand(() => ObserveCommandAsync(OnPlayAllAsync));
            AlbumInfoChangedCommand = new RelayCommand(OnAlbumInfoChanged);
            PlayCommand = new AsyncRelayCommand(() => ObserveCommandAsync(OnPlayFromSelectionAsync));
            AddMusicToCurrentPlayListCommand = new RelayCommand(OnAddMusicToCurrentPlayListFromSelection);
            UpdateFavouriteCommand = new RelayCommand<Music>(OnUpdateFavourite);
            AddToFavourCommand = new RelayCommand(OnAddToFavourFromSelection);
            AddToPlayListCommand = new RelayCommand<int>(OnAddToPlayList);
            DeleteMenuItemCommand = new AsyncRelayCommand(() => ObserveCommandAsync(OnDeleteAsync));
            ConvertAudioCommand = new AsyncRelayCommand<string>(tag => ObserveCommandAsync(() => OnConvertAudioAsync(tag)));
            // 统一入口：本地曲目在资源管理器定位，远程曲目打开来源浏览器（与列表行按钮同源）。
            OpenInExplorerCommand = new RelayCommand(() => MusicCommands.OpenSourceCommand.Execute(SelectedMusic));
            MusicDetailCommand = new RelayCommand(OnMusicDetail);
            ReGetLyricsCommand = new AsyncRelayCommand(() => ObserveCommandAsync(OnReGetLyricsAsync));
            TransmitFileToUsbCommand = new AsyncRelayCommand<UsbSendTarget>(target => ObserveCommandAsync(() => OnTransmitFileToUsbAsync(target)));

            InitializeMenuOptions();
            MenuOptions = GetContextMenuOptions();


        }

        public void SetPageKind(GroupKind kind)
        {
            if (PageKind == kind) return;
            PageKind = kind;
            RefreshFromAppState();
        }

        private async Task ObserveCommandAsync(Func<Task> execute)
        {
            if (!AppViewModel.IsInitialized) return;
            try { await _tasks.RunAsync(_ => execute()); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "详情页操作失败");
                if (AppViewModel.CanPublishState)
                {
                    AppViewModel.InfoBarTitle = ToolUtils.GetString("Error");
                    AppViewModel.InfoBarMessage = ex.Message;
                    AppViewModel.InfoBarIsOpen = true;
                }
            }
        }

        public void Activate()
        {
            if (_active) return;
            _active = true;
            AppViewModel.PropertyChanged += OnAppVmPropertyChanged;
            AppViewModel.AlbumSongs.CollectionChanged += OnSongsCollectionChanged;
            AppViewModel.ArtistSongs.CollectionChanged += OnSongsCollectionChanged;
            AppViewModel.FolderSongs.CollectionChanged += OnSongsCollectionChanged;
            AppViewModel.PlaylistMenusChanged += UpdateAlbumMenuOptionsPlayList;
            AppViewModel.UsbMenusChanged += UpDateUsbDeviceMenuflyout;
            UpdateAlbumMenuOptionsPlayList();
            UpDateUsbDeviceMenuflyout();
        }

        public GroupKind CurrentKind => _kind;

        private void OnAppVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (IsClosingForTransition) return;
            if (e.PropertyName == "CurrentAlbumObj" && PageKind == GroupKind.Album) RefreshFromAppState();
            else if (e.PropertyName == "CurrentArtistObj" && PageKind == GroupKind.Artist) RefreshFromAppState();
            else if (e.PropertyName == "CurrentFolder" && PageKind == GroupKind.Folder)
            {
                if (IsSelectingCache && _cacheFolderIdentity != State.Browse.CurrentFolder?.Identity)
                    CancelCacheSelection();
                RefreshFromAppState();
            }
        }

        private void StartCacheSelection()
        {
            if (_kind != GroupKind.Folder || State.Browse.CurrentFolder is not { PlaylistOrder: not null } folder) return;
            _cacheFolderIdentity = folder.Identity;
            IsSelectingCache = true;
            OnPropertyChanged(nameof(SongSelectionMode));
        }

        private void ConfirmCacheSelection()
        {
            if (!IsSelectingCache || !HasCacheSelection) return;
            // 复用当前歌单顺序，不因点击勾选的先后改变排队顺序。
            _cacheQueue.Enqueue(Songs.Where(_cacheSelection.Contains));
            CancelCacheSelection();
        }

        internal void CancelCacheSelection()
        {
            if (!IsSelectingCache) return;
            IsSelectingCache = false;
            _cacheSelection.Clear();
            _cacheFolderIdentity = null;
            OnPropertyChanged(nameof(SongSelectionMode));
            PublishCacheSelection();
        }

        internal void UpdateCacheSelection(IList<object> added, IList<object> removed)
        {
            if (!IsSelectingCache) return;
            foreach (var item in removed)
                if (item is Music music) _cacheSelection.Remove(music);
            foreach (var item in added)
                if (item is Music music && NeteaseCacheService.CanCache(music)) _cacheSelection.Add(music);
            PublishCacheSelection();
        }

        private void PublishCacheSelection()
        {
            OnPropertyChanged(nameof(HasCacheSelection));
            OnPropertyChanged(nameof(CacheSelectionLabel));
            OnPropertyChanged(nameof(CacheSelectAllLabel));
            ConfirmCacheSelectionCommand.NotifyCanExecuteChanged();
        }

        private void OnSongsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_kind == GroupKind.None) return;
            if (!_songsBound) return;
            RefreshTitlesOnly();
        }

        public void RefreshFromAppState()
        {
            switch (PageKind)
            {
                case GroupKind.Album:
                    if (AppViewModel.CurrentAlbumObj is { } album && !string.IsNullOrEmpty(album.Album))
                    {
                        _kind = GroupKind.Album;
                        _songsBound = true;
                        CoverSource = album;
                        Title = album.Album;
                        CoverGlyph = "\uE93C";
                        CoverCornerRadius = new CornerRadius(5);
                        IsAlbumDetail = true;
                        BindSongs(AppViewModel.AlbumSongs);
                        RefreshAlbumTitles(album);
                        return;
                    }
                    break;
                case GroupKind.Artist:
                    if (AppViewModel.CurrentArtistObj is { } artist && !string.IsNullOrEmpty(artist.Author))
                    {
                        _kind = GroupKind.Artist;
                        _songsBound = true;
                        CoverSource = artist;
                        Title = artist.Author;
                        CoverGlyph = "\uE77B";
                        CoverCornerRadius = new CornerRadius(75);
                        IsAlbumDetail = false;
                        BindSongs(AppViewModel.ArtistSongs);
                        RefreshArtistTitles(artist);
                        return;
                    }
                    break;
                case GroupKind.Folder:
                    if (State.Browse.CurrentFolder is { } folder)
                    {
                        SelectedMusic = null;
                        SelectedMusics.Clear();
                        _kind = GroupKind.Folder;
                        _songsBound = true;
                        CoverSource = null;
                        Title = folder.Name;
                        CoverGlyph = "\uE8B7";
                        CoverCornerRadius = new CornerRadius(10);
                        IsAlbumDetail = false;
                        BindSongs(AppViewModel.FolderSongs);
                        RefreshFolderTitles(folder);
                        WarmCloudPlaylistOwnership(folder);
                        return;
                    }
                    break;
            }

            _kind = GroupKind.None;
            _songsBound = false;
            Songs = [];
            CoverSource = null;
            Title = string.Empty;
            SecondTitle = string.Empty;
            ThirdTitle = string.Empty;
        }

        private void BindSongs(BulkObservableCollection<Music> source)
        {
            if (!ReferenceEquals(Songs, source))
            {
                Songs = source;
            }
        }

        private void RefreshTitlesOnly()
        {
            if (AppViewModel.CurrentAlbumObj is { } album && _kind == GroupKind.Album)
                RefreshAlbumTitles(album);
            else if (AppViewModel.CurrentArtistObj is { } artist && _kind == GroupKind.Artist)
                RefreshArtistTitles(artist);
            else if (State.Browse.CurrentFolder is { } folder && _kind == GroupKind.Folder)
                RefreshFolderTitles(folder);
        }

        private static readonly string NumberOfSongsText = ToolUtils.GetString("NumberOfSongs");
        private static readonly string NumberOfAlbumsText = ToolUtils.GetString("NumberOfAlbums");
        private static readonly string NumberOfArtistsText = ToolUtils.GetString("NumberOfArtists");
        private static readonly string ArtistText = ToolUtils.GetString("Artist");
        private static readonly string FolderText = ToolUtils.GetString("Folder");

        private void RefreshAlbumTitles(Music album)
        {
            int count = 0;
            _seenAuthors.Clear();
            _authorsList.Clear();
            var srcSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(AppViewModel.SongsSource);
            for (int i = 0; i < srcSpan.Length; i++)
            {
                var music = srcSpan[i];
                if (music.Album != album.Album || !LibraryQueries.MatchesSource(music, State.Browse.SourceFilterId)) continue;
                count++;
                if (!string.IsNullOrEmpty(music.Author) && _seenAuthors.Add(music.Author))
                {
                    _authorsList.Add(music.Author);
                }
            }
            SecondTitle = string.Join(" · ", _authorsList);
            ThirdTitle = album.Year != 0
                ? $"{album.Year} · {count} {NumberOfSongsText}"
                : $"{count} {NumberOfSongsText}";
        }

        private void RefreshArtistTitles(Music artist)
        {
            int count = 0;
            int albums = 0;
            _seenAlbums.Clear();
            var srcSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(AppViewModel.SongsSource);
            for (int i = 0; i < srcSpan.Length; i++)
            {
                var music = srcSpan[i];
                if (!ArtistHelper.IsMusicByArtist(music, artist.Author)) continue;
                count++;
                if (!string.IsNullOrEmpty(music.Album) && _seenAlbums.Add(music.Album))
                {
                    albums++;
                }
            }
            SecondTitle = $"{count} {NumberOfSongsText} · {albums} {NumberOfAlbumsText}";
            ThirdTitle = ArtistText;
        }

        private void RefreshFolderTitles(FolderLocation folder)
        {
            int count = 0;
            int albums = 0;
            int authors = 0;
            _seenAlbums.Clear();
            _seenAuthors.Clear();
            var songs = AppViewModel.FolderSongs;
            for (int i = 0; i < songs.Count; i++)
            {
                var music = songs[i];
                count++;
                if (!string.IsNullOrEmpty(music.Album) && _seenAlbums.Add(music.Album)) albums++;
                if (!string.IsNullOrEmpty(music.Author) && _seenAuthors.Add(music.Author)) authors++;
            }
            SecondTitle = $"{count} {NumberOfSongsText} · {albums} {NumberOfAlbumsText} · {authors} {NumberOfArtistsText}";
            ThirdTitle = FolderText;
        }

        public Music? LocateCurrentTrack()
        {
            if (_kind == GroupKind.Folder && State.Queue.FolderPath(AppViewModel.SelectedQueueEntryId) is { } origin &&
                !string.Equals(State.Browse.CurrentFolder?.Path, origin, StringComparison.Ordinal))
                return null;
            return SelectTrack(AppViewModel.SelectedPlaybackMusic);
        }

        internal Music? SelectTrack(Music? music)
        {
            var target = CurrentTrackLookup.Find(Songs, music);
            if (target is not null) SelectedMusic = target;
            return target;
        }

        public void AuthorTextBlock_Tapped(string artist)
        {
            MusicBrowseViewModel?.SelectBarArtist(artist);
        }

        public void AlbumTextBlock_Tapped(string albumName)
        {
            MusicBrowseViewModel?.SelectBarAlbum(albumName);
        }

        public void MusicListView_DoubleTapped(Music? music = null) => _ = MusicListView_DoubleTappedAsync(music);

        public async Task MusicListView_DoubleTappedAsync(Music? music = null)
        {
            if (!AppViewModel.CanStartPlayback) return;
            var target = music ?? SelectedMusic;
            if (target is not null && MusicBrowseViewModel is not null)
            {
                var list = _kind switch
                {
                    GroupKind.Album => AppViewModel.AlbumSongs,
                    GroupKind.Artist => AppViewModel.ArtistSongs,
                    GroupKind.Folder => AppViewModel.FolderSongs,
                    _ => null
                };
                if (list is null) return;
                SetGroupQueue(list);
                await MusicBrowseViewModel.PlayMusic(music: target, IsChangeList: true);
            }
        }

        private async Task OnPlayAllAsync()
        {
            if (!AppViewModel.CanStartPlayback) return;
            if (MusicBrowseViewModel is null) return;
            var list = _kind switch
            {
                GroupKind.Album => AppViewModel.AlbumSongs,
                GroupKind.Artist => AppViewModel.ArtistSongs,
                GroupKind.Folder => AppViewModel.FolderSongs,
                _ => null
            };
            if (list is null || list.Count == 0) return;
            SetGroupQueue(list);
            await App.Services.GetRequiredService<PlaybackCoordinator>().PlayAtAsync(0);
        }

        private void OnAlbumInfoChanged()
        {
            if (AppViewModel.CurrentAlbumObj is not null)
            {
                var window = new AlbumDetailWindow(AppViewModel.CurrentAlbumObj);
                window.Activate();
            }
        }

        private async Task OnPlayFromSelectionAsync()
        {
            if (!AppViewModel.CanStartPlayback) return;
            if (MusicBrowseViewModel is null) return;
            if (SelectedMusics.Count == 1)
            {
                var groupList = _kind switch
                {
                    GroupKind.Album => AppViewModel.AlbumSongs,
                    GroupKind.Artist => AppViewModel.ArtistSongs,
                    GroupKind.Folder => AppViewModel.FolderSongs,
                    _ => (System.Collections.Generic.IEnumerable<Music>)(SelectedMusic is null ? [] : [SelectedMusic])
                };
                SetGroupQueue(groupList);
                await MusicBrowseViewModel.PlayMusic(music: SelectedMusics[0], IsChangeList: true);
            }
            else if (SelectedMusics.Count > 1)
            {
                SetGroupQueue(SelectedMusics);
                await MusicBrowseViewModel.PlayMusic(music: SelectedMusics[0], IsChangeList: true);
            }
            else if (SelectedMusic is { } target)
            {
                var groupList = _kind switch
                {
                    GroupKind.Album => AppViewModel.AlbumSongs,
                    GroupKind.Artist => AppViewModel.ArtistSongs,
                    GroupKind.Folder => AppViewModel.FolderSongs,
                    _ => (System.Collections.Generic.IEnumerable<Music>)([SelectedMusic])
                };
                SetGroupQueue(groupList);
                await MusicBrowseViewModel.PlayMusic(music: target, IsChangeList: true);
            }
        }

        private void SetGroupQueue(IEnumerable<Music> songs)
        {
            bool isFolder = _kind == GroupKind.Folder;
            AppViewModel.SetBrowseQueue(new(songs), exactFiles: isFolder,
                folderPath: isFolder ? State.Browse.CurrentFolder?.Path : null);
        }

        private void OnAddMusicToCurrentPlayListFromSelection()
        {
            if (SelectedMusics.Count > 0)
            {
                AppViewModel.AddMusicRangeToCurrentPlayList(SelectedMusics, _kind == GroupKind.Folder);
            }
            else if (SelectedMusic is not null)
            {
                AppViewModel.AddMusicToCurrentPlayList(SelectedMusic, _kind == GroupKind.Folder);
            }
        }

        private void OnUpdateFavourite(Music? m)
        {
            if (m is null) return;
            MusicCommands.UpdateFavouriteCommand.Execute(m);
        }

        private void OnAddToFavourFromSelection()
        {
            var targets = SelectedMusics.Count > 0 ? SelectedMusics : (SelectedMusic is null ? [] : [SelectedMusic]);
            if (targets.Count == 0) return;
            if (targets.Count == 1)
            {
                MusicCommands.AddToFavouriteCommand.Execute(targets[0]);
                return;
            }
            foreach (var m in targets)
            {
                if (!m.IsFavorite) MusicCommands.AddToFavouriteCommand.Execute(m);
            }
        }

        private void OnAddToPlayList(int playListId)
        {
            var targets = SelectedMusics.Count > 1 ? SelectedMusics : (SelectedMusic is null ? [] : [SelectedMusic]);
            if (targets.Count == 0) return;
            _ = _db.AddMusicListToPlayList(targets, playListId);
        }

        private async Task OnDeleteAsync()
        {
            if (!await IsDeleteFromDisk()) return;
            if (SelectedMusics.Count > 1)
            {
                foreach (var item in SelectedMusics)
                {
                    if (ToolUtils.DeleteFileFromDisk(item.Path))
                    {
                        AppViewModel.RemoveFromSongsSource(item);
                    }
                }
            }
            else if (SelectedMusic is not null)
            {
                if (ToolUtils.DeleteFileFromDisk(SelectedMusic.Path))
                {
                    AppViewModel.RemoveFromSongsSource(SelectedMusic);
                }
            }
        }

        private async Task OnConvertAudioAsync(string tag)
        {
            if (MusicBrowseViewModel is null) return;
            await MusicBrowseViewModel.ConvertAudio_Click(SelectedMusics.ToArray(), tag);
        }

        private void OnMusicDetail()
        {
            if (SelectedMusics.Count > 0)
            {
                var window = new MusicDetailsWindow(SelectedMusics[0]);
                window.Activate();
            }
        }

        private async Task OnReGetLyricsAsync()
        {
            await AppViewModel.ReGetLyrics(SelectedMusics, SelectedMusic);
        }

        private async Task OnTransmitFileToUsbAsync(UsbSendTarget? target)
        {
            if (target?.Device is null) return;
            await AppViewModel.TransmitFileToUsb(SelectedMusics, target.Device, target.Format, target.BitrateKbps);
        }

        private async Task<bool> IsDeleteFromDisk()
        {
            if (MusicBrowseViewModel is null) return false;
            return await MusicBrowseViewModel.AreUSureDeleteFromDisk();
        }

        private void InitializeMenuOptions()
        {
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutPlayItem"), Tag = "Play", Command = PlayCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutFavoriteItem"), Tag = "AddToFavour", Command = AddToFavourCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutAddToPlaylistItem"), Tag = "AddToPlayList", Children = [] });
            _standardMenuOptions.Add(new()
            {
                Title = ToolUtils.GetString("FlyoutConvertItem"),
                Tag = "ConvertAudio",
                Children = ToolUtils.BuildConvertMenuChildren(ConvertAudioCommand)
            });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutAddToCurrentPlayList"), Tag = "AddMusicToCurrentPlayList", Command = AddMusicToCurrentPlayListCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("ReGetLyrics"), Tag = "ReGetLyrics", Command = ReGetLyricsCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutOpenLocationItem"), Tag = "OpenInExplorer", Command = OpenInExplorerCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutPropertiesItem"), Tag = "MusicDetail", Command = MusicDetailCommand });
            _standardMenuOptions.Add(new() { Title = ToolUtils.GetString("FlyoutDeleteItem"), Tag = "DeleteMenuItem", Command = DeleteMenuItemCommand });
        }

        public void UpDateUsbDeviceMenuflyout()
            => ToolUtils.UpdateUsbSendMenu(_standardMenuOptions, TransmitFileToUsbCommand);

        [RelayCommand]
        private void PrepareMenu()
        {
            UpdateAlbumMenuOptionsPlayList();
            UpDateUsbDeviceMenuflyout();
            ToolUtils.UpdateMusicMenuAvailability(_standardMenuOptions, SelectedMusics, SelectedMusic);
        }

        private IEnumerable<MenuModel> GetContextMenuOptions()
        {
            if (_kind == GroupKind.Folder && State.Browse.CurrentFolder is { NeteasePlaylistId: not null } folder)
            {
                foreach (var option in GetNeteasePlaylistMenu(folder)) yield return option;
                yield break;
            }

            foreach (var option in _standardMenuOptions) yield return option;
        }

        public void UpdateAlbumMenuOptionsPlayList()
        {
            var option = _standardMenuOptions.AsValueEnumerable().FirstOrDefault(a => a.Tag is "AddToPlayList");
            option?.Children.Clear();
            foreach (var item in AppViewModel.AllPlayList)
            {
                option?.Children.Add(new() { Title = item.Name, Tag = item.Id, Command = AddToPlayListCommand });
            }
        }

        public void Dispose()
        {
            if (!_active) return;
            _active = false;
            AppViewModel.PlaylistMenusChanged -= UpdateAlbumMenuOptionsPlayList;
            AppViewModel.UsbMenusChanged -= UpDateUsbDeviceMenuflyout;
            AppViewModel.PropertyChanged -= OnAppVmPropertyChanged;
            AppViewModel.AlbumSongs.CollectionChanged -= OnSongsCollectionChanged;
            AppViewModel.ArtistSongs.CollectionChanged -= OnSongsCollectionChanged;
            AppViewModel.FolderSongs.CollectionChanged -= OnSongsCollectionChanged;
        }
    }
}
