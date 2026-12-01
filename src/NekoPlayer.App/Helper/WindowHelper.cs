using Microsoft.UI.Windowing;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WinUIMusicPlayer.Helper
{
    public static class WindowHelper
    {
        public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public const int SW_RESTORE = 9;
        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;

        public const int GWLP_WNDPROC = -4;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        public static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        public const int SM_CXSMICON = 49;
        public const int SM_CYSMICON = 50;

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        public static string AppIconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");

        public static void ApplyAppIcon(AppWindow? appWindow)
        {
            if (appWindow is null) return;
            string iconPath = AppIconPath;
            if (File.Exists(iconPath))
                appWindow.SetIcon(iconPath);
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const uint GW_HWNDPREV = 3;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint LWA_ALPHA = 0x00000002;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

        /// <summary>
        /// 为覆盖层窗口一次性设置 WS_EX_LAYERED 与不透明属性（幂等，已分层则跳过）。
        /// 穿透开关 <see cref="SetClickThrough"/> 只切 WS_EX_TRANSPARENT，LAYERED 必须常驻：
        /// 运行期增删 LAYERED 会在前后台切换时与 DWM 分层合成竞态，偶发整窗隐身。
        /// </summary>
        public static void EnsureLayered(IntPtr hWnd)
        {
            int exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_LAYERED) != 0) return;
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, (IntPtr)(exStyle | WS_EX_LAYERED));
            SetLayeredWindowAttributes(hWnd, 0, 255, LWA_ALPHA);
        }

        /// <summary>
        /// 整窗点击穿透开关（只切 WS_EX_TRANSPARENT，需配合 <see cref="EnsureLayered"/> 的常驻 LAYERED），
        /// 供置顶覆盖层窗口（如桌面歌词悬浮窗）使用。
        /// </summary>
        public static void SetClickThrough(IntPtr hWnd, bool enable)
        {
            int exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            exStyle = enable
                ? exStyle | WS_EX_TRANSPARENT
                : exStyle & ~WS_EX_TRANSPARENT;
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, exStyle);
        }

        /// <summary>覆盖层自愈：不抢焦点地恢复显示并重申置顶。锁定态歌词窗不进任务栏/Alt-Tab，
        /// 一旦被前后台切换偶发置为不可见/最小化即无恢复入口（表现为歌词"消失"）。</summary>
        public static void RestoreOverlay(IntPtr hWnd, bool topmost)
        {
            ShowWindow(hWnd, SW_SHOWNOACTIVATE);
            if (!topmost) return;
            SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        /// <summary>窗口不在置顶层或被任务栏（Shell_TrayWnd）压到后面时，无焦点重申置顶。</summary>
        public static void EnsureTopmost(IntPtr hWnd)
        {
            if (((int)GetWindowLongPtr(hWnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0 || IsBehindTaskbar(hWnd))
            {
                SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        private static bool IsBehindTaskbar(IntPtr hWnd)
        {
            // 点击任务栏会把 Shell_TrayWnd / Shell_SecondaryTrayWnd 推到 TOPMOST 层最顶端，
            // 此时本窗口仍带 WS_EX_TOPMOST 标志但 Z 序落在任务栏后面。沿 GW_HWNDPREV 向上检查即可检出。
            IntPtr prev = GetWindow(hWnd, GW_HWNDPREV);
            if (prev == IntPtr.Zero) return false;
            var className = new StringBuilder(64);
            for (int depth = 0; depth < 24 && prev != IntPtr.Zero; depth++)
            {
                className.Clear();
                if (GetClassName(prev, className, className.Capacity) > 0)
                {
                    string name = className.ToString();
                    if (name.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                prev = GetWindow(prev, GW_HWNDPREV);
            }
            return false;
        }

    }
}
