using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel.Controls;

public partial class MusicGroupDetailViewModel
{
    private sealed record CloudPlaylistTrack(int SourceId, long PlaylistId, string SongId);

    private readonly NeteaseSongCollections _cloudPlaylists;
    private readonly Func<IReadOnlyList<NeteasePlaylist>, Task<long?>> _pickCloudPlaylist;
    private IAsyncRelayCommand<CloudPlaylistTrack> _removeCloudTrack = null!;
    private IAsyncRelayCommand<CloudPlaylistTrack> _moveCloudTrack = null!;
    private int _warmedCloudSource;

    private void InitializeCloudPlaylistCommands()
    {
        _removeCloudTrack = new AsyncRelayCommand<CloudPlaylistTrack>(RemoveCloudTrackAsync);
        _moveCloudTrack = new AsyncRelayCommand<CloudPlaylistTrack>(MoveCloudTrackAsync);
    }

    private IEnumerable<MenuModel> GetNeteasePlaylistMenu(FolderLocation folder)
    {
        ObservableCollection<MenuModel> more = [];
        var cacheCommand = NeteaseCacheCommand.Command;
        foreach (var option in _standardMenuOptions)
        {
            switch (option.Tag)
            {
                case "Play":
                    yield return option;
                    break;
                case "AddMusicToCurrentPlayList":
                    yield return new MenuModel { Title = ToolUtils.GetString("NeteaseMenuQueue"), Command = option.Command };
                    break;
                case "AddToPlayList" when option.Children.Count > 0:
                    more.Add(new MenuModel { Title = ToolUtils.GetString("NeteaseMenuLocalPlaylist"), Children = option.Children });
                    break;
                case "MusicDetail" when SelectedMusics.Count <= 1:
                case "ReGetLyrics" when option.IsEnabled:
                case "SendToUsbDevice" when option.IsEnabled:
                    more.Add(option);
                    break;
                default:
                    if (ReferenceEquals(option.Command, cacheCommand))
                        yield return new MenuModel { Title = ToolUtils.GetString("NeteaseMenuCache"), Command = cacheCommand, Tag = option.Tag };
                    break;
            }
        }

        var music = SelectedMusics.Count == 1 ? SelectedMusics[0] : SelectedMusic;
        if (SelectedMusics.Count <= 1 && music is not null && folder.Matches(music) &&
            folder.NeteasePlaylistId is long playlistId &&
            NeteaseLibraryService.ParseSongId(music.Path) is { } songId &&
            !_cloudPlaylists.IsKnownReadOnly(folder.SourceId, playlistId))
        {
            var selection = new CloudPlaylistTrack(folder.SourceId, playlistId, songId);
            yield return new MenuModel { Title = ToolUtils.GetString("NeteaseMoveToPlaylist"), Command = _moveCloudTrack, Tag = selection };
            yield return new MenuModel { Title = ToolUtils.GetString("NeteaseRemoveFromPlaylist"), Command = _removeCloudTrack, Tag = selection };
        }

        if (more.Count > 0)
            yield return new MenuModel { Title = ToolUtils.GetString("NeteaseMenuMore"), Children = more };
    }

    private void WarmCloudPlaylistOwnership(FolderLocation folder)
    {
        if (folder.NeteasePlaylistId is null || _warmedCloudSource == folder.SourceId) return;
        _warmedCloudSource = folder.SourceId;
        _ = ReadCloudOwnershipAsync(folder.SourceId);
    }

    private async Task ReadCloudOwnershipAsync(int sourceId)
    {
        try { await _tasks.RunAsync(async token => await _cloudPlaylists.GetAsync(sourceId, token)); }
        catch (OperationCanceledException) when (!AppViewModel.CanPublishState) { }
        catch (Exception exception)
        {
            _logger.LogDebug("读取网易云歌单所有权失败: ErrorType={ErrorType}", exception.GetType().Name);
        }
    }

    private Task RemoveCloudTrackAsync(CloudPlaylistTrack? selection)
        => RunCloudPlaylistEditAsync(selection, move: false);

    private Task MoveCloudTrackAsync(CloudPlaylistTrack? selection)
        => RunCloudPlaylistEditAsync(selection, move: true);

    private async Task RunCloudPlaylistEditAsync(CloudPlaylistTrack? selection, bool move)
    {
        if (selection is null || !AppViewModel.CanPublishState) return;
        string title = ToolUtils.GetString(move ? "NeteaseMoveToPlaylist" : "NeteaseRemoveFromPlaylist");
        try
        {
            await _tasks.RunAsync(async token =>
            {
                NeteaseCollectionReceipt? receipt;
                if (move)
                {
                    var snapshot = await _cloudPlaylists.GetAsync(selection.SourceId, token);
                    if (snapshot is null || !snapshot.Playlists.Any(item => item.Playlist.Id == selection.PlaylistId))
                    {
                        ReportCloudPlaylistEdit(title, ToolUtils.GetString("NeteasePlaylistEditFailed"));
                        return;
                    }

                    var destinations = snapshot.Playlists.Where(item => item.Playlist.Id != selection.PlaylistId)
                        .Select(static item => item.Playlist).ToArray();
                    if (destinations.Length == 0)
                    {
                        ReportCloudPlaylistEdit(title, ToolUtils.GetString("NeteaseMoveNoDestination"));
                        return;
                    }
                    long? target = await _pickCloudPlaylist(destinations);
                    if (!target.HasValue) return;
                    token.ThrowIfCancellationRequested();
                    receipt = await _cloudPlaylists.MoveAsync(selection.SourceId, selection.PlaylistId, target.Value, selection.SongId, token);
                }
                else
                {
                    receipt = await _cloudPlaylists.RemoveAsync(selection.SourceId, selection.PlaylistId, selection.SongId, token);
                }

                if (receipt is null)
                {
                    ReportCloudPlaylistEdit(title, ToolUtils.GetString("NeteasePlaylistEditFailed"));
                    return;
                }

                string key = !receipt.OriginRemoved ? "NeteaseMoveOriginUnconfirmed"
                    : !receipt.LibraryUpdated ? "NeteasePlaylistEditCloudOnly"
                    : move ? "NeteaseMoveDone" : "NeteaseRemoveDone";
                ReportCloudPlaylistEdit(title, string.Format(ToolUtils.GetString(key), receipt.PlaylistName));
            });
        }
        catch (OperationCanceledException) when (!AppViewModel.CanPublishState) { }
        catch (Services.Netease.NeteasePrimaryAccountRequiredException required)
        {
            // 非主账号的歌单可浏览可播放，但云端改动必须落到主账号，给出明确指引而非通用失败。
            ReportCloudPlaylistEdit(title,
                string.Format(ToolUtils.GetString("NeteasePrimaryRequired"), required.PrimaryNickname));
        }
        catch (Exception exception)
        {
            _logger.LogWarning("修改网易云歌单失败: ErrorType={ErrorType}", exception.GetType().Name);
            ReportCloudPlaylistEdit(title, ToolUtils.GetString("NeteasePlaylistEditFailed"));
        }
    }

    private void ReportCloudPlaylistEdit(string title, string message)
    {
        if (!AppViewModel.CanPublishState) return;
        AppViewModel.InfoBarTitle = title;
        AppViewModel.InfoBarMessage = message;
        AppViewModel.InfoBarIsOpen = true;
    }
}
