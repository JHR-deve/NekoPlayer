using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using Windows.Foundation;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView;

public sealed partial class SettingsDialog : UserControl
{
    public AppViewModel VM { get; }
    private Popup? _popup;
    private XamlRoot? _root;
    private Point? _dragStart;
    private Point _surfaceStart;
    private bool _positioned;

    public SettingsDialog(AppViewModel appViewModel)
    {
        VM = appViewModel;
        InitializeComponent();
        WinUIMusicPlayer.View.Controls.OutputDeviceComboRefresh.Attach(OutputDeviceComboBox, VM);
    }

    public void Show(XamlRoot root)
    {
        if (_popup?.IsOpen == true) return;
        _root = root;
        RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
        root.Changed += Root_Changed;
        _popup = new Popup { XamlRoot = root, Child = this, IsLightDismissEnabled = false };
        _popup.Closed += Popup_Closed;
        ResizeToRoot();
        _popup.IsOpen = true;
        Bindings.Initialize();
        Bindings.Update();
        _ = VM.GetWasapiDeviceAsync();
    }

    public void Hide()
    {
        DragHandle.ReleasePointerCaptures();
        _dragStart = null;
        if (_popup is not null) _popup.IsOpen = false;
    }

    private void Popup_Closed(object? sender, object args)
    {
        if (_root is not null) _root.Changed -= Root_Changed;
        _root = null;
        if (_popup is not null)
        {
            _popup.Closed -= Popup_Closed;
            _popup.Child = null;
            _popup = null;
        }
        Bindings.StopTracking();
    }

    private void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => ResizeToRoot();

    private void ResizeToRoot()
    {
        if (_root is not { } root) return;
        Width = root.Size.Width;
        Height = root.Size.Height;
        Surface.Width = Math.Max(1, Math.Min(840, Width - 24));
        Surface.Height = Math.Max(1, Math.Min(660, Height - 24));
        if (!_positioned)
        {
            Canvas.SetLeft(Surface, Math.Max(0, (Width - Surface.Width) / 2));
            Canvas.SetTop(Surface, Math.Max(0, (Height - Surface.Height) / 2));
            _positioned = true;
        }
        MoveSurface(Canvas.GetLeft(Surface), Canvas.GetTop(Surface));
    }

    private void MoveSurface(double left, double top)
    {
        Canvas.SetLeft(Surface, Math.Clamp(left, 0, Math.Max(0, Width - Surface.Width)));
        Canvas.SetTop(Surface, Math.Clamp(top, 0, Math.Max(0, Height - Surface.Height)));
    }

    private void Title_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (!DragHandle.CapturePointer(args.Pointer)) return;
        _dragStart = point.Position;
        _surfaceStart = new(Canvas.GetLeft(Surface), Canvas.GetTop(Surface));
        args.Handled = true;
    }

    private void Title_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_dragStart is not { } start) return;
        var position = args.GetCurrentPoint(this).Position;
        MoveSurface(_surfaceStart.X + position.X - start.X, _surfaceStart.Y + position.Y - start.Y);
        args.Handled = true;
    }

    private void Title_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        _dragStart = null;
        DragHandle.ReleasePointerCaptures();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs args) => Hide();
}
