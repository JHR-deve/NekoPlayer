using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System;
using Microsoft.Extensions.Logging;
using Windows.UI.ViewManagement;

namespace WinUIMusicPlayer.Helper.Animations;

/// <summary>短暂的合成器淡入，导航和布局无需等待动画结束。</summary>
internal static class PageEntrance
{
    private static readonly UISettings Settings = new();

    internal static void Play(UIElement element)
    {
        if (!Settings.AnimationsEnabled) return;
        if (element.XamlRoot is null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            using var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(190);
            fade.InsertKeyFrame(0, 0.82f);
            fade.InsertKeyFrame(1, 1f);
            visual.StartAnimation("Opacity", fade);
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80000013))
        {
            App.GetLogger<UIElement>().LogDebug(ex, "Page animation target was closed");
        }
    }
}
