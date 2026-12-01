using WinUIMusicPlayer.View.Controls;
using WinUIMusicPlayer.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics;
using WinUIEx;
using WinUIMusicPlayer.DesktopLyrics;
using WinUIMusicPlayer.Behaviors;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.NavigationService;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.View.SubView;
using WinUIMusicPlayer.ViewModel;
using WinUIMusicPlayer.ViewModel.Pages;
using ZLinq;
using static WinUIMusicPlayer.Utils.ToolUtils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIMusicPlayer.View
{
    public enum TitleBarArea { None, Top }

    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainPage : Page
    {
        private void LyricsColorFeedback_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            var command = ViewModel.AppViewModel.UndoLyricsColorFeedbackCommand;
            if (command.CanExecute(null)) command.Execute(null);
            e.Handled = true;
        }

        public MainViewModel ViewModel { get; }
        public EqualizerDialog EqualizerDialog { get; set; }
        public SettingsDialog SettingsDialog { get; set; }
        public AddPlayListDialog AddPlayListDialog { get; set; }
        /// <summary>系统文本缩放绑定根：ActualHeight 无变更通知，经此 INPC 服务随系统设置联动。</summary>
        public TextScaleService TextScale => TextScaleService.Instance;
        private readonly INavigationService _playingNavigation;
        private bool _isPageTransitioning = false;

        private readonly ListViewCentering _queueCentering;
        private readonly PlaybackSelectionTracker _playbackSelection;
        internal MusicBrowsePage? CurrentLibraryPage => MainFrame.Content as MusicBrowsePage;

        public bool IsPlayingDetailVisible => PlayingFrame.Visibility == Visibility.Visible;
        //private ToolTip _progressToolTip = new();
        public MainPage(MainViewModel viewModel)
        {
            InitializeComponent();
            WinUIMusicPlayer.Services.UiLayoutDiagnostics.Track(this);
            NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
            ViewModel = viewModel;
            DataContext = this;
            var navigationServiceFactory = App.Services.GetRequiredService<INavigationServiceFactory>();
            _playingNavigation = navigationServiceFactory.CreateNavigationService(PlayingFrame);
            _playingNavigation.RegisterPage<PlayingDetailPage>();
            _detailsPresenter = new MusicDetailsPresenter(MainFrame);
            _queueCentering = new ListViewCentering(CurrentPlayListView);
            _playbackSelection = new PlaybackSelectionTracker(CurrentPlayListView, ViewModel.AppViewModel, queue: true);
            Loaded += MainPage_Loaded;
            Unloaded += MainPage_Unloaded;
        }

        private void DesktopLyricsButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.DesktopLyrics.IsEnabled = !ViewModel.DesktopLyrics.IsEnabled;
        }

        private void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            NavigateToDefaultPage();
            InitiaizeEqualizerDialog();
            SetSettingsDialog();
            OutputDeviceFlyout.Attach(VolumeButton, ViewModel.AppViewModel);
            AddPlayListDialog ??= new AddPlayListDialog(ViewModel.AppViewModel);
            NavigationViewControl.Visibility = Visibility.Visible;
            if (App.MainWindow is { } mainWindow)
            {
                mainWindow.AppWindow.Changed += MainPage_AppWindow_Changed;
                AppTitleBar.SizeChanged += AppTitleBar_SizeChanged;
                SetTitleBarArea(TitleBarArea.Top);
            }
            ViewModel.AppViewModel.UpdateMaximizeState();
            Loaded -= MainPage_Loaded;
        }

        private void MainPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _queueCentering.Cancel();
            try
            {
                if (App.MainWindow is { } mw)
                    mw.AppWindow.Changed -= MainPage_AppWindow_Changed;
            }
            catch
            {
            }
            Unloaded -= MainPage_Unloaded;
        }

        private void MainPage_AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {            
            if (args.DidPresenterChange)
            {
                ViewModel.AppViewModel.SyncFullScreenStateFromWindow();
            }
            if (args.DidPositionChange || args.DidSizeChange)
            {
                ViewModel.AppViewModel.UpdateMaximizeState();
                SetTitleBarArea(TitleBarArea.Top);
            }
        }

        private void AppTitleBar_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (!ViewModel.AppViewModel.IsPlayingDetailVisible) return;
            ViewModel.AppViewModel.IsPointerOverTitleBar = true;
        }

        private void AppTitleBar_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (!ViewModel.AppViewModel.IsPlayingDetailVisible) return;
            ViewModel.AppViewModel.IsPointerOverTitleBar = false;
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            App.MainWindow?.Minimize();
        }

        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        {
            var window = App.MainWindow;
            if (window?.AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                if (overlapped.State == OverlappedPresenterState.Maximized)
                    window.Restore();
                else
                    window.Maximize();
            }
            ViewModel.AppViewModel.UpdateMaximizeState();
        }

        private void FullscreenTitleBarButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.AppViewModel.ToggleFullScreen();
        }

        private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SetTitleBarArea(TitleBarArea.Top);
        }

        private static readonly RectInt32[] _dragRectNone = [new(0, 0, 0, 0)];
        private static readonly RectInt32[] _dragRectTop = [new()];

        private void SetTitleBarArea(TitleBarArea titleBarArea)
        {
            if (App.MainWindow?.AppWindow?.TitleBar is null) return;

            var scale = AppTitleBar.XamlRoot?.RasterizationScale ?? 1.0;

            switch (titleBarArea)
            {
                case TitleBarArea.None:
                    App.MainWindow.AppWindow.TitleBar.SetDragRectangles(_dragRectNone);
                    break;

                case TitleBarArea.Top:
                    _dragRectTop[0] = new RectInt32(
                        0, 0,
                        (int)(AppTitleBar.ActualWidth * scale),
                        (int)(AppTitleBar.ActualHeight * scale)
                    );
                    App.MainWindow.AppWindow.TitleBar.SetDragRectangles(_dragRectTop);
                    break;
            }
        }

        private void CloseTitleBarButton_Click(object sender, RoutedEventArgs e)
        {
            if (App.MainWindow is null) return;
            if (AppSettings.IsRunningBackend)
            {
                App.MainWindow.Hide();
            }
            else
            {
                _ = App.Current_Exit();
            }
        }

        private void InitiaizeEqualizerDialog()
        {
            if (EqualizerDialog is null)
            {
                EqualizerDialog = new EqualizerDialog();
                EqualizerDialog.EqualizerCommitted += (s, e) =>
                {
                    // Fire-and-forget full state sync: idempotent, latest state wins;
                    // the dialog already debounces rapid slider drags before committing.
                    ViewModel.PlayerCommandService.EqUpdate();
                };
            }
        }

        private void SetSettingsDialog()
        {
            SettingsDialog ??= new SettingsDialog(ViewModel.AppViewModel);
        }

        private void NavigateToDefaultPage()
        {
            string entry = StartupEntry.Normalize(ViewModel.AppViewModel.DefaultEntryComboBoxTag);
            SelectSidebarNavByTag(entry);
            NavigateBySidebarTag(entry);
        }

        public void NavigateToSettingsPage()
        {
            if (PlayingFrame.Visibility is Visibility.Visible)
            {
                NavigationViewControl.Visibility = Visibility.Visible;
                _playingNavigation.Dismiss(300);
                ViewModel.AppViewModel.IsPlayingDetailVisible = false;
                ViewModel.AppViewModel.IsPointerOverTitleBar = true;
            }
            if (MainFrame.Content is not SettingsPage)
            {
                SidebarNavList.SelectedItem = null;
                NavigateTo(typeof(SettingsPage));
            }
        }

        private void SelectSidebarNavByTag(string tag)
        {
            foreach (object obj in SidebarNavList.Items)
            {
                if (obj is ListViewItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    SidebarNavList.SelectedItem = item;
                    return;
                }
            }
        }

        private void SidebarNavList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var container = e.ClickedItem as ListViewItem ?? SidebarNavList.ContainerFromItem(e.ClickedItem) as ListViewItem;
            if (container is null) return;
            NavigateBySidebarTag(container.Tag?.ToString());
        }

        /// <summary>
        /// 侧栏以内联 ListViewItem 作为项，实测 ItemClick 不触发（选中态会变但事件不抬起），
        /// 导航改由 SelectionChanged 驱动；ItemClick 保留以覆盖后续可能的项模板改动。
        /// </summary>
        private void SidebarNavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SidebarNavList.SelectedItem is ListViewItem item)
                NavigateBySidebarTag(item.Tag?.ToString());
        }

        private void NavigateBySidebarTag(string? tag)
        {
            Type? targetType = tag switch
            {
                "Home" => typeof(HomePage),
                "AddFolder" => typeof(AddFolderPage),
                "MusicBrowse" => typeof(MusicBrowsePage),
                "Folders" => typeof(FolderBrowsePage),
                "CacheQueue" => typeof(NeteaseCacheQueuePage),
                "Stats" => typeof(StatsPage),
                _ => null
            };
            if (targetType is not null) DismissMusicDetailsForNavigation();
            if (targetType is not null && MainFrame.Content?.GetType() != targetType)
            {
                NavigateTo(targetType);
            }
        }

        private void SidebarBackButton_Click(object sender, RoutedEventArgs e)
        {
            HandleBackNavigation();
        }

        private void SidebarSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            NavigateToSettingsPage();
        }

        private async void Search_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
            => await SearchMusicAsync(args.QueryText);

        public void NavigateToPlayingDetailPage()
        {
            if (_isPageTransitioning) return;
            _isPageTransitioning = true;

            if (PlayingFrame.Visibility is Visibility.Collapsed)
            {
                var pendingCount = 1;
                void OnOneCompleted()
                {
                    if (Interlocked.Decrement(ref pendingCount) == 0)
                    {
                        _isPageTransitioning = false;
                        OpenPendingDetails();
                    }
                }
                _playingNavigation.Show(typeof(PlayingDetailPage), 300, onCompleted: OnOneCompleted);
                NavigationViewControl.Visibility = Visibility.Collapsed;
                ViewModel.AppViewModel.IsPlayingDetailVisible = true;
                ViewModel.AppViewModel.IsPointerOverTitleBar = false;
            }
            else
            {
                _isPageTransitioning = false;
            }
        }

        public void NavigatebackToMusicBrowsePage()
        {
            if (_isPageTransitioning) return;
            _isPageTransitioning = true;

            if (PlayingFrame.Visibility is Visibility.Visible)
            {
                var pendingCount = 1;
                void OnOneCompleted()
                {
                    if (Interlocked.Decrement(ref pendingCount) == 0)
                    {
                        _isPageTransitioning = false;
                        OpenPendingDetails();
                    }
                }
                _playingNavigation.Dismiss(300, onCompleted: OnOneCompleted);
                NavigationViewControl.Visibility = Visibility.Visible;
                ViewModel.AppViewModel.IsPlayingDetailVisible = false;
                ViewModel.AppViewModel.IsPointerOverTitleBar = true;
            }
            else
            {
                _isPageTransitioning = false;
            }
        }

        private void QueueTitle_Click(object sender, RoutedEventArgs args)
        {
            if (sender is not Button { Tag: Music music } button) return;
            int index = ListViewInteraction.IndexFromSource(button, CurrentPlayListView);
            long entry = index >= 0 ? ViewModel.AppViewModel.State.Queue.EntryIdAt(index) : 0;
            ShowMusicDetails(new MusicDetailsRequest(music, null, entry));
        }

        public void HandleBackNavigation()
        {
            if (_detailsPresenter.IsOpen)
            {
                CloseMusicDetails();
                return;
            }
            if (MainFrame.Content is GlobalMusicSearchPage)
            {
                BackFromSearch();
                return;
            }
            if (MainFrame.Content is PlayListPage playListPage && playListPage.ViewModel.IsInDetailMode)
            {
                playListPage.CollapseDetail();
                return;
            }
            // 返回键/全局热键在任意主页面都会进入这里；只让当前曲库页处理，
            // 避免单例 ViewModel 保留的详情状态影响其他主页面。
            if (MainFrame.Content is MusicBrowsePage)
            {
                App.Services.GetRequiredService<MusicBrowseViewModel>().BackButton();
            }
        }

        private void NavigationViewControl_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
        {
            HandleBackNavigation();
        }

        private void ProgressSlider_Loaded(object sender, RoutedEventArgs e)
        {
            var thumb = FindVisualChild<Thumb>(ProgressSlider);
            if (thumb is not null)
            {
                thumb.DragStarted += Thumb_DragStarted;
                thumb.DragCompleted += Thumb_DragCompleted;
                //thumb.DragDelta += (s, e) =>
                //{
                //    _progressToolTip?.Content = ViewModel.AppViewModel.ProgressSliderThumbTipText;
                //};
                //ToolTipService.SetToolTip(thumb, _progressToolTip);
                //_progressToolTip.Opened += (s, e) =>
                //    _progressToolTip.Content = ViewModel.AppViewModel.ProgressSliderThumbTipText;
            }
        }

        private void ProgressSlider_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.AppViewModel.IsMouseOverProgressBar = true;
        }

        private void ProgressSlider_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.AppViewModel.IsMouseOverProgressBar = false;
        }

        private void VolumeSlider_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.AppViewModel.IsMouseOverVolumeSlider = true;
        }

        private void VolumeButton_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var delta = e.GetCurrentPoint(VolumeButton).Properties.MouseWheelDelta;
            if (delta > 0)
            {
                ViewModel.AppViewModel.AdjustVolume(5);
            }
            else if (delta < 0)
            {
                ViewModel.AppViewModel.AdjustVolume(-5);
            }
            e.Handled = true;
        }

        private void VolumeSlider_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.AppViewModel.IsMouseOverVolumeSlider = false;
        }

        private void VolumeSlider_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (ViewModel.AppViewModel.IsMouseOverVolumeSlider)
            {
                var delta = e.GetCurrentPoint(VolumeSlider).Properties.MouseWheelDelta;
                if (delta > 0)
                {
                    ViewModel.AppViewModel.AdjustVolume(1);
                }
                else if (delta < 0)
                {
                    ViewModel.AppViewModel.AdjustVolume(-1);
                }
                e.Handled = true;
            }
        }

        private void Thumb_DragStarted(object sender, DragStartedEventArgs e)
        {
            ViewModel.AppViewModel.IsUserDraggingProgressSlider = true;
        }

        private void Thumb_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            ViewModel.AppViewModel.IsUserDraggingProgressSlider = false;
            var (_, totalMs) = ViewModel.AppViewModel.GetTimeProgressCache();
            long newPosMs = Math.Max(0, Math.Min((long)(ViewModel.AppViewModel.ProgressSlider * 1000), totalMs));
            ViewModel.AppViewModel.IsManualSelect = true;
            try
            {
                ViewModel.PlayerCommandService.ChangeWaveChannelTime(newPosMs);
            }
            finally { ViewModel.AppViewModel.IsManualSelect = false; }
        }

        private void CurrentPlayListView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (ListViewInteraction.IsAction(e.OriginalSource as DependencyObject, CurrentPlayListView)) return;
            int index = ListViewInteraction.IndexFromSource(e.OriginalSource as DependencyObject, CurrentPlayListView);
            if (index < 0 || index >= CurrentPlayListView.Items.Count) return;
            e.Handled = true;
            _ = App.Services.GetRequiredService<PlaybackCoordinator>().PlayAtAsync(index);
        }

        private void AutoScrollHover_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is AutoScrollView autoScrollView)
            {
                autoScrollView.IsPlaying = true;
            }
        }

        private void AutoScrollHover_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            if (sender is AutoScrollView autoScrollView)
            {
                autoScrollView.IsPlaying = false;
            }
        }

        private void AutoScrollHover_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is AutoScrollView autoScrollView)
            {
                autoScrollView.IsPlaying = false;
            }
        }

        private void CurrentPlayListButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentPlayListTeachingTip.IsOpen = true;
        }

        private void CurrentPlayListTeachingTipCloseButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentPlayListTeachingTip.IsOpen = false;
        }

        private async void LocateCurrentTrackButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CurrentPlayListTeachingTip.IsOpen) return;
            int index = ViewModel.LocateCurrentTrack();
            if (index < 0 || index >= CurrentPlayListView.Items.Count) return;
            CurrentPlayListView.SelectedIndex = index;
            await _queueCentering.LocateIndexAsync(index);
        }

        private void CurrentPlayListTeachingTip_Closed(TeachingTip sender, TeachingTipClosedEventArgs args)
            => _queueCentering.Cancel();

        private void CancelPlayingDetailButton_Click(object sender, RoutedEventArgs e)
        {
            NavigatebackToMusicBrowsePage();
        }

        private async void UpdatePushViewButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.AppUpdate.DismissBannerCommand.Execute(null);
            await SubView.UpdateReleaseDialog.ShowAsync(XamlRoot, ViewModel.AppUpdate);
        }
    }
}
