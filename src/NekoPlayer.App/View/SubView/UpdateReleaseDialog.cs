using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Windows.UI;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView;

/// <summary>展示 GitHub Release 更新日志、版本对比及应用内下载进度弹窗。</summary>
internal static class UpdateReleaseDialog
{
    private static bool _isOpen;

    public static async Task ShowAsync(XamlRoot xamlRoot, AppUpdateViewModel vm)
    {
        if (_isOpen || !vm.HasUpdate) return;
        _isOpen = true;
        try
        {

        bool isLight = AppSettings.ElementTheme == ElementTheme.Light
            || (AppSettings.ElementTheme == ElementTheme.Default && xamlRoot.Content is FrameworkElement fe && fe.ActualTheme == ElementTheme.Light);
        var cardBg = new SolidColorBrush(isLight ? Color.FromArgb(0x0D, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        var cardBorder = new SolidColorBrush(isLight ? Color.FromArgb(0x18, 0, 0, 0) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        var pillBg = new SolidColorBrush(isLight ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

        var logo = new Image
        {
            Width = 44,
            Height = 44,
            Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.altform-unplated_targetsize-256.png")),
        };

        var titleText = new TextBlock
        {
            Text = ToolUtils.GetString("UpdateDialogTitle"),
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
        };

        var releaseNameText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(vm.LatestReleaseTitle) ? vm.LatestVersionTag : vm.LatestReleaseTitle,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
        };

        var versionPill = new Border
        {
            Background = pillBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Child = new TextBlock
            {
                Text = vm.VersionTransitionText,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
            },
        };

        var metaParts = string.IsNullOrEmpty(vm.LatestAssetSizeText)
            ? vm.LatestPublishedText
            : string.IsNullOrEmpty(vm.LatestPublishedText)
                ? vm.LatestAssetSizeText
                : $"{vm.LatestPublishedText} · {vm.LatestAssetSizeText}";

        var metaText = new TextBlock
        {
            Text = metaParts,
            FontSize = 12,
            Opacity = 0.72,
            Visibility = string.IsNullOrEmpty(metaParts) ? Visibility.Collapsed : Visibility.Visible,
        };

        var headerMetaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { versionPill, metaText },
        };

        var headerRight = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { releaseNameText, headerMetaRow },
        };

        var headerGrid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetColumn(logo, 0);
        Grid.SetColumn(headerRight, 1);
        headerGrid.Children.Add(logo);
        headerGrid.Children.Add(headerRight);

        var changelogCard = new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Child = new ScrollViewer
            {
                MaxHeight = 290,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = MarkdownChangelogRenderer.Build(vm.LatestReleaseNotes),
            },
        };

        var errorBar = new InfoBar
        {
            Severity = InfoBarSeverity.Warning,
            IsClosable = false,
            IsOpen = vm.HasError,
            Message = vm.ErrorMessage,
            Visibility = vm.HasError ? Visibility.Visible : Visibility.Collapsed,
        };

        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = vm.DownloadProgress,
            IsIndeterminate = vm.IsDownloadIndeterminate,
        };

        var progressLabel = new TextBlock
        {
            Text = vm.DownloadProgressText,
            FontSize = 12,
            Opacity = 0.72,
        };

        var cancelBtn = new Button
        {
            Content = ToolUtils.GetString("UpdateCancelButton"),
            Padding = new Thickness(10, 4, 10, 4),
        };
        cancelBtn.Click += (_, _) => vm.CancelDownloadCommand.Execute(null);

        var progressFooter = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(progressLabel, 0);
        Grid.SetColumn(cancelBtn, 1);
        progressLabel.VerticalAlignment = VerticalAlignment.Center;
        progressFooter.Children.Add(progressLabel);
        progressFooter.Children.Add(cancelBtn);

        var progressPanel = new StackPanel
        {
            Spacing = 6,
            Visibility = vm.IsDownloading || vm.IsPreparingInstall ? Visibility.Visible : Visibility.Collapsed,
            Children = { progressBar, progressFooter },
        };

        var viewOnGitHubLink = new HyperlinkButton
        {
            Content = ToolUtils.GetString("UpdateOpenReleasePage"),
            Padding = new Thickness(0, 2, 0, 2),
        };
        viewOnGitHubLink.Click += (_, _) => { _ = vm.OpenReleasePageCommand.ExecuteAsync(null); };

        var body = new StackPanel
        {
            MinWidth = 440,
            MaxWidth = 540,
            Spacing = 12,
            Children = { headerGrid, changelogCard, errorBar, progressPanel, viewOnGitHubLink },
        };

        var dialog = new ContentDialog
        {
            Title = titleText,
            Content = body,
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };

        void SyncDialogState()
        {
            bool busy = vm.IsDownloading || vm.IsPreparingInstall;
            dialog.IsPrimaryButtonEnabled = !busy;
            dialog.PrimaryButtonText = busy ? ToolUtils.GetString("UpdateDownloading") : vm.PrimaryActionText;
            dialog.SecondaryButtonText = busy ? string.Empty : ToolUtils.GetString("UpdateSkipVersion");
            dialog.CloseButtonText = ToolUtils.GetString("UpdateRemindLater");
            progressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            progressBar.Value = vm.DownloadProgress;
            progressBar.IsIndeterminate = vm.IsDownloadIndeterminate;
            progressLabel.Text = vm.DownloadProgressText;
            cancelBtn.IsEnabled = vm.IsDownloading;
            errorBar.IsOpen = vm.HasError;
            errorBar.Message = vm.ErrorMessage;
            errorBar.Visibility = vm.HasError ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnVmChanged(object? s, PropertyChangedEventArgs e) => SyncDialogState();
        vm.PropertyChanged += OnVmChanged;

        dialog.PrimaryButtonClick += (sender, args) =>
        {
            if (vm.CanSelfUpdate)
            {
                args.Cancel = true;
                _ = vm.DownloadOrOpenReleaseCommand.ExecuteAsync(null);
            }
            else
            {
                _ = vm.OpenReleasePageCommand.ExecuteAsync(null);
            }
        };

        dialog.SecondaryButtonClick += (_, _) => vm.SkipVersionCommand.Execute(null);
        dialog.Closed += (_, _) => vm.PropertyChanged -= OnVmChanged;

        SyncDialogState();
        await dialog.ShowThemedAsync(xamlRoot);
        }
        finally
        {
            _isOpen = false;
        }
    }
}
