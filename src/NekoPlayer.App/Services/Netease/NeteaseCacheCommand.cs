using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services.Netease;

internal static class NeteaseCacheCommand
{
    internal static IRelayCommand<Music> Command { get; } = new RelayCommand<Music>(
        music => App.Services.GetRequiredService<NeteaseCacheQueueViewModel>().Enqueue(music), NeteaseCacheService.CanCache);

    internal static void NotifyCanExecuteChanged() => Command.NotifyCanExecuteChanged();
}
