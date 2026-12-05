using H.NotifyIcon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Serilog;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.System.UserProfile;
using WinUIMusicPlayer.DesktopLyrics;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.NavigationService;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.View;
using WinUIMusicPlayer.ViewModel;
using WinUIMusicPlayer.ViewModel.Controls;
using WinUIMusicPlayer.ViewModel.Pages;
using WinUIMusicPlayer.WebService;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIMusicPlayer
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        public static MainWindow MainWindow { get; set; }
        public static IServiceProvider Services { get; private set; }
        private static ILogger<App> _logger;
        private readonly SingleInstanceEndpoint _activation;

        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NekoPlayer", "Logs");

        public static ILogger<T> GetLogger<T>()
        {
            return Services.GetRequiredService<ILogger<T>>();
        }
        private static readonly IHost _host = Host.CreateDefaultBuilder()
            .ConfigureLogging((context, logging) =>
            {
                logging.ClearProviders();
                var logDirectory = LogDirectory;
                if (!Directory.Exists(logDirectory))
                {
                    Directory.CreateDirectory(logDirectory);
                }
                var logFilePath = Path.Combine(logDirectory, "WinUIMusicPlayer-.log");
                Serilog.Log.Logger = new LoggerConfiguration()
                     .MinimumLevel.Information()
                     .WriteTo.File(
                         logFilePath,
                         rollingInterval: RollingInterval.Day,
                         retainedFileCountLimit: 30,
                         outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                     .CreateLogger();
                logging.AddSerilog(Serilog.Log.Logger);
                // 设置日志级别
                logging.SetMinimumLevel(LogLevel.Information);
                logging.AddFilter("Microsoft", LogLevel.Warning);
                logging.AddFilter("System", LogLevel.Warning);
                logging.AddFilter("WinUIMusicPlayer", LogLevel.Information);
            })
             .ConfigureServices((context, services) =>
             {
                 services.AddHostedService<AppInitializerService>();
                 services.AddSingleton<AppLifecycle>();
                 services.AddSingleton<WinUIMusicPlayer.State.AppState>();
                 services.AddSingleton(sp => sp.GetRequiredService<WinUIMusicPlayer.State.AppState>().Library);
                 services.AddSingleton<LibraryQueries>();
                 services.AddSingleton<LibraryProjectionService>();
                 services.AddSingleton<PlaybackProgressService>();
                 services.AddSingleton<PlaybackCoordinator>();
                 services.AddSingleton<WinUIMusicPlayer.Services.WebDav.WebDavTransport>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Netease.NeteaseSourceService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Netease.NeteaseLibraryService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Netease.NeteaseCacheService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Kugou.KugouSourceService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Kugou.KugouLibraryService>();
                 services.AddSingleton<WinUIMusicPlayer.ViewModel.KugouSourceViewModel>();
                 services.AddSingleton(p => new NeteaseCacheQueueViewModel(p.GetRequiredService<AppViewModel>(),
                     p.GetRequiredService<WinUIMusicPlayer.Services.Netease.NeteaseCacheService>(),
                     p.GetRequiredService<ApplicationTasks>(), p.GetRequiredService<LibraryNavigationService>(),
                     p.GetRequiredService<ILogger<NeteaseCacheQueueViewModel>>()));
                 services.AddSingleton<WinUIMusicPlayer.ViewModel.NeteaseSourceViewModel>();
                 services.AddSingleton<WinUIMusicPlayer.Services.WebDav.RemoteAudioCache>();
                 services.AddSingleton<WebDavLibraryService>();
                 services.AddSingleton<MusicSourceFilterViewModel>();
                 services.AddSingleton<RemotePlaybackService>();
                 services.AddSingleton<ApplicationTasks>();
                 services.AddSingleton<UsbExportCoordinator>();
                 services.AddSingleton<SettingsCoordinator>();
                 services.AddSingleton<ApplicationFontService>();
                 services.AddSingleton<HotKeyService>();
                 services.AddSingleton<ShellService>();
                 services.AddSingleton<LibraryTrackActions>();
                 services.AddSingleton<LyricsLoader>();
                 services.AddSingleton<CoverPresentationService>();
                 services.AddSingleton<SettingsActions>();
                 services.AddSingleton<LibraryBrowseCoordinator>();
                 services.AddSingleton<EditorSessions>();
                 services.AddSingleton<OutputDeviceService>();
                 services.AddSingleton<LyricsPresentationService>();
                 services.AddSingleton(sp => new LyricsColorFeedbackStore(
                     System.IO.Path.Combine(Helper.AppPaths.LocalData, "LyricsColorPreferences.json"),
                     sp.GetRequiredService<ILogger<LyricsColorFeedbackStore>>()));
                 services.AddSingleton<SettingsSnapshotFactory>();
                 services.AddSingleton<StartupCoordinator>();
                 services.AddSingleton<ShutdownCoordinator>();
                 services.AddSingleton<AudioProcessService>();
                 services.AddSingleton<PlaybackStatePersistence>();
                 services.AddSingleton<PlaybackCommands>();
                 services.AddSingleton<OneShotPlaybackService>();
                 services.AddSingleton<TrayViewModel>();
                 services.AddSingleton<LibraryWatcherService>();
                 services.AddSingleton<AudioSettingsSynchronizer>();
                 services.AddSingleton<AudioConversionViewModel>();
                 services.AddHostedService<MetadataWriteService>();
                 services.AddTransient<INavigationService, NavigationService>();
                 services.AddSingleton(sp => new LibraryNavigationService(
                     () => sp.GetRequiredService<MainPage>(), sp.GetRequiredService<ILogger<LibraryNavigationService>>()));
                 services.AddSingleton<INavigationServiceFactory, NavigationServiceFactory>();
                 services.AddSingleton<MainWindow>();
                 services.AddSingleton<MainPage>();
                 services.AddSingleton<PlayingDetailPage>(sp =>
                 {
                     var page = new PlayingDetailPage(sp.GetRequiredService<PlayingDetailViewModel>());
                     sp.GetRequiredService<ShutdownCoordinator>().RegisterCleanup(page.Dispose);
                     return page;
                 });
                 services.AddSingleton<MainViewModel>();
                 services.AddSingleton<AppViewModel>();
                 services.AddSingleton<AppUpdateService>(sp =>
                 {
                     var service = new AppUpdateService(
                         sp.GetRequiredService<WinUIMusicPlayer.State.AppState>(),
                         sp.GetRequiredService<NotificationService>(),
                         sp.GetRequiredService<ILogger<AppUpdateService>>());
                     var shutdown = sp.GetRequiredService<ShutdownCoordinator>();
                     shutdown.RegisterStop(service.StopAsync);
                     shutdown.RegisterCleanup(service.Dispose);
                     return service;
                 });
                 services.AddSingleton<AppUpdateViewModel>();
                 services.AddSingleton<MusicBrowseViewModel>();
                 services.AddSingleton<DesktopLyricsViewModel>();
                 services.AddSingleton<AddFolderViewModel>();
                 services.AddSingleton<IMusicDetailsEditorFactory, MusicDetailsEditorFactory>();
                 services.AddSingleton<ISpectrogramService, SpectrogramService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.AudioAnalysis.AudioAnalysisService>();
                 services.AddSingleton<WinUIMusicPlayer.Services.AudioAnalysis.IAudioAnalysisSettingsSource>(sp => sp.GetRequiredService<WinUIMusicPlayer.Services.AudioAnalysis.AudioAnalysisService>());
                 services.AddSingleton<WinUIMusicPlayer.ViewModel.Pages.AnalysisSettingsViewModel>();
                 services.AddSingleton<FolderAccessService>();
                 services.AddSingleton<SettingsViewModel>();
                 services.AddSingleton<LlmTranslationService>();
                 services.AddSingleton<ILlmTranslationService>(sp => sp.GetRequiredService<LlmTranslationService>());
                 services.AddTransient<DspSettingsViewModel>();
                 services.AddSingleton<CurvePresetService>();
                 services.AddTransient<ConvolutionCurveViewModel>();
                 services.AddSingleton<AlbumViewModel>();
                 services.AddSingleton<FavouritePlayListViewModel>();
                 services.AddSingleton<ArtistViewModel>();
                 services.AddSingleton<FolderViewModel>();
                 services.AddSingleton<PlayListViewModel>();
                 services.AddSingleton<SongListViewModel>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Netease.NeteaseSongCollections>();
                 services.AddSingleton(p => new GlobalMusicSearchViewModel(p.GetRequiredService<AppViewModel>(),
                     p.GetRequiredService<MusicDatabaseService>(), p.GetRequiredService<WinUIMusicPlayer.Services.Netease.NeteaseSourceService>(),
                     p.GetRequiredService<WinUIMusicPlayer.Services.Netease.NeteaseSongCollections>(),
                     p.GetRequiredService<WinUIMusicPlayer.Services.Kugou.KugouSourceService>(),
                     p.GetRequiredService<PlaybackCoordinator>(),
                     p.GetRequiredService<ApplicationTasks>(), p.GetRequiredService<ILogger<GlobalMusicSearchViewModel>>()));
                 services.AddSingleton<HomeViewModel>();
                 services.AddSingleton<PlayingDetailViewModel>();
                 services.AddSingleton<StatsViewModel>();
                 services.AddSingleton<PlaylistDetailViewModel>();
                 services.AddSingleton<SystemMediaControlsService>();
                 services.AddSingleton<AudioConverterService>();
                 services.AddSingleton<UsbDeviceService>();
                 services.AddSingleton<NotificationService>(sp =>
                 {
                     var service = new NotificationService(sp.GetRequiredService<ILogger<NotificationService>>());
                     sp.GetRequiredService<ShutdownCoordinator>().RegisterCleanup(service.Dispose);
                     return service;
                 });
                 services.AddSingleton<WinUIMusicPlayer.Services.Lyrics.LyricsParser>();
                 services.AddSingleton<WinUIMusicPlayer.Services.Lyrics.LyricsRomanizer>(_ => new());
                 services.AddSingleton<WinUIMusicPlayer.Services.Lyrics.LyricsOnlineSearch>();
                 services.AddSingleton<LyricsRefreshService>();
                 services.AddSingleton<IpcService>();
                 services.AddSingleton<BassPlayerCommandService>();
                 services.AddSingleton<RecentPlaybackStore>();
                 services.AddSingleton<PlaybackStatsService>();
                 services.AddSingleton<MusicDatabaseService>();
                 services.AddSingleton<LrcService>(sp =>
                 {
                     var service = new LrcService(sp.GetRequiredService<ILogger<LrcService>>(),
                         sp.GetRequiredService<Services.Netease.NeteaseSourceService>(),
                         sp.GetRequiredService<Services.Kugou.KugouSourceService>());
                     sp.GetRequiredService<ShutdownCoordinator>().RegisterCleanup(service.Dispose);
                     return service;
                 });
             }).Build();

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        internal App(SingleInstanceEndpoint activation)
        {
            _activation = activation;
            WinUIMusicPlayer.Utils.AudioMetadataTags.ConfigureTitleReading();
            GCSettings.LatencyMode = GCLatencyMode.Interactive;
            this.InitializeComponent();
            Services = _host.Services;
            _logger = Services.GetRequiredService<ILogger<App>>();
            UiLayoutDiagnostics.Initialize(LogDirectory, () => MainWindow?.Content,
                message => _logger.LogWarning("{Diagnostic}", message));
            UnhandledException += App_UnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            //AppDomain.CurrentDomain.FirstChanceException += CurrentDomain_FirstChanceException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
            _logger.LogInformation("应用程序初始化开始");
            var systemLanguages = GlobalizationPreferences.Languages;
            if (systemLanguages[0].StartsWith("zh"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "zh-CN";
                AppData.SystemLanguage = "zh";
            }
            else if (systemLanguages[0].StartsWith("es"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "es";
                AppData.SystemLanguage = "es";
            }
            else if (systemLanguages[0].StartsWith("ja"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "ja";
                AppData.SystemLanguage = "ja";
            }
            else if (systemLanguages[0].StartsWith("ru"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "ru";
                AppData.SystemLanguage = "ru";
            }
            else if (systemLanguages[0].StartsWith("de"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "de";
                AppData.SystemLanguage = "de";
            }
            else if (systemLanguages[0].StartsWith("tr"))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "tr";
                AppData.SystemLanguage = "tr";
            }
            else
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "en";
                AppData.SystemLanguage = "en";
            }
            //Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "tr";
            //AppData.SystemLanguage = "tr";
            // PrimaryLanguageOverride 只影响 WinRT 资源解析；.NET 的 CurrentUICulture 仍跟随系统 UI 语言，
            // 会让统计页星期/月份等 .NET 格式化文本与应用语言不一致。此处取最终生效的应用语言，
            // 同步线程 UI 文化；必须放在所有 PrimaryLanguageOverride 赋值之后。
            try
            {
                var appUiCulture = new CultureInfo(Microsoft.Windows.Globalization.ApplicationLanguages.Languages[0]);
                CultureInfo.DefaultThreadCurrentUICulture = appUiCulture;
                CultureInfo.CurrentUICulture = appUiCulture;
            }
            catch (CultureNotFoundException)
            {
                // 应用语言标签映射不到 .NET 文化时保持系统默认
            }
        }

        private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            var exception = e.Exception;
            if (exception is LayoutCycleException) UiLayoutDiagnostics.Capture(exception);
            var errorMessage = new StringBuilder();
            errorMessage.AppendLine($"未处理异常发生：");
            errorMessage.AppendLine($"异常类型：{exception.GetType().FullName}");
            errorMessage.AppendLine($"异常消息：{exception.Message}");
            errorMessage.AppendLine($"堆栈跟踪：{exception.StackTrace}");
            _logger.LogCritical(e.Exception, "应用程序未处理异常: {Message}", errorMessage);
            e.Handled = true;
        }

        private void CurrentDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                _logger.LogCritical(exception, "应用程序域未处理异常: {Message}", exception.Message);
            }
            else
            {
                _logger.LogCritical("应用程序域未处理异常: {ExceptionObject}", e.ExceptionObject);
            }
        }

        private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            _logger.LogError(e.Exception, "任务调度器未观察到的异常: {Message}", e.Exception.Message);
            e.SetObserved();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected async override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            try
            {
                Services.GetRequiredService<ShutdownCoordinator>().RegisterStop(_activation.StopAsync);
                string? activatedFilePath = ActivationFileResolver.CapturePath();
                if (activatedFilePath is not null)
                {
                    Services.GetRequiredService<OneShotPlaybackService>().Begin(activatedFilePath);
                }
                _activation.Attach(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread(), HandleActivation,
                    ex => _logger.LogWarning(ex, "单实例激活请求处理失败"));
                await _host.StartAsync();
                if (Services.GetRequiredService<AppLifecycle>().Phase == AppPhase.Stopping) return;
                Services.GetRequiredService<ShutdownCoordinator>().HostStarted(() => _host.StopAsync());
                var startup = Services.GetRequiredService<StartupCoordinator>();
                bool trial = PortableUpdateTrial.IsActive;
                if (trial)
                    await startup.ConfirmUpdateStartupAsync();
                if (Services.GetRequiredService<AppLifecycle>().Phase != AppPhase.Stopping)
                    startup.EnableInteraction(trial);

            }
            catch (OperationCanceledException) when (Services.GetRequiredService<AppLifecycle>().Phase == AppPhase.Stopping) { }
            catch (Exception ex)
            {
                Services.GetRequiredService<AppLifecycle>().TransitionTo(AppPhase.Failed);
                _logger?.LogCritical(ex, "应用程序启动失败: {Message}", ex.Message);
                if (!PortableUpdateTrial.IsActive) ShowStartupErrorBox(ex);
                ExitDuringStartup(1);
            }
        }

        private void HandleActivation(string? path)
        {
            if (Services.GetRequiredService<AppLifecycle>().Phase == AppPhase.Stopping) return;
            if (path is not null && MusicFileTypes.Contains(Path.GetExtension(path)))
                Services.GetRequiredService<OneShotPlaybackService>().PlayNow(path);
            Services.GetRequiredService<ShellService>().ShowMainWindow();
        }

        internal static void ExitDuringStartup(int exitCode = 0) => _ = ExitApplicationAsync(exitCode);

        private static void ShowStartupErrorBox(Exception ex)
        {
            string text = $"应用程序启动失败，即将退出。\r\n\r\n" +
                          $"异常：{ex.Message}\r\n\r\n" +
                          $"详细信息已记录到日志：{LogDirectory}";
            Win32MessageBox(IntPtr.Zero, text, "启动失败", 0x10 | 0x0);
        }

        [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
        private static extern int Win32MessageBox(IntPtr hWnd, string text, string caption, uint type);

        public static Task Current_Exit() => ExitApplicationAsync(0);

        private static async Task ExitApplicationAsync(int exitCode)
        {
            if (!await Services.GetRequiredService<ShutdownCoordinator>().ShutdownAsync()) return;
            try { Log.CloseAndFlush(); } catch { }
            Environment.Exit(exitCode);
        }
    }
}
