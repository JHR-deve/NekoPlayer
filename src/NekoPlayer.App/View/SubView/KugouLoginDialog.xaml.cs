using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using NekoPlayer.Sources.Kugou.Auth;
using QRCoder;
using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.View.SubView;

/// <summary>酷狗音乐扫码登录对话框。</summary>
public sealed partial class KugouLoginDialog : ContentDialog
{
    private readonly KugouSourceService _service = App.Services.GetRequiredService<KugouSourceService>();
    private readonly DispatcherQueueTimer _timer;
    private readonly CancellationTokenSource _stop = new();
    private bool _polling;

    public bool SignedIn { get; private set; }

    public KugouLoginDialog()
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
            var ticket = await _service.BeginLoginAsync(_stop.Token);
            byte[] png = TryDecodeBase64Png(ticket.PngBase64) ?? RenderQrPng(ticket.LoginUrl);
            var image = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            QrImage.Source = image;
            StatusText.Text = ToolUtils.GetString("KugouQrWaiting");
            _timer.Start();
        }
        catch (Exception ex)
        {
            StatusText.Text = ToolUtils.GetString("KugouLoadFailed");
            App.GetLogger<KugouLoginDialog>().LogWarning(ex, "生成酷狗登录二维码失败");
        }
    }

    private static byte[]? TryDecodeBase64Png(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri)) return null;
        int comma = dataUri.IndexOf(',');
        string base64 = comma >= 0 ? dataUri[(comma + 1)..] : dataUri;
        try { return Convert.FromBase64String(base64); }
        catch { return null; }
    }

    private static byte[] RenderQrPng(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(8);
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
                case KugouQrState.Scanned:
                    StatusText.Text = ToolUtils.GetString("NeteaseQrScanned");
                    break;
                case KugouQrState.Expired:
                    _timer.Stop();
                    StatusText.Text = ToolUtils.GetString("NeteaseQrExpired");
                    RefreshButton.Visibility = Visibility.Visible;
                    break;
                case KugouQrState.Authorized:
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
            StatusText.Text = ToolUtils.GetString("KugouLoadFailed");
            App.GetLogger<KugouLoginDialog>().LogWarning(ex, "酷狗扫码轮询失败");
        }
        finally { _polling = false; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.Visibility = Visibility.Collapsed;
        await BeginAsync();
    }
}
