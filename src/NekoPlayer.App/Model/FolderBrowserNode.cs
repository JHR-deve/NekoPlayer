using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using System.Windows.Input;
using WinUIMusicPlayer.Services;

namespace WinUIMusicPlayer.Model;

/// <summary>库目录节点；层级和展开状态不依赖任何 UI 容器。</summary>
public sealed class FolderBrowserNode(FolderLocation location, FolderBrowserNode? parent) : ObservableObject
{
    public FolderLocation Location { get; } = location;
    public FolderBrowserNode? Parent { get; } = parent;
    public int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
    public string Name => Location.Name;
    public string Path => Location.DisplayPath;
    public bool IsCloud => Location.SourceId != 0;
    /// <summary>网易云来源按路径前缀判定，用于区分角标。</summary>
    public bool IsNetease => Location.Path.StartsWith("netease://", System.StringComparison.Ordinal)
        || Location.Path.StartsWith("netease-playlists://", System.StringComparison.Ordinal);
    /// <summary>酷狗来源按路径前缀判定，用于区分角标。</summary>
    public bool IsKugou => Location.Path.StartsWith("kugou://", System.StringComparison.Ordinal)
        || Location.Path.StartsWith("kugou-playlists://", System.StringComparison.Ordinal);
    public bool IsNeteasePlaylist => IsCloud && Parent is not null && Location.NeteasePlaylistId is > 0;
    public bool IsKugouPlaylist => IsCloud && Parent is not null && Location.CloudSourceKind == MusicSourceKind.Kugou
        && !string.IsNullOrWhiteSpace(Location.CloudPlaylistId);
    public bool IsCloudPlaylist => IsNeteasePlaylist || IsKugouPlaylist;
    /// <summary>非网易云/酷狗的云端来源（WebDAV），用通用云角标。</summary>
    public bool IsOtherCloud => IsCloud && !IsNetease && !IsKugou;
    /// <summary>云端来源根节点：只有这一级提供「删除来源」入口。</summary>
    public bool IsCloudRoot => Parent is null && IsCloud && Location.NeteasePlaylistId is null
        && string.IsNullOrWhiteSpace(Location.CloudPlaylistId) && Location.DisplayPath.Length == 0;
    /// <summary>该云端来源对应主账号：取址与云端改动都用它，树上标出以便区分。</summary>
    public bool IsPrimarySource { get; internal set; }
    public List<FolderBrowserNode> Children { get; } = [];
    public bool HasChildren => Children.Count > 0;
    public int SongCount { get; internal set; }
    public int DirectSongCount { get; internal set; }
    public ICommand ToggleFolderCommand => FolderCommands.ToggleFolderCommand;
    public ICommand RemoveCloudSourceCommand => FolderCommands.RemoveCloudSourceCommand;
    public ICommand RemovePlaylistCommand => FolderCommands.RemovePlaylistCommand;
    public bool IsExpanded { get; set => SetProperty(ref field, value); }
}
