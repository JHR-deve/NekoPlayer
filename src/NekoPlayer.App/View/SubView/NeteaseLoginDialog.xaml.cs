using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using NekoPlayer.Sources.Netease.Auth;
using QRCoder;
using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.View.SubView;

/// <summary>扫码登录。二维码本地渲染，轮询状态；授权成功后关闭并返回 Primary。</summary>
public sealed partial class NeteaseLoginDialog : ContentDialog
{
    private readonly NeteaseSourceService _service = App.Services.GetRequiredService<NeteaseSourceService>();
    private readonly DispatcherQueueTimer _timer;
    private readonly CancellationTokenSource _stop = new();
    private bool _polling;

    /// <summary>ContentDialog.Hide() 无法指定返回值，登录结果由本属性传出。</summary>
    public bool SignedIn { get; private set; }

    public NeteaseLoginDialog()
    {
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += async (_, _) => await PollAsync();
        Closed += (_, _) => { _timer.Stop(); _stop.Cancel(); };
        Loaded += async (_, _) => await BeginAsync();
    }

    private async Task BeginAsync()
    {
        _timer.Stop();
        try
        {
            StatusText.Text = ToolUtils.GetString("NeteaseQrPreparing");
            string url = await _service.BeginLoginAsync(_stop.Token);
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            byte[] png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            QrImage.Source = image;
            StatusText.Text = ToolUtils.GetString("NeteaseQrWaiting");
            _timer.Start();
        }
        catch (Exception ex)
        {
            StatusText.Text = ToolUtils.GetString("NeteaseLoadFailed");
            App.GetLogger<NeteaseLoginDialog>().LogWarning(ex, "生成网易云登录二维码失败");
        }
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var state = await _service.PollLoginAsync(_stop.Token);
            switch (state)
            {
                case QrLoginState.Scanned:
                    StatusText.Text = ToolUtils.GetString("NeteaseQrScanned");
                    break;
                case QrLoginState.Expired:
                    _timer.Stop();
                    StatusText.Text = ToolUtils.GetString("NeteaseQrExpired");
                    RefreshButton.Visibility = Visibility.Visible;
                    break;
                case QrLoginState.Authorized:
                    _timer.Stop();
                    StatusText.Text = ToolUtils.GetString("NeteaseQrAuthorized");
                    SignedIn = true;
                    Hide();
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _timer.Stop();
            StatusText.Text = ToolUtils.GetString("NeteaseLoadFailed");
            App.GetLogger<NeteaseLoginDialog>().LogWarning(ex, "网易云扫码轮询失败");
        }
        finally { _polling = false; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.Visibility = Visibility.Collapsed;
        await BeginAsync();
    }
}
