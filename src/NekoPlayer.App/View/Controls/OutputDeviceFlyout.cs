using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.Controls;

internal static class OutputDeviceFlyout
{
    internal static void Attach(Button button, AppViewModel model)
    {
        var flyout = new MenuFlyout();
        var logger = App.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OutputDeviceFlyout");
        bool open = false, refreshing = false, requested = false, watcherReady = false, defaultSubscribed = false;
        int generation = 0;
        DeviceWatcher? watcher = null;
        DispatcherQueueTimer? debounce = null;

        void Populate(bool enabled, string? status = null)
        {
            flyout.Items.Clear();
            foreach (var device in model.QuickOutputDevices)
            {
                flyout.Items.Add(new ToggleMenuFlyoutItem
                {
                    Text = OutputDeviceChoices.IsDefault(device) ? ToolUtils.GetString("OutputFollowSystemDefault") : device.Name,
                    IsChecked = ReferenceEquals(device, model.SelectedDevice),
                    IsEnabled = enabled && model.CanStartPlayback,
                    Command = model.SelectOutputDeviceCommand,
                    CommandParameter = device,
                });
            }
            if (status is not null)
                flyout.Items.Add(new MenuFlyoutItem { Text = ToolUtils.GetString(status), IsEnabled = false });
        }

        async Task RefreshAsync()
        {
            requested = true;
            if (refreshing) return;
            refreshing = true;
            try
            {
                do
                {
                    requested = false;
                    int version = generation;
                    if (!open || !button.IsLoaded) return;
                    Populate(false, "OutputDevicesRefreshing");
                    try
                    {
                        await model.GetWasapiDeviceAsync();
                        if (open && version == generation && button.IsLoaded) Populate(true);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "刷新音频输出设备失败");
                        if (open && version == generation && button.IsLoaded)
                            Populate(false, "OutputDevicesRefreshFailed");
                    }
                } while (open && requested);
            }
            catch (Exception ex)
            {
                // Opening/timer handlers do not await this task, so observe every failure here.
                logger.LogError(ex, "更新输出设备菜单失败");
                if (open && button.IsLoaded)
                {
                    flyout.Items.Clear();
                    flyout.Items.Add(new MenuFlyoutItem { Text = ToolUtils.GetString("OutputDevicesRefreshFailed"), IsEnabled = false });
                }
            }
            finally { refreshing = false; }
        }

        void DebounceTick(DispatcherQueueTimer sender, object args) => _ = RefreshAsync();
        void ScheduleRefresh(DeviceWatcher? source)
        {
            button.DispatcherQueue.TryEnqueue(() =>
            {
                if (!open || !button.IsLoaded || (source is not null && (!ReferenceEquals(source, watcher) || !watcherReady))) return;
                debounce?.Stop();
                debounce?.Start();
            });
        }
        void Added(DeviceWatcher sender, DeviceInformation args) => ScheduleRefresh(sender);
        void Updated(DeviceWatcher sender, DeviceInformationUpdate args) => ScheduleRefresh(sender);
        void EnumerationCompleted(DeviceWatcher sender, object args)
        {
            button.DispatcherQueue.TryEnqueue(() =>
            {
                if (!open || !ReferenceEquals(sender, watcher)) return;
                watcherReady = true;
                debounce?.Stop();
                debounce?.Start();
            });
        }
        void DefaultChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args) => ScheduleRefresh(null);

        void StopWatching()
        {
            open = false;
            generation++;
            requested = false;
            watcherReady = false;
            if (debounce is not null)
            {
                debounce.Stop();
                debounce.Tick -= DebounceTick;
                debounce = null;
            }
            if (defaultSubscribed)
            {
                try { MediaDevice.DefaultAudioRenderDeviceChanged -= DefaultChanged; }
                catch (Exception ex) { logger.LogWarning(ex, "取消系统默认输出设备监听失败"); }
                defaultSubscribed = false;
            }
            var previous = watcher;
            watcher = null;
            if (previous is not null)
            {
                previous.Added -= Added;
                previous.Updated -= Updated;
                previous.Removed -= Updated;
                previous.EnumerationCompleted -= EnumerationCompleted;
                try
                {
                    if (previous.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                        previous.Stop();
                }
                catch (Exception ex) { logger.LogWarning(ex, "停止音频设备监视失败"); }
            }
        }

        flyout.Opening += (_, _) =>
        {
            open = true;
            generation++;
            debounce = button.DispatcherQueue.CreateTimer();
            debounce.Interval = TimeSpan.FromMilliseconds(300);
            debounce.IsRepeating = false;
            debounce.Tick += DebounceTick;
            try
            {
                // Watch only while this menu is open; the engine owns playback endpoint recovery.
                watcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
                watcher.Added += Added;
                watcher.Updated += Updated;
                watcher.Removed += Updated;
                watcher.EnumerationCompleted += EnumerationCompleted;
                watcher.Start();
                MediaDevice.DefaultAudioRenderDeviceChanged += DefaultChanged;
                defaultSubscribed = true;
            }
            catch (Exception ex) { logger.LogWarning(ex, "启动音频设备监视失败，保留打开菜单时刷新"); }
            _ = RefreshAsync();
        };
        flyout.Closed += (_, _) => StopWatching();
        button.Unloaded += (_, _) =>
        {
            flyout.Hide();
            StopWatching();
        };
        button.ContextFlyout = flyout;
    }
}
