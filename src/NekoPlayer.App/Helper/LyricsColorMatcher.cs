using AnimatedWin2dControls.Impressionist;
using AnimatedWin2dControls.Renderer.Background;
using WinUIMusicPlayer.State;
using System.Collections.Generic;
using System.Numerics;

namespace WinUIMusicPlayer.Helper;

internal static class LyricsColorMatcher
{
    internal static Vector3[] GetBackgrounds(PaletteResult? palette, PreferencesState preferences)
        => BaseBackgroundRenderer.GetDisplayPalette(preferences.IsFluidBackgroundEnabled ? palette : null,
            preferences.IsDarkMode, preferences.UseImageDominantTheme);

    internal static string GetBackgroundMode(PreferencesState preferences)
        => preferences.IsFluidBackgroundEnabled ? "shader:" + preferences.BackgroundShader : "static";

    internal static LyricsColorMatch Match(PaletteResult? palette, PreferencesState preferences, ulong trackSeed,
        LyricsColorMatch? previous, IReadOnlyDictionary<uint, int>? feedback = null, Vector3[]? backgrounds = null)
    {
        backgrounds ??= GetBackgrounds(palette, preferences);

        double fontSize = preferences.IsGlobalFontSizeEnabled ? preferences.GlobalFontSize : preferences.LyricsFontSize;
        bool largeText = fontSize >= (preferences.LyricsFontWeight >= 700 ? 18.67 : 24);
        return LyricsColorPalette.Match(backgrounds, preferences.IsDarkMode, largeText ? 3.0 : 4.5,
            trackSeed, previous?.SelectedRgb, previous?.Rgb, feedback);
    }
}
