using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.System;
using WinRT.Interop;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Helper
{
    public enum ShortcutId
    {
        PlayOrPauseSong,
        NextSong,
        PreviousSong,
        VolumeUp,
        VolumeDown,
        TogglePlayingDetail,
        Back,
        ShowWindow,
        ToggleFullScreen,
        ZoomIn,
        ZoomOut,
        ResetZoom,
        ToggleDesktopLyrics,
        ToggleDesktopLyricsLock,
        ToggleDesktopLyricsKaraoke,
        ResetDesktopLyrics,
    }

    public static class GlobalHotKeyHook
    {
        private static readonly Dictionary<int, Action> _actions = [];
        private static readonly Dictionary<int, List<string>> _keys = [];
        private static readonly Dictionary<int, NormalizedShortcut> _normalizedKeys = [];
        private static readonly HashSet<ShortcutId> _conflicts = [];

        public static event EventHandler? ConflictsChanged;

        public static IReadOnlyCollection<ShortcutId> Conflicts => _conflicts;

        public static void UpdateHotKey(Window window, ShortcutId id, List<string> keys, Action action)
        {
            if (window is null) return;
            UnregisterHotKey(window, id);
            RegisterHotKey(window, id, keys, action);
        }

        public static void ClearAll(Window window)
        {
            if (window is null) return;
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            foreach (var id in _actions.Keys)
            {
                NativeMethods.UnregisterHotKey(hwnd, id);
            }
            _actions.Clear();
            _keys.Clear();
            _normalizedKeys.Clear();
            if (_conflicts.Count > 0)
            {
                _conflicts.Clear();
                ConflictsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static void RegisterHotKey(Window window, ShortcutId id, List<string> keys, Action action)
        {
            if (keys is not { Count: > 0 }) return;

            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            var (modifiers, key) = ParseModifiersAndKey(keys);
            if (key == VirtualKey.None) return;

            if (NativeMethods.RegisterHotKey(hwnd, (int)id, (uint)modifiers, (uint)key))
            {
                _actions[(int)id] = action;
                _keys[(int)id] = keys;
                _normalizedKeys[(int)id] = new NormalizedShortcut(modifiers, NormalizeKey(key));
                if (_conflicts.Remove(id))
                {
                    ConflictsChanged?.Invoke(null, EventArgs.Empty);
                }
            }
            else if (_conflicts.Add(id))
            {
                ConflictsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static void UnregisterHotKey(Window window, ShortcutId id)
        {
            if (window is not null)
            {
                IntPtr hwnd = WindowNative.GetWindowHandle(window);
                NativeMethods.UnregisterHotKey(hwnd, (int)id);
            }
            _actions.Remove((int)id);
            _keys.Remove((int)id);
            _normalizedKeys.Remove((int)id);
            if (_conflicts.Remove(id))
            {
                ConflictsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        public static bool IsHotKeyRegistered(ShortcutId id)
        {
            return _actions.ContainsKey((int)id);
        }

        public static bool IsHotKeyRegistered(List<string>? keys)
        {
            if (!TryNormalize(keys, out var target)) return false;
            return _normalizedKeys.ContainsValue(target);
        }

        public static bool IsRegisteredKeyDown(bool ctrl, bool shift, bool alt, bool win, VirtualKey key)
        {
            HotKeyModifiers actualMods = HotKeyModifiers.MOD_NONE;
            if (ctrl) actualMods |= HotKeyModifiers.MOD_CONTROL;
            if (shift) actualMods |= HotKeyModifiers.MOD_SHIFT;
            if (alt) actualMods |= HotKeyModifiers.MOD_ALT;
            if (win) actualMods |= HotKeyModifiers.MOD_WIN;

            var target = new NormalizedShortcut(actualMods, NormalizeKey(key));
            return _normalizedKeys.ContainsValue(target);
        }

        internal static bool TryNormalize(List<string>? keys, out NormalizedShortcut normalized)
        {
            if (keys is not { Count: > 0 })
            {
                normalized = default;
                return false;
            }

            var (modifiers, key) = ParseModifiersAndKey(keys);
            if (key == VirtualKey.None)
            {
                normalized = default;
                return false;
            }

            normalized = new NormalizedShortcut(modifiers, NormalizeKey(key));
            return true;
        }

        private static VirtualKey NormalizeKey(VirtualKey key)
        {
            if (key == VirtualKey.Add) return (VirtualKey)187;
            if (key == VirtualKey.Subtract) return (VirtualKey)189;
            if (key is >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9)
                return VirtualKey.Number0 + (key - VirtualKey.NumberPad0);
            return key;
        }

        /// <summary>
        /// 返回 <see cref="ShortcutId"/> 的本地化显示名，供冲突提示等 UI 使用。
        /// 取值来自 <c>GlobalHotKeyConflict*</c> 资源键（与设置页 <c>SettingsPage*Shortcut.Text</c> 同款）。
        /// </summary>
        public static string GetDisplayName(ShortcutId id)
        {
            string key = id switch
            {
                ShortcutId.PlayOrPauseSong => "GlobalHotKeyConflictPlayPause",
                ShortcutId.NextSong => "GlobalHotKeyConflictNextSong",
                ShortcutId.PreviousSong => "GlobalHotKeyConflictPreviousSong",
                ShortcutId.VolumeUp => "GlobalHotKeyConflictVolumeUp",
                ShortcutId.VolumeDown => "GlobalHotKeyConflictVolumeDown",
                ShortcutId.TogglePlayingDetail => "GlobalHotKeyConflictTogglePlayingDetail",
                ShortcutId.Back => "GlobalHotKeyConflictBack",
                ShortcutId.ShowWindow => "GlobalHotKeyConflictShowWindow",
                ShortcutId.ToggleFullScreen => "GlobalHotKeyConflictToggleFullScreen",
                ShortcutId.ZoomIn => "GlobalHotKeyConflictZoomIn",
                ShortcutId.ZoomOut => "GlobalHotKeyConflictZoomOut",
                ShortcutId.ResetZoom => "GlobalHotKeyConflictResetZoom",
                ShortcutId.ToggleDesktopLyrics => "GlobalHotKeyConflictToggleDesktopLyrics",
                ShortcutId.ToggleDesktopLyricsLock => "GlobalHotKeyConflictToggleDesktopLyricsLock",
                ShortcutId.ToggleDesktopLyricsKaraoke => "GlobalHotKeyConflictToggleDesktopLyricsKaraoke",
                ShortcutId.ResetDesktopLyrics => "GlobalHotKeyConflictResetDesktopLyrics",
                _ => id.ToString(),
            };
            return ToolUtils.GetString(key);
        }

        public static bool TryInvokeAction(int id)
        {
            if (_actions.TryGetValue(id, out var action))
            {
                action?.Invoke();
                return true;
            }
            return false;
        }

        private static (HotKeyModifiers modifiers, VirtualKey key) ParseModifiersAndKey(List<string> keys)
        {
            HotKeyModifiers modifiers = HotKeyModifiers.MOD_NONE;
            VirtualKey key = VirtualKey.None;
            foreach (var item in keys)
            {
                switch (item)
                {
                    case "Ctrl": modifiers |= HotKeyModifiers.MOD_CONTROL; break;
                    case "Shift": modifiers |= HotKeyModifiers.MOD_SHIFT; break;
                    case "Alt": modifiers |= HotKeyModifiers.MOD_ALT; break;
                    case "Win": modifiers |= HotKeyModifiers.MOD_WIN; break;
                    case "+":
                    case "OemPlus":
                    case "187":
                        key = (VirtualKey)187; // VK_OEM_PLUS
                        break;
                    case "-":
                    case "OemMinus":
                    case "189":
                        key = (VirtualKey)189; // VK_OEM_MINUS
                        break;
                    case "0": key = VirtualKey.Number0; break;
                    case "1": key = VirtualKey.Number1; break;
                    case "2": key = VirtualKey.Number2; break;
                    case "3": key = VirtualKey.Number3; break;
                    case "4": key = VirtualKey.Number4; break;
                    case "5": key = VirtualKey.Number5; break;
                    case "6": key = VirtualKey.Number6; break;
                    case "7": key = VirtualKey.Number7; break;
                    case "8": key = VirtualKey.Number8; break;
                    case "9": key = VirtualKey.Number9; break;
                    default:
                        if (Enum.TryParse<VirtualKey>(item, true, out var v) && v != VirtualKey.None)
                        {
                            key = v;
                        }
                        break;
                }
            }
            return (modifiers, key);
        }

        /// <summary>匹配应用内按键事件与快捷键配置，兼容主键盘与小键盘的 +/-/0。</summary>
        public static bool MatchesKeyDown(List<string>? shortcut, bool ctrl, bool shift, bool alt, bool win, VirtualKey key)
        {
            if (shortcut is not { Count: > 0 }) return false;
            var (expectedMods, expectedKey) = ParseModifiersAndKey(shortcut);
            if (expectedKey == VirtualKey.None) return false;

            HotKeyModifiers actualMods = HotKeyModifiers.MOD_NONE;
            if (ctrl) actualMods |= HotKeyModifiers.MOD_CONTROL;
            if (shift) actualMods |= HotKeyModifiers.MOD_SHIFT;
            if (alt) actualMods |= HotKeyModifiers.MOD_ALT;
            if (win) actualMods |= HotKeyModifiers.MOD_WIN;

            if (actualMods != expectedMods)
            {
                // 主键盘按 Shift + = 输入 '+' 时，允许同时匹配 Alt + +。
                bool shiftPlusTolerance = expectedKey == (VirtualKey)187
                    && key == (VirtualKey)187
                    && (actualMods & ~HotKeyModifiers.MOD_SHIFT) == expectedMods;
                if (!shiftPlusTolerance) return false;
            }

            if (key == expectedKey) return true;
            if (expectedKey == (VirtualKey)187 && key == VirtualKey.Add) return true;
            if (expectedKey == VirtualKey.Add && key == (VirtualKey)187) return true;
            if (expectedKey == (VirtualKey)189 && key == VirtualKey.Subtract) return true;
            if (expectedKey == VirtualKey.Subtract && key == (VirtualKey)189) return true;
            if (expectedKey is >= VirtualKey.Number0 and <= VirtualKey.Number9
                && key == VirtualKey.NumberPad0 + (expectedKey - VirtualKey.Number0))
                return true;
            return false;
        }
    }

    [Flags]
    internal enum HotKeyModifiers : uint
    {
        MOD_NONE = 0x0000,
        MOD_ALT = 0x0001,
        MOD_CONTROL = 0x0002,
        MOD_SHIFT = 0x0004,
        MOD_WIN = 0x0008,
    }

    internal readonly record struct NormalizedShortcut(HotKeyModifiers Modifiers, VirtualKey Key);

    internal static partial class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
