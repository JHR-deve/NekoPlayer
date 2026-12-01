using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Serialization;

namespace WinUIMusicPlayer.Helper;

internal sealed class LyricsColorFeedbackDocument
{
    public int Version { get; set; } = 1;
    public List<LyricsColorFeedbackProfile> Profiles { get; set; } = [];
}

internal sealed class LyricsColorFeedbackProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Mode { get; set; } = "";
    public uint[] Backgrounds { get; set; } = [];
    public Dictionary<uint, int> Votes { get; set; } = [];
}

internal readonly record struct LyricsColorFeedbackChange(string ProfileId, uint Rgb, int PreviousVote);

[JsonSerializable(typeof(LyricsColorFeedbackDocument))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class LyricsColorFeedbackJsonContext : JsonSerializerContext;

internal static partial class LyricsColorPalette
{
    internal static LyricsColorMatch WithFeedbackColor(LyricsColorMatch match, uint rgb, Vector3[] backgrounds)
    {
        Span<Vector3> average = stackalloc Vector3[1] { AverageBackground(backgrounds) };
        return match with { Rgb = rgb, SelectedRgb = rgb, PaletteName = "Current feedback color",
            MinimumContrast = MinimumContrast(rgb, match.UsesAverageBackground ? average : backgrounds), CandidatesExhausted = false };
    }

    internal static uint[] CaptureBackground(ReadOnlySpan<Vector3> backgrounds)
    {
        var result = new uint[backgrounds.Length];
        for (int i = 0; i < backgrounds.Length; i++)
        {
            Vector3 color = Vector3.Clamp(backgrounds[i], Vector3.Zero, Vector3.One);
            uint r = (uint)MathF.Round(color.X * 255), g = (uint)MathF.Round(color.Y * 255), b = (uint)MathF.Round(color.Z * 255);
            result[i] = r << 16 | g << 8 | b;
        }
        Array.Sort(result);
        return result;
    }

    internal static double FeedbackDistance(uint[] first, uint[] second)
    {
        if (first.Length == 0 || second.Length == 0) return double.PositiveInfinity;
        Span<Vector3> a = stackalloc Vector3[first.Length];
        Span<Vector3> b = stackalloc Vector3[second.Length];
        for (int i = 0; i < a.Length; i++) a[i] = DistributionColor(FromRgb(first[i]));
        for (int i = 0; i < b.Length; i++) b[i] = DistributionColor(FromRgb(second[i]));
        return DistributionDistance(a, b);
    }
}
