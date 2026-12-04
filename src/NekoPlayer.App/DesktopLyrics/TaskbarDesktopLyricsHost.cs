using Microsoft.UI.Dispatching;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.DesktopLyrics;

/// <summary>
/// 将只读歌词挂载为 Windows 任务栏子窗口，并保留原有的显示布局。
/// </summary>
internal sealed class TaskbarDesktopLyricsHost : IDesktopLyricsHost
{
    // The taskbar media strip is the compact cover + metadata + spectrum row in
    // DesktopLyricsWindow.xaml. Keep the host geometry in the same unit as the
    // visual tree so lyrics do not jump when the mode is first attached.
    private const int MediaPanelWidth = 280;
    private const int MediaPanelGap = 8;
    private const int MinimumLyricsWidth = 240;
    private const int MaximumLyricsWidth = 2400;
    private const int MinimumHorizontalOffset = -2000;
    private const int MaximumHorizontalOffset = 2000;

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;

    private const long WS_CHILD = 0x40000000L;
    private const long WS_POPUP = unchecked((int)0x80000000);
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_BORDER = 0x00800000L;

    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long PassiveStyles = WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TRANSPARENT;
    private const uint LWA_ALPHA = 0x00000002;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private IntPtr _lyricsHwnd;
    private IntPtr _taskbarHwnd;
    private DispatcherQueueTimer? _refreshTimer;
    private bool _disposed;
    private bool _visible = true;
    private readonly SaveDesktopLyricsState _savedBounds;
    private readonly Func<int> _getLyricsWidth;
    private readonly Func<int> _getHorizontalOffset;
    private TaskbarWindowBounds _currentBounds;
    private bool _hasCurrentBounds;

    public TaskbarDesktopLyricsHost(
        SaveDesktopLyricsState savedBounds,
        Func<int> getLyricsWidth,
        Func<int> getHorizontalOffset)
    {
        _savedBounds = savedBounds;
        _getLyricsWidth = getLyricsWidth;
        _getHorizontalOffset = getHorizontalOffset;
    }

    public DesktopLyricsMode Mode => DesktopLyricsMode.Taskbar;

