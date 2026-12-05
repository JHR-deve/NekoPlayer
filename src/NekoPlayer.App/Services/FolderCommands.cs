using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services
{
    /// <summary>
    /// 文件夹条目命令（与 MusicCommands 同模式）：供 DataTemplate 内 x:Bind 使用，
    /// 实际逻辑在对应 ViewModel，经 DI 单例解析。
    /// </summary>
    public static class FolderCommands
    {
        public static IRelayCommand<FolderBrowserNode> ToggleFolderCommand { get; } = new RelayCommand<FolderBrowserNode>(ToggleFolder);
        public static IRelayCommand<Folder> OpenFolderCommand { get; } = new RelayCommand<Folder>(OpenFolder);
        public static IAsyncRelayCommand<Folder> RescanFolderCommand { get; } = new AsyncRelayCommand<Folder>(RescanFolderAsync, CanModify);
        public static IAsyncRelayCommand<Folder> RemoveFolderCommand { get; } = new AsyncRelayCommand<Folder>(RemoveFolderAsync, CanModify);

        /// <summary>删除云端来源及其曲目；仅云端根节点可用。</summary>
        public static IAsyncRelayCommand<FolderBrowserNode> RemoveCloudSourceCommand { get; } =
            new AsyncRelayCommand<FolderBrowserNode>(RemoveCloudSourceAsync,
                node => node is { IsCloudRoot: true } && !LibraryOperationGate.IsBusy);

        public static IAsyncRelayCommand<FolderBrowserNode> RemovePlaylistCommand { get; } =
            new AsyncRelayCommand<FolderBrowserNode>(node =>
                App.Services.GetRequiredService<FolderViewModel>().RemovePlaylistAsync(node),
                node => node is { IsCloudPlaylist: true } && !LibraryOperationGate.IsBusy);

        private static async Task RemoveCloudSourceAsync(FolderBrowserNode? node)
        {
            if (node is not { IsCloudRoot: true }) return;
            int sourceId = node.Location.SourceId;
            var database = App.Services.GetRequiredService<MusicDatabaseService>();
            int count = await database.CountSongsInSourceAsync(sourceId);
            string message = string.Format(ToolUtils.GetString("CloudSourceRemoveConfirm"), node.Name, count);
            if (!await DialogHelper.ShowConfirmAsync(App.MainWindow.Content.XamlRoot, "CloudSourceRemoveTitle", message))
                return;
            if (node.IsNetease) await database.RemoveNeteaseSourceTracksAsync(sourceId);
            else if (node.IsKugou) await database.RemoveKugouSourceTracksAsync(sourceId);
            else await database.RemoveWebDavSourceAsync(sourceId);
            await database.Sources.RemoveAsync(sourceId);
            var app = App.Services.GetRequiredService<AppViewModel>();
            await app.RefreshSongsSourceAsync();
            App.Services.GetRequiredService<FolderViewModel>().RefreshFolders();
        }

        private static bool CanModify(Folder? folder) => folder is not null && !LibraryOperationGate.IsBusy;

        internal static void NotifyCanExecuteChanged()
        {
            RescanFolderCommand.NotifyCanExecuteChanged();
            RemoveFolderCommand.NotifyCanExecuteChanged();
            RemoveCloudSourceCommand.NotifyCanExecuteChanged();
            RemovePlaylistCommand.NotifyCanExecuteChanged();
        }

        private static void ToggleFolder(FolderBrowserNode? node)
        {
            if (node is null) return;
            var viewModel = App.Services.GetRequiredService<FolderViewModel>();
            if (node.IsExpanded) viewModel.CollapseFolder(node);
            else viewModel.ExpandFolder(node);
        }

        private static void OpenFolder(Folder? folder)
        {
            // 外部导入虚拟行无对应磁盘目录，不提供资源管理器入口。
            if (folder is null || folder.IsExternalImport) return;
            _ = App.Services.GetRequiredService<AddFolderViewModel>().OpenFolderAsync(folder.Path);
        }

        private static Task RescanFolderAsync(Folder? folder)
        {
            if (folder is null) return Task.CompletedTask;
            return App.Services.GetRequiredService<AddFolderViewModel>().RescanFolderWithLoadingAsync(folder.Id);
        }

        private static Task RemoveFolderAsync(Folder? folder)
        {
            if (folder is null) return Task.CompletedTask;
            return App.Services.GetRequiredService<AddFolderViewModel>().RemoveFolderWithLoadingAsync(folder.Id);
        }
    }
}
