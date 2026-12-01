using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.ComponentModel;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView.Settings
{
    public sealed partial class AboutSettingsControl : UserControl
    {
        private ContentDialog? _thirdPartyDialog;
        private ContentDialog? _licenseDialog;
        private string _renderedChangelogKey = string.Empty;

        public SettingsViewModel ViewModel { get; }

        public AboutSettingsControl()
        {
            ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
            InitializeComponent();
            DataContext = this;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ViewModel.AppUpdate.PropertyChanged -= OnUpdatePropertyChanged;
            ViewModel.AppUpdate.PropertyChanged += OnUpdatePropertyChanged;
            RefreshInlineChangelog();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ViewModel.AppUpdate.PropertyChanged -= OnUpdatePropertyChanged;
            _thirdPartyDialog?.Hide();
            _thirdPartyDialog = null;
            _licenseDialog?.Hide();
            _licenseDialog = null;
        }

        private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName)
                || e.PropertyName is nameof(AppUpdateViewModel.HasUpdate) or nameof(AppUpdateViewModel.LatestReleaseNotes))
            {
                RefreshInlineChangelog();
            }
        }

        private void RefreshInlineChangelog()
        {
            if (!ViewModel.AppUpdate.HasUpdate)
            {
                if (_renderedChangelogKey.Length > 0)
                {
                    InlineChangelogHost.Children.Clear();
                    _renderedChangelogKey = string.Empty;
                }
                return;
            }

            string key = $"{ViewModel.AppUpdate.LatestVersionTag}\n{ViewModel.AppUpdate.LatestReleaseNotes}";
            if (string.Equals(_renderedChangelogKey, key, StringComparison.Ordinal)) return;

            InlineChangelogHost.Children.Clear();
            InlineChangelogHost.Children.Add(MarkdownChangelogRenderer.Build(ViewModel.AppUpdate.LatestReleaseNotes));
            _renderedChangelogKey = key;
        }

        private string GetCopyrightDescription()
        {
            return $"© {DateTime.Now.Year} {AppUpdateService.GitHubOwner}";
        }

        private async void ViewUpdateNotes_Click(object sender, RoutedEventArgs e)
        {
            await UpdateReleaseDialog.ShowAsync(XamlRoot, ViewModel.AppUpdate);
        }

        private void LicenseCard_Click(object sender, RoutedEventArgs e)
        {
            if (_licenseDialog is null)
            {
                _licenseDialog = new ContentDialog
                {
                    Title = ToolUtils.GetString("AboutLicenseDialogTitle"),
                    Content = new ScrollViewer
                    {
                        MaxHeight = 420,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true,
                            LineHeight = 20,
                            Text = ToolUtils.GetString("AboutLicenseDialogBody"),
                        },
                    },
                    CloseButtonText = ToolUtils.GetString("CloseButton"),
                    XamlRoot = this.XamlRoot,
                };
            }
            _ = _licenseDialog.ShowThemedAsync(XamlRoot);
        }

        private void ThirdParty_Click(object sender, RoutedEventArgs e)
        {
            if (_thirdPartyDialog is null)
            {
                _thirdPartyDialog = new ContentDialog
                {
                    Title = ToolUtils.GetString("ThirdPartyComponentsText"),
                    Content = new ScrollViewer
                    {
                        MaxHeight = 460,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true,
                            Text =
                                "Third-Party Open-Source Components & Licenses\r\n\r\n" +
                                "NekoPlayer is built upon and integrates the following open-source projects and libraries:\r\n\r\n" +
                                "## Upstream Attribution\r\n" +
                                "- original-sound-hq-player (https://github.com/Johnwikix/original-sound-hq-player): Upstream audio engine and WinUI player foundation, licensed under AGPL-3.0.\r\n\r\n" +
                                "## Audio Processing & Codecs\r\n" +
                                "- FFmpeg (9.0.1, audio-only minimal build): Audio decoding, resampling, and encoding (LGPL-2.1+; https://ffmpeg.org). Full license text accompanies the distribution in Licenses\\FFmpeg-LGPL-2.1.txt.\r\n" +
                                "- FFmpeg.AutoGen (9.0.1.1): .NET bindings for FFmpeg (MIT).\r\n" +
                                "- WavPack: DSD and WavPack audio decoding (BSD). License text in Licenses\\WavPack.txt.\r\n" +
                                "- z440.atl.core (7.20.1): Audio tag and metadata reading/writing (MIT).\r\n\r\n" +
                                "## UI, Graphics & Windowing\r\n" +
                                "- Microsoft.WindowsAppSDK (2.6.5) / WinUI 3: Desktop UI framework (MIT).\r\n" +
                                "- Microsoft.Graphics.Win2D (1.4.0): Hardware-accelerated 2D graphics and shader effects (MIT).\r\n" +
                                "- CommunityToolkit.WinUI.Controls / Collections & CommunityToolkit.Mvvm (8.4.2): WinUI controls and MVVM toolkit (MIT).\r\n" +
                                "- H.NotifyIcon.WinUI (2.4.1): System tray icon and context menu integration (MIT).\r\n" +
                                "- WinUIEx (2.9.3): WinUI windowing extensions (Apache-2.0).\r\n\r\n" +
                                "## Lyrics, Phonetics & Storage\r\n" +
                                "- Lyricify.Lyrics.Helper: Multi-format lyrics parsing (Apache-2.0).\r\n" +
                                "- csharp-pinyin (1.0.1), csharp-kana (1.0.2), LibNMeCab (0.10.2), Microsoft.PinYinConverter (1.0.0), @romanize/korean: Local lyrics pronunciation and transliteration engines.\r\n" +
                                "- sqlite-net-pcl (1.11.285): Local SQLite library storage (MIT).\r\n" +
                                "- Serilog (4.4.0) & QRCoder (1.9.0): Structured diagnostics logging (Apache-2.0) and QR code rendering (MIT).\r\n\r\n" +
                                "Full license texts shipped with the application are located in the Licenses\\ directory.",
                        },
                    },
                    CloseButtonText = ToolUtils.GetString("CloseButton"),
                    XamlRoot = this.XamlRoot,
                };
            }
            _ = _thirdPartyDialog.ShowThemedAsync(XamlRoot);
        }
    }
}