    /// <summary>查询主任务栏当前真实客户区高度（DIP）；查询失败时回退 48 DIP。</summary>
    internal static double GetPrimaryTaskbarHeightDip()
    {
        try
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !WindowHelper.IsWindow(taskbar)) return 48.0;
            if (!GetClientRect(taskbar, out RECT client)) return 48.0;
            int pxHeight = client.Bottom - client.Top;
            if (pxHeight <= 0) return 48.0;
            uint dpi = GetDpiForWindow(taskbar);
            if (dpi == 0) dpi = 96;
            double dip = pxHeight * 96.0 / dpi;
            return Math.Clamp(dip, 32.0, 120.0);
        }
        catch
        {
            return 48.0;
        }
    }

    public void Attach(IntPtr hwnd, DispatcherQueue dispatcherQueue)
    {
        if (_disposed) return;
        _lyricsHwnd = hwnd;
        _refreshTimer ??= dispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(250);
        _refreshTimer.Tick -= OnRefreshTimerTick;
        _refreshTimer.Tick += OnRefreshTimerTick;
        _refreshTimer.Start();
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed || !_visible || _lyricsHwnd == IntPtr.Zero || !WindowHelper.IsWindow(_lyricsHwnd)) return;

        try
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !GetClientRect(taskbar, out RECT client))
            {
                ShowWindow(_lyricsHwnd, SW_HIDE);
                _taskbarHwnd = IntPtr.Zero;
                return;
            }
            int clientWidth = Math.Max(1, client.Right - client.Left);
            int clientHeight = Math.Max(1, client.Bottom - client.Top);
            bool horizontal = clientWidth >= clientHeight;

            long exStyle = GetWindowLongPtr(_lyricsHwnd, GWL_EXSTYLE).ToInt64();
            if (_taskbarHwnd != taskbar || GetParent(_lyricsHwnd) != taskbar || (exStyle & PassiveStyles) != PassiveStyles)
            {
                ShowWindow(_lyricsHwnd, SW_HIDE);
                _taskbarHwnd = IntPtr.Zero;
                if (!AttachToTaskbar(taskbar)) return;
                _taskbarHwnd = taskbar;
                _hasCurrentBounds = false;
            }

            TaskbarWindowBounds desired = GetDesiredBounds(clientWidth, clientHeight, horizontal);
            if (!_hasCurrentBounds || desired != _currentBounds)
            {
                ApplyBounds(desired);
            }
            else
            {
                if (!WindowHelper.IsWindowVisible(_lyricsHwnd))
                    ShowWindow(_lyricsHwnd, SW_SHOWNOACTIVATE);
                if (WindowHelper.GetWindow(_lyricsHwnd, 3) != IntPtr.Zero)
                {
                    // Explorer 可重排子窗口；恢复歌词绘制顺序时保持输入穿透。
                    SetWindowPos(_lyricsHwnd, HWND_TOP, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TaskbarDesktopLyricsHost] refresh failed: {ex}");
        }
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible) return;
        _visible = visible;
        if (!visible)
        {
            _refreshTimer?.Stop();
            if (_lyricsHwnd != IntPtr.Zero && WindowHelper.IsWindow(_lyricsHwnd))
                ShowWindow(_lyricsHwnd, SW_HIDE);
            return;
        }

        _refreshTimer?.Start();
        Refresh();
    }

    internal void ResetUserBounds()
    {
        if (_disposed) return;
        _savedBounds.TaskbarHasBounds = false;
        _hasCurrentBounds = false;
        Refresh();
    }

    internal void SetHorizontalOffset(int offset)
    {
        if (_disposed) return;
        _hasCurrentBounds = false;
        Refresh();
    }

    internal void SetLyricsWidth(int width)
    {
        if (_disposed) return;

        width = Math.Clamp(width, MinimumLyricsWidth, MaximumLyricsWidth);
        // 没有用户自定义边界时，重新计算默认居中布局，不把设置变化误记成拖动。
        if (!_savedBounds.TaskbarHasBounds)
        {
            _hasCurrentBounds = false;
            Refresh();
            return;
        }

        if (_taskbarHwnd == IntPtr.Zero || !GetClientRect(_taskbarHwnd, out RECT client))
        {
            _hasCurrentBounds = false;
            Refresh();
            return;
        }

        int clientWidth = Math.Max(1, client.Right - client.Left);
        int clientHeight = Math.Max(1, client.Bottom - client.Top);
        bool horizontal = clientWidth >= clientHeight;
        if (!horizontal)
        {
            Refresh();
            return;
        }

        int totalWidth = ScaleLayoutLength(MediaPanelWidth + MediaPanelGap + width);
        TaskbarWindowBounds savedBase = ClampBounds(
            new TaskbarWindowBounds(_savedBounds.TaskbarX, _savedBounds.TaskbarY, totalWidth, _savedBounds.TaskbarHeight),
            clientWidth, clientHeight, horizontal);
        SaveBounds(savedBase);
        _hasCurrentBounds = false;
        Refresh();
    }

    private TaskbarWindowBounds GetDesiredBounds(int clientWidth, int clientHeight, bool horizontal)
    {
        int offsetPx = horizontal
            ? ScaleSignedLayoutLength(Math.Clamp(_getHorizontalOffset(), MinimumHorizontalOffset, MaximumHorizontalOffset))
            : 0;

        if (_savedBounds.TaskbarHasBounds)
        {
            return ClampBounds(
                new TaskbarWindowBounds(_savedBounds.TaskbarX + offsetPx, _savedBounds.TaskbarY,
                    _savedBounds.TaskbarWidth, _savedBounds.TaskbarHeight),
                clientWidth, clientHeight, horizontal);
        }

        // 沿用任务栏中段的默认位置，在此基础上叠加整体水平平移偏移。
        int lyricsWidth = ScaleLayoutLength(Math.Clamp(_getLyricsWidth(), MinimumLyricsWidth, MaximumLyricsWidth));
        int width = horizontal
            ? Math.Min(clientWidth, ScaleLayoutLength(MediaPanelWidth + MediaPanelGap) + lyricsWidth)
            : clientWidth;
        int height = horizontal ? clientHeight : Math.Min(clientHeight, 260);
        int baseX = horizontal ? Math.Max(0, (clientWidth - width) / 2) : 0;
        int x = horizontal ? Math.Clamp(baseX + offsetPx, 0, Math.Max(0, clientWidth - width)) : 0;
        int y = horizontal ? 0 : Math.Max(0, (clientHeight - height) / 2);
        return new TaskbarWindowBounds(x, y, width, height);
    }

    private TaskbarWindowBounds ClampBounds(TaskbarWindowBounds bounds, int clientWidth, int clientHeight, bool horizontal)
    {
        int requestedMinimumWidth = horizontal
            ? ScaleLayoutLength(MediaPanelWidth + MediaPanelGap + MinimumLyricsWidth)
            : 240;
        int minWidth = Math.Min(clientWidth, requestedMinimumWidth);
        int minHeight = Math.Min(clientHeight, 32);
        int width = Math.Clamp(bounds.Width, minWidth, clientWidth);
        int height = Math.Clamp(bounds.Height, minHeight, clientHeight);
        int x = Math.Clamp(bounds.X, 0, Math.Max(0, clientWidth - width));
        int y = Math.Clamp(bounds.Y, 0, Math.Max(0, clientHeight - height));
        return new TaskbarWindowBounds(x, y, width, height);
    }

    private int ScaleLayoutLength(int dipLength)
    {
        uint dpi = _taskbarHwnd == IntPtr.Zero ? 96u : GetDpiForWindow(_taskbarHwnd);
        if (dpi == 0) dpi = 96;
        return Math.Max(1, (int)Math.Round(dipLength * dpi / 96d));
    }

    private int ScaleSignedLayoutLength(int dipLength)
    {
        if (dipLength == 0) return 0;
        uint dpi = _taskbarHwnd == IntPtr.Zero ? 96u : GetDpiForWindow(_taskbarHwnd);
        if (dpi == 0) dpi = 96;
        return (int)Math.Round(dipLength * dpi / 96d);
    }

    private void SaveBounds(TaskbarWindowBounds bounds)
    {
        _savedBounds.TaskbarHasBounds = true;
        _savedBounds.TaskbarX = bounds.X;
        _savedBounds.TaskbarY = bounds.Y;
        _savedBounds.TaskbarWidth = bounds.Width;
        _savedBounds.TaskbarHeight = bounds.Height;
    }

    private void ApplyBounds(TaskbarWindowBounds bounds)
    {
        if (_lyricsHwnd == IntPtr.Zero || !WindowHelper.IsWindow(_lyricsHwnd)) return;
        uint flags = SWP_NOACTIVATE | SWP_FRAMECHANGED;
        if (_visible) flags |= SWP_SHOWWINDOW;
        if (SetWindowPos(_lyricsHwnd, HWND_TOP, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags))
        {
            _currentBounds = bounds;
            _hasCurrentBounds = true;
        }
    }

    private bool AttachToTaskbar(IntPtr taskbar)
    {
        long style = GetWindowLongPtr(_lyricsHwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_BORDER);
        SetWindowLongPtr(_lyricsHwnd, GWL_STYLE, new IntPtr(style | WS_CHILD));

        SetParent(_lyricsHwnd, taskbar);
        if (GetParent(_lyricsHwnd) != taskbar) return false;

        long exStyle = GetWindowLongPtr(_lyricsHwnd, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST);
        SetWindowLongPtr(_lyricsHwnd, GWL_EXSTYLE, new IntPtr(exStyle | WS_EX_TOOLWINDOW | PassiveStyles));

        // 分层子窗口配合 TRANSPARENT 让鼠标命中任务栏下方控件，同时保留正常绘制。
        long appliedStyle = GetWindowLongPtr(_lyricsHwnd, GWL_EXSTYLE).ToInt64();
        return (appliedStyle & PassiveStyles) == PassiveStyles &&
            WindowHelper.SetLayeredWindowAttributes(_lyricsHwnd, 0, 255, LWA_ALPHA);
    }

    private void OnRefreshTimerTick(DispatcherQueueTimer sender, object args) => Refresh();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_refreshTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnRefreshTimerTick;
            _refreshTimer = null;
        }
        if (_lyricsHwnd != IntPtr.Zero && WindowHelper.IsWindow(_lyricsHwnd))
        {
            try
            {
                ShowWindow(_lyricsHwnd, SW_HIDE);
                SetParent(_lyricsHwnd, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TaskbarDesktopLyricsHost] detach failed: {ex}");
            }
        }
        _taskbarHwnd = IntPtr.Zero;
        _lyricsHwnd = IntPtr.Zero;
    }

    private readonly record struct TaskbarWindowBounds(int X, int Y, int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
