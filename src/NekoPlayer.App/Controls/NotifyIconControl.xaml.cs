using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Controls;

public sealed partial class NotifyIconControl : Microsoft.UI.Xaml.Controls.UserControl, IDisposable
{
    public TrayViewModel ViewModel { get; }
    private Icon? _trayIcon;

    public NotifyIconControl()
    {
        ViewModel = App.Services.GetRequiredService<TrayViewModel>();
        InitializeComponent();
        InitializeTrayIcon();
    }

    private void InitializeTrayIcon()
    {
        // 按可执行文件路径派生全新固定 GUID，使系统为新版图标建立独立托盘槽位，
        // 避免继续命中旧版 blue-cat IconSnapshot 缓存；同时保证不同副本隔离且同路径重启稳定。
        NotifyIcon.Id = CreateTrayIconGuid();

        string iconPath = WindowHelper.AppIconPath;
        if (File.Exists(iconPath))
        {
            int cx = Math.Max(16, WindowHelper.GetSystemMetrics(WindowHelper.SM_CXSMICON));
            int cy = Math.Max(16, WindowHelper.GetSystemMetrics(WindowHelper.SM_CYSMICON));
            _trayIcon = new Icon(iconPath, cx, cy);
            NotifyIcon.Icon = _trayIcon;
        }
        else
        {
            NotifyIcon.IconSource = new BitmapImage(new Uri("ms-appx:///Assets/icon.ico"));
        }
    }

    private static Guid CreateTrayIconGuid()
    {
        string scope = Environment.ProcessPath ?? AppContext.BaseDirectory;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}|NekoPlayerTrayV2"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        // Set RFC 4122 version 4 and variant bits for a well-formed deterministic GUID.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public void EnsureCreated()
    {
        Bindings.Update();
        if (!NotifyIcon.IsCreated) NotifyIcon.ForceCreate(enablesEfficiencyMode: false);
        if (!NotifyIcon.IsCreated) throw new InvalidOperationException("Unable to register the notification area icon.");
        if (_trayIcon is not null) NotifyIcon.UpdateIcon(_trayIcon);
    }

    public void Dispose()
    {
        ViewModel.Dispose();
        NotifyIcon?.Dispose();
        NotifyIcon = null;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
