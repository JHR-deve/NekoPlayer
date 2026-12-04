using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Collections.Generic;
using Windows.System;
using Windows.UI.Core;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Controls
{
    public sealed partial class ShortcutTextBox : UserControl
    {
        public ShortcutTextBox()
        {
            InitializeComponent();
        }

        public static readonly DependencyProperty ShortcutProperty =
            DependencyProperty.Register(
                nameof(Shortcut),
                typeof(List<string>),
                typeof(ShortcutTextBox),
                new PropertyMetadata(default, OnShortcutChanged));

        public List<string> Shortcut
        {
            get => (List<string>)GetValue(ShortcutProperty);
            set => SetValue(ShortcutProperty, value);
        }

        public static readonly DependencyProperty ShowCheckButtonProperty =
            DependencyProperty.Register(
                nameof(ShowCheckButton),
                typeof(bool),
                typeof(ShortcutTextBox),
                new PropertyMetadata(true, OnShowCheckButtonChanged));

        public bool ShowCheckButton
        {
            get => (bool)GetValue(ShowCheckButtonProperty);
            set => SetValue(ShowCheckButtonProperty, value);
        }

        private static void OnShortcutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ShortcutTextBox)d).UpdateTextBox();
        }

        private static void OnShowCheckButtonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ShortcutTextBox)d).UpdateCheckButtonVisibility();
        }

        private void UpdateCheckButtonVisibility()
        {
            if (CheckButton is not null)
                CheckButton.Visibility = ShowCheckButton ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool IsModifierKey(VirtualKey key) => key is
            VirtualKey.Control or
            VirtualKey.LeftControl or
            VirtualKey.RightControl or
            VirtualKey.Shift or
            VirtualKey.LeftShift or
            VirtualKey.RightShift or
            VirtualKey.Menu or
            VirtualKey.LeftMenu or
            VirtualKey.RightMenu or
            VirtualKey.LeftWindows or
            VirtualKey.RightWindows;

        private void TextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            List<string> shortcut = [];

            bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
            bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
            bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
            bool win = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftWindows).HasFlag(CoreVirtualKeyStates.Down) ||
                       InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightWindows).HasFlag(CoreVirtualKeyStates.Down);

            if (ctrl) shortcut.Add("Ctrl");
            if (shift) shortcut.Add("Shift");
            if (alt) shortcut.Add("Alt");
            if (win) shortcut.Add("Win");

            if (IsModifierKey(e.Key))
            {
                TextBox.Text = shortcut.Count > 0 ? $"{string.Join(" + ", shortcut)} + ..." : string.Empty;
                e.Handled = true;
                return;
            }

            shortcut.Add(FormatKeyName(e.Key));
            Shortcut = shortcut;
            e.Handled = true;

            UpdateTextBox();
        }

        private void TextBox_KeyUp(object sender, KeyRoutedEventArgs e)
        {
            if (IsModifierKey(e.Key))
                UpdateTextBox();
        }

        private void TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            UpdateTextBox();
        }

        private static string FormatKeyName(VirtualKey key)
        {
            return (int)key switch
            {
                187 => "+",
                (int)VirtualKey.Add => "+",
                189 => "-",
                (int)VirtualKey.Subtract => "-",
                >= (int)VirtualKey.Number0 and <= (int)VirtualKey.Number9
                    => ((int)key - (int)VirtualKey.Number0).ToString(),
                >= (int)VirtualKey.NumberPad0 and <= (int)VirtualKey.NumberPad9
                    => ((int)key - (int)VirtualKey.NumberPad0).ToString(),
                _ => key.ToString(),
            };
        }

        private void UpdateTextBox()
        {
            if (TextBox is null) return;
            TextBox.Text = Shortcut is { Count: > 0 } ? string.Join(" + ", Shortcut) : string.Empty;
        }

        private void TextBox_Loaded(object sender, RoutedEventArgs e)
        {
            TextBox.PlaceholderText = ToolUtils.GetString("ShortcutTextBoxPlaceholder");
            UpdateCheckButtonVisibility();
            UpdateTextBox();
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            Shortcut = [];
            UpdateTextBox();
        }

        private void CheckButton_Click(object sender, RoutedEventArgs e)
        {
            string message;
            if (Shortcut is not { Count: > 0 })
            {
                message = ToolUtils.GetString("ShortcutCheckNoKey");
            }
            else if (!AppSettings.EnableGlobalHotKey)
            {
                message = ToolUtils.GetString("ShortcutCheckGlobalDisabled");
            }
            else if (GlobalHotKeyHook.IsHotKeyRegistered(Shortcut))
            {
                message = ToolUtils.GetString("ShortcutCheckRegistered");
            }
            else
            {
                message = ToolUtils.GetString("ShortcutCheckConflict");
            }

            var dialog = new ContentDialog
            {
                Title = ToolUtils.GetString("ShortcutCheckTitle"),
                Content = message,
                CloseButtonText = ToolUtils.GetString("CloseButton"),
                XamlRoot = XamlRoot
            };
            _ = dialog.ShowAsync();
        }
    }
}
