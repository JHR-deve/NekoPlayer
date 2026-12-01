using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;
using ZLinq;
using static WinUIMusicPlayer.Utils.ToolUtils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIMusicPlayer.View
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MusicBrowsePage : Page
    {
        public MusicBrowseViewModel ViewModel { get; }

        // x:Bind 函数绑定用：空库占位可见时隐藏内容 Frame（空子页可能残留表头/滚动条）
        public static Visibility InvertVisibility(Visibility value) =>
            value == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        public MusicBrowsePage()
        {
            InitializeComponent();
            ViewModel = App.Services.GetRequiredService<MusicBrowseViewModel>();
            DataContext = this;
            Focus(FocusState.Programmatic);
            Loaded += OnPageLoaded;
            NavigationCacheMode = NavigationCacheMode.Disabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            ViewModel.RefreshGreeting();
            RestoreSubPageState();
        }

        private void RestoreSubPageState()
        {
            switch (ContentFrame.Content)
            {
                case AlbumPage page:
                    AppData.CurrentPage = typeof(AlbumPage);
                    if (page.ViewModel.IsInDetailMode)
                    {
                        ViewModel.AppViewModel.PageType = "album";
                        ViewModel.AppViewModel.IsBackBtnEnable = true;
                    }
                    break;
                case ArtistPage page:
                    AppData.CurrentPage = typeof(ArtistPage);
                    if (page.ViewModel.IsInDetailMode)
                    {
                        ViewModel.AppViewModel.PageType = "artist";
                        ViewModel.AppViewModel.IsBackBtnEnable = true;
                    }
                    break;
                case SongListPage:
                    AppData.CurrentPage = typeof(SongListPage);
                    break;
                case FavouritePlayListPage:
                    AppData.CurrentPage = typeof(FavouritePlayListPage);
                    break;
            }
            if (ContentFrame.Content is not null) ViewModel.AppViewModel.RefreshDataSource();
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            var valid = new[] { "song", "album", "artist", "favourite" };
            var saved = ViewModel.AppViewModel.DefaultPlayListComboBoxTag;
            if (!valid.Contains(saved))
            {
                ViewModel.AppViewModel.DefaultPlayListComboBoxTag = "song";
            }
            if (ContentFrame.Content is null)
            {
                SelectBarItem(string.IsNullOrEmpty(ViewModel.SelectedPageTag)
                    ? ViewModel.AppViewModel.DefaultPlayListComboBoxTag : ViewModel.SelectedPageTag);
            }
            Loaded -= OnPageLoaded;
        }

        public void NavigatePage(Type pageType, object? parameter = null, NavigationTransitionInfo? navigationTransitionInfo = null)
        {
            if (ContentFrame.Navigate(pageType, parameter, navigationTransitionInfo) &&
                navigationTransitionInfo is SuppressNavigationTransitionInfo)
                WinUIMusicPlayer.Helper.Animations.PageEntrance.Play(ContentFrame);
        }

        private bool _syncingSelectorBar;

        private void SelectPage_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (_syncingSelectorBar || sender.SelectedItem is not SelectorBarItem item) return;
            ViewModel.SelectedPageTag = item.Tag?.ToString() ?? string.Empty;
        }

        public SelectorBarItem? SelectorItem(string tag)
        {
            foreach (var item in selectPage.Items)
                if (item.Tag?.ToString() == tag) return item;
            return null;
        }

        public void SelectBarItem(string name)
        {
            if (SelectorItem(name) is not { } item) return;
            _syncingSelectorBar = true;
            try
            {
                selectPage.SelectedItem = item;
                ViewModel.SelectedPageTag = name;
                // 新视图可能沿用同一个页签，此时不会触发属性变更通知。
                if (ContentFrame.Content is null) ViewModel.NavigateSelectedPage();
            }
            finally { _syncingSelectorBar = false; }
        }

        // USB 设备选择由 ComboBox SelectedItem 双向绑定 UsbDeviceService.SelectedDevice 完成，
        // 台账加载与扫描在服务内触发，此处无需代码后置逻辑。

        // 拖放接收区是整页根 Grid：库非空时空库占位已折叠，若只挂在占位上会完全没有拖放目标。
        // DragOver 只能同步判断数据格式，文件夹/音频文件的分流在 Drop 里由 ViewModel 完成。
        private void Library_DragOver(object sender, DragEventArgs e)
        {
            bool canDrop = ViewModel.DropItemsCommand.CanExecute(null)
                && e.DataView.Contains(StandardDataFormats.StorageItems);
            e.AcceptedOperation = canDrop
                ? DataPackageOperation.Link
                : DataPackageOperation.None;
            DropOverlay.Visibility = canDrop ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Library_DragLeave(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private void Library_Unloaded(object sender, RoutedEventArgs e)
        {
            // 卸载时清理瞬时拖放反馈。
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private async void Library_Drop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (!ViewModel.DropItemsCommand.CanExecute(null)
                || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                if (items.Count > 0) await ViewModel.DropItemsCommand.ExecuteAsync(items);
            }
            catch (Exception ex)
            {
                App.GetLogger<MusicBrowsePage>().LogError(ex, $"Library_Drop 拖放导入失败: {ex.Message}");
            }
        }

        public void SelectBarAlbum(string Album)
        {
            ViewModel.AppViewModel.PageType = "album";
            ViewModel.AppViewModel.CurrentAlbumObj = ViewModel.AppViewModel.FindFirstByAlbum(Album);
            if (ContentFrame?.Content is AlbumPage albumPage)
            {
                albumPage.EnterDetailFromCrossLink();
            }
            else
            {
                SelectBarItem("album");
            }
        }

        public void SelectBarArtist(string artist)
        {
            ViewModel.AppViewModel.PageType = "artist";
            ViewModel.AppViewModel.CurrentArtistObj = ViewModel.AppViewModel.FindFirstByArtist(artist);
            if (ContentFrame?.Content is ArtistPage artistPage)
            {
                artistPage.EnterDetailFromCrossLink();
            }
            else
            {
                SelectBarItem("artist");
            }
        }

        public void BackButton()
        {
            if (ContentFrame.Content is AlbumPage albumPage && albumPage.ViewModel.IsInDetailMode)
            {
                albumPage.CollapseDetail();
                return;
            }
            if (ContentFrame.Content is ArtistPage artistPage && artistPage.ViewModel.IsInDetailMode)
            {
                artistPage.CollapseDetail();
                return;
            }

        }

    }
}
