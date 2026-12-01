namespace WinUIMusicPlayer.Model;

/// <summary>Desktop and taskbar share color and type. Vertical text and a second lyric line apply to the floating window.</summary>
public sealed record DesktopLyricsAppearance
{
    public bool AutoColor { get; init; }
    public uint? UnplayedRgb { get; init; }
    public bool Topmost { get; init; } = true;
    public bool Outline { get; init; }
    public bool Vertical { get; init; }
    public bool TwoLines { get; init; }
    public int AlignmentIndex { get; init; } = 1;
    public bool ReuseMainLyricsEffects { get; init; } = true;
    public bool TaskbarAutoFontSize { get; init; } = true;
    public double TaskbarFontSize { get; init; } = 22;
}
