using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.View.Controls;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View;

/// <summary>目录浏览视图；页面管理激活生命周期，目录状态与交互命令由会话 ViewModel 所有。</summary>
public sealed partial class FolderBrowsePage : Page
{
    private bool _ownsActivation;
    private readonly TaskCompletionSource<bool> _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FolderTreeMotion? _treeMotion;
    public FolderViewModel ViewModel { get; }
    /// <summary>Use the clicked node identity; playlist deletion never falls through to source deletion.</summary>
    private void FolderRow_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FolderBrowserNode node } row) return;
        e.Handled = true;
        if (!node.IsCloudRoot && !node.IsNeteasePlaylist) return;
        var item = new MenuFlyoutItem
        {
            Text = Utils.ToolUtils.GetString(node.IsNeteasePlaylist ? "LocalPlaylistRemoveAction" : "CloudSourceRemoveAction"),
            Icon = new FontIcon { Glyph = "\uE74D" },
            Command = node.IsNeteasePlaylist ? node.RemovePlaylistCommand : node.RemoveCloudSourceCommand,
            CommandParameter = node,
        };
        var flyout = new MenuFlyout();
        flyout.Items.Add(item);
        flyout.ShowAt(row, e.GetPosition(row));
    }

    public FolderBrowsePage()
    {
        ViewModel = App.Services.GetRequiredService<FolderViewModel>();
        _treeMotion = new FolderTreeMotion(ViewModel.VisibleNodes);
        InitializeComponent();
        _treeMotion.Attach(FolderTree, FolderMotionOverlay);
        NavigationCacheMode = NavigationCacheMode.Disabled;
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }
    public bool HasText(string text) => !string.IsNullOrEmpty(text);
    private async void Page_Loaded(object sender, RoutedEventArgs args)
    {
        if (_ownsActivation) return;
        if (_treeMotion is null)
        {
            _treeMotion = new FolderTreeMotion(ViewModel.VisibleNodes);
            _treeMotion.Attach(FolderTree, FolderMotionOverlay);
        }
        Bindings.Initialize();
        Bindings.Update();
        _ownsActivation = true;
        await ViewModel.ActivateAsync();
        _initialized.TrySetResult(_ownsActivation);
    }

    internal async Task<bool> LocateFolderAsync(FolderLocation location)
    {
        if (!await _initialized.Task || !IsLoaded) return false;
        if (!await ViewModel.SelectLocationAsync(location) || !IsLoaded) return false;
        FolderTree.ScrollIntoView(ViewModel.SelectedNode);
        return true;
    }

    internal async Task LocateTrackAsync(FolderLocation location, Music music)
    {
        if (!await _initialized.Task || !IsLoaded) return;
        if (await ViewModel.SelectLocationAsync(location) &&
            ReferenceEquals(ViewModel.AppViewModel.SelectedPlaybackMusic, music))
        {
            FolderTree.ScrollIntoView(ViewModel.SelectedNode);
            await DetailView.LocateTrackAsync(music);
        }
    }
    private async void LocateCurrentTrackButton_Click(object sender, RoutedEventArgs args)
        => await DetailView.LocateCurrentTrackAsync();

    private void CacheToggleAllButton_Click(object sender, RoutedEventArgs args)
        => DetailView.ToggleAllCacheSongs();

    private void Page_Unloaded(object sender, RoutedEventArgs args)
    {
        _initialized.TrySetResult(false);
        DeactivateView();
        DetachTreeMotion();
        Bindings.StopTracking();
    }
    private void DeactivateView()
    {
        if (!_ownsActivation) return;
        _ownsActivation = false;
        ViewModel.Deactivate();
    }
    private void DetachTreeMotion()
    {
        _treeMotion?.Dispose();
        _treeMotion = null;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        _initialized.TrySetResult(false);
        DeactivateView();
        DetachTreeMotion();
        base.OnNavigatedFrom(args);
    }
}
