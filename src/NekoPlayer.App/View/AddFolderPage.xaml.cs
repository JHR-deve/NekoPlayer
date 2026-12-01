using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.ApplicationModel.DataTransfer;
using WinUIMusicPlayer.ViewModel;
using ZLinq;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIMusicPlayer.View
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class AddFolderPage : Page
    {
        private static ILogger<AddFolderPage> _logger = App.GetLogger<AddFolderPage>();
        public AddFolderViewModel ViewModel { get; }

        public AddFolderPage()
        {
            InitializeComponent();
            ViewModel = App.Services.GetRequiredService<AddFolderViewModel>();
            Loaded += (_, _) => ViewModel.Activate();
            Unloaded += (_, _) => ViewModel.Deactivate();
            NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
        }

        // 拖放属视图层交互：DragOver/DragLeave 只驱动 DropOverlay 瞬时反馈，
        // Drop 按类型分流：文件夹走扫描根入库，音频文件走「外部导入」入库。

        private void Grid_DragOver(object sender, DragEventArgs e)
        {
            if (!ViewModel.IsScanning && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Link;
                DropOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
                DropOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void Grid_DragLeave(object sender, DragEventArgs e)
        {
            // DragLeave 已表示离开目标；不再用页面坐标二次判断，避免提示残留。
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private void DropTarget_Unloaded(object sender, RoutedEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private async void Grid_Drop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (ViewModel.IsScanning || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var folders = new System.Collections.Generic.List<Windows.Storage.IStorageItem>();
                var files = new System.Collections.Generic.List<string>();
                foreach (var item in items)
                {
                    // WinRT 接口包装对象不保证能通过 CLR 类型判断，按 IsOfType 分流。
                    if (item.IsOfType(Windows.Storage.StorageItemTypes.Folder)) folders.Add(item);
                    else if (Utils.MusicFileTypes.Contains(System.IO.Path.GetExtension(item.Path))) files.Add(item.Path);
                }
                if (folders.Count > 0) await ViewModel.DropFoldersAsync(folders);
                if (files.Count > 0) await ViewModel.DropFilesAsync(files);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Grid_Drop 拖放导入失败: {ex.Message}");
            }
        }
    }
}
