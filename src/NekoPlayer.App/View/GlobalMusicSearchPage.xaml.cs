using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View;

public sealed partial class GlobalMusicSearchPage : Page
{
    public GlobalMusicSearchViewModel ViewModel { get; }
    private readonly AppViewModel _app;
    private bool _openingPlaylistMenu;

    public GlobalMusicSearchPage()
    {
        ViewModel = App.Services.GetRequiredService<GlobalMusicSearchViewModel>();
        _app = App.Services.GetRequiredService<AppViewModel>();
        InitializeComponent();
    }

    private async void Collect_Click(object sender, RoutedEventArgs args)
    {
        if (_openingPlaylistMenu || sender is not Button { Tag: GlobalMusicSearchResult result } button) return;
        _openingPlaylistMenu = true;
        try
        {
            var choices = await ViewModel.GetPlaylistChoicesAsync(result);
            if (!IsLoaded || !button.IsLoaded || !ReferenceEquals(button.Tag, result)) return;
            var menu = new MenuFlyout();
            if (choices is null || choices.Count == 0)
            {
                menu.Items.Add(new MenuFlyoutItem
                {
                    Text = ToolUtils.GetString(choices is null ? "NeteaseSongCollectionsUnavailable" : "NeteaseSongNoOwnedPlaylists"),
                    IsEnabled = false,
                });
            }
            else
            {
                foreach (var choice in choices)
                    menu.Items.Add(new MenuFlyoutItem
                    {
                        Text = choice.Name,
                        Icon = new SymbolIcon(choice.ContainsSong ? Symbol.Accept : Symbol.Folder),
                        Command = ViewModel.AddToPlaylistCommand,
                        CommandParameter = new GlobalSearchPlaylistSelection(result, choice.Id),
                        IsEnabled = !choice.ContainsSong,
                    });
            }
            menu.ShowAt(button);
        }
        finally { _openingPlaylistMenu = false; }
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        AppData.CurrentPage = typeof(GlobalMusicSearchPage);
        _app.IsBackBtnEnable = true;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        ViewModel.CancelSearch();
        _app.IsBackBtnEnable = false;
        base.OnNavigatedFrom(args);
    }
}
