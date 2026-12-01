using System;
using System.Collections.Generic;
using System.Numerics;

namespace WinUIMusicPlayer.Helper;

internal readonly record struct LyricsColorMatch(uint Rgb, uint SelectedRgb, string PaletteName,
    double MinimumContrast, int PoolCount, bool UnmatchedBackground, double NearestDistance,
    bool UsesAverageBackground = false, bool CandidatesExhausted = false, bool FromLikedPool = false);

/// <summary>Compares color distributions, then samples only exact user-approved colors.</summary>
internal static partial class LyricsColorPalette
{
    // OKLab units, with lightness scaled by sqrt(0.5). These bounds are absolute:
    // a distant nearest group never becomes eligible merely because it is nearest.
    private const double MaximumPoolDistance = 0.085;
    private const double NearbyDistanceWindow = 0.030;
    private const int MaximumPools = 4;
    private readonly record struct Pair(string Name, Vector3[] Backgrounds, uint[] Foregrounds);
    private readonly record struct Candidate(uint Rgb, string Name, double Weight, double Contrast);
    private readonly record struct Projection(float Position, float Weight);
    private static readonly Lazy<uint[]> ApprovedColors = new(CollectApprovedColors);
    private static uint[] CollectApprovedColors()
    {
        var colors = new HashSet<uint>();
        foreach (var pair in Pairs) foreach (uint rgb in pair.Foregrounds) colors.Add(rgb);
        var result = new uint[colors.Count];
        colors.CopyTo(result);
        Array.Sort(result);
        return result;
    }
    internal static bool IsApprovedColor(uint rgb) => Array.BinarySearch(ApprovedColors.Value, rgb) >= 0;
    private static readonly Vector3[] Directions =
    [
        Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ,
        Vector3.Normalize(new(1, 1, 1)), Vector3.Normalize(new(1, 1, -1)),
        Vector3.Normalize(new(1, -1, 1)), Vector3.Normalize(new(-1, 1, 1))
    ];

    internal static LyricsColorMatch Match(ReadOnlySpan<Vector3> backgrounds, bool isDark,
        double requiredContrast, ulong trackSeed, uint? previousSelected = null, uint? previousRgb = null,
        IReadOnlyDictionary<uint, int>? feedback = null)
    {
        if (backgrounds.IsEmpty)
        {
            Vector3 fallback = new(isDark ? 0.12f : 0.85f);
            return Match([fallback], isDark, requiredContrast, trackSeed, previousSelected, previousRgb, feedback);
        }

        var distribution = new Vector3[backgrounds.Length];
        for (int i = 0; i < backgrounds.Length; i++)
            distribution[i] = DistributionColor(Vector3.Clamp(backgrounds[i], Vector3.Zero, Vector3.One));
        var distances = new double[Pairs.Length];
        var order = new int[Pairs.Length];
        for (int i = 0; i < Pairs.Length; i++)
        {
            distances[i] = DistributionDistance(distribution, Pairs[i].Backgrounds);
            order[i] = i;
        }
        Array.Sort(distances, order);
        double nearest = distances[0];
        int poolCount = 0;
        while (poolCount < Math.Min(MaximumPools, Pairs.Length) &&
            distances[poolCount] <= MaximumPoolDistance &&
            distances[poolCount] <= nearest + NearbyDistanceWindow)
            poolCount++;

        bool unmatched = poolCount == 0;
        // Repeated shader slots already carry the dominant colors' area proportions.
        // Use their linear-light average for brighter gradients; retain the existing
        // worst-sample reference for dark backgrounds.
        Vector3 average = AverageBackground(backgrounds);
        bool usesAverage = backgrounds.Length > 1 && Luminance(average) >= 0.14;
        Span<Vector3> averageSample = stackalloc Vector3[1] { average };
        ReadOnlySpan<Vector3> contrastBackgrounds = usesAverage ? averageSample : backgrounds;
        var candidates = new List<Candidate>(128);
        int count = unmatched ? Pairs.Length : poolCount;
        for (int i = 0; i < count; i++)
        {
            Pair pair = Pairs[order[i]];
            double weight = unmatched ? 1.0 : Math.Exp(-(distances[i] - nearest) / NearbyDistanceWindow);
            foreach (uint rgb in pair.Foregrounds)
            {
                // A color selected in several groups gets one ticket, with its strongest
                // affinity. Duplicate slots must not bias the random selection.
                int existing = -1;
                for (int c = 0; c < candidates.Count; c++)
                    if (candidates[c].Rgb == rgb) { existing = c; break; }
                if (existing >= 0)
                {
                    if (candidates[existing].Weight < weight)
                        candidates[existing] = new(rgb, pair.Name, weight, candidates[existing].Contrast);
                    continue;
                }
                candidates.Add(new(rgb, pair.Name, weight, MinimumContrast(rgb, contrastBackgrounds)));
            }
        }

        List<Candidate>? liked = null;
        if (feedback is { Count: > 0 })
        {
            candidates.RemoveAll(candidate => feedback.TryGetValue(candidate.Rgb, out int vote) && vote < 0);
            // A liked color belongs to this background's personal pool even if its
            // original curated group is no longer among the nearest prototypes.
            foreach (var vote in feedback)
                if (vote.Value > 0 && IsApprovedColor(vote.Key))
                    (liked ??= []).Add(new(vote.Key, "Liked background colors", 1, MinimumContrast(vote.Key, contrastBackgrounds)));
            if (candidates.Count == 0)
            {
                unmatched = true;
                poolCount = 0;
                foreach (uint rgb in ApprovedColors.Value)
                    if (!feedback.TryGetValue(rgb, out int vote) || vote >= 0)
                        candidates.Add(new(rgb, "Approved colors fallback", 1, MinimumContrast(rgb, contrastBackgrounds)));
            }
        }
        bool preferLiked = liked is { Count: > 0 } &&
            (candidates.Count == 0 || RandomRank(trackSeed ^ 0xB6A37C25UL) % 100 < 65);
        if (preferLiked) candidates = liked!;
        else if (feedback is not null && candidates.Exists(candidate => !feedback.ContainsKey(candidate.Rgb)))
            candidates.RemoveAll(candidate => feedback.TryGetValue(candidate.Rgb, out int vote) && vote > 0);

        if (candidates.Count == 0)
            return new(0, 0, "Approved colors exhausted", 0, 0, true, nearest, usesAverage, true);

        double bestContrast = 1;
        foreach (var candidate in candidates)
            bestContrast = Math.Max(bestContrast, candidate.Contrast);
        // Some mixed light/dark backgrounds have no universally readable approved color.
        // Keep the best available contrast range, without inventing or recoloring any seed.
        // An unmatched background uses all approved colors uniformly. Contrast remains
        // diagnostic only here, so the fallback cannot collapse to one darkest color.
        double floor = unmatched || preferLiked ? 0 : bestContrast >= requiredContrast ? requiredContrast : bestContrast * 0.85;
        bool hasDifferent = false;
        foreach (var candidate in candidates)
            if (candidate.Contrast >= floor && candidate.Rgb != previousSelected && candidate.Rgb != previousRgb)
                hasDifferent = true;

        Candidate chosen = default;
        double bestRank = double.PositiveInfinity;
        foreach (var candidate in candidates)
        {
            if (candidate.Contrast < floor || (hasDifferent &&
                (candidate.Rgb == previousSelected || candidate.Rgb == previousRgb))) continue;
            // Weighted exponential race: stable within a track, biased toward nearer pools.
            double uniform = ((RandomRank(trackSeed ^ candidate.Rgb) >> 11) + 0.5) / 9007199254740992.0;
            double rank = -Math.Log(uniform) / candidate.Weight;
            if (rank >= bestRank) continue;
            bestRank = rank;
            chosen = candidate;
        }
        return new(chosen.Rgb, chosen.Rgb, unmatched ? "Approved colors fallback" : chosen.Name,
            chosen.Contrast, poolCount, unmatched, nearest, usesAverage, false, preferLiked);
    }

    private static Vector3 AverageBackground(ReadOnlySpan<Vector3> backgrounds)
    {
        // Shader slots are shuffled. Double accumulation keeps the average stable
        // when identical slot colors arrive in a different order.
        double red = 0, green = 0, blue = 0;
        foreach (Vector3 background in backgrounds)
        {
            Vector3 rgb = Vector3.Clamp(background, Vector3.Zero, Vector3.One);
            red += Linear(rgb.X);
            green += Linear(rgb.Y);
            blue += Linear(rgb.Z);
        }
        static float Encode(float channel) => channel <= 0.0031308f
            ? 12.92f * channel : 1.055f * MathF.Pow(channel, 1 / 2.4f) - 0.055f;
        return new(Encode((float)(red / backgrounds.Length)), Encode((float)(green / backgrounds.Length)),
            Encode((float)(blue / backgrounds.Length)));
    }

    private static ulong RandomRank(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    private static Vector3 DistributionColor(Vector3 rgb)
    {
        Vector3 lab = ToOklab(rgb);
        lab.X *= 0.70710678f;
        return lab;
    }

    private static Pair Create(string name, ReadOnlySpan<uint> backgrounds, uint[] colors)
    {
        var samples = new Vector3[backgrounds.Length];
        for (int i = 0; i < backgrounds.Length; i++) samples[i] = DistributionColor(FromRgb(backgrounds[i]));
        return new(name, samples, colors);
    }

    // Sliced Wasserstein distance transports the full sample mass along seven OKLab
    // projections. Equal averages with different hues/proportions therefore stay distinct.
    private static double DistributionDistance(ReadOnlySpan<Vector3> first, ReadOnlySpan<Vector3> second)
    {
        Span<Projection> a = first.Length <= 64 ? stackalloc Projection[first.Length] : new Projection[first.Length];
        Span<Projection> b = second.Length <= 64 ? stackalloc Projection[second.Length] : new Projection[second.Length];
        double sum = 0;
        foreach (Vector3 direction in Directions)
        {
            Project(first, direction, a);
            Project(second, direction, b);
            int i = 0, j = 0;
            double left = a[0].Weight, right = b[0].Weight;
            while (i < a.Length && j < b.Length)
            {
                double mass = Math.Min(left, right);
                double delta = a[i].Position - b[j].Position;
                sum += mass * delta * delta;
                left -= mass;
                right -= mass;
                if (left <= 1e-7 && ++i < a.Length) left = a[i].Weight;
                if (right <= 1e-7 && ++j < b.Length) right = b[j].Weight;
            }
        }
        return Math.Sqrt(3 * sum / Directions.Length);
    }

    private static void Project(ReadOnlySpan<Vector3> colors, Vector3 direction, Span<Projection> target)
    {
        for (int i = 0; i < colors.Length; i++)
        {
            var sample = new Projection(Vector3.Dot(colors[i], direction), 1f / colors.Length);
            int position = i;
            while (position > 0 && target[position - 1].Position > sample.Position)
            {
                target[position] = target[position - 1];
                position--;
            }
            target[position] = sample;
        }
    }

    private static Vector3 FromRgb(uint rgb)
        => new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f);

    private static double MinimumContrast(uint foreground, ReadOnlySpan<Vector3> backgrounds)
    {
        double luminance = Luminance(FromRgb(foreground));
        double minimum = double.MaxValue;
        foreach (Vector3 background in backgrounds)
        {
            double other = Luminance(Vector3.Clamp(background, Vector3.Zero, Vector3.One));
            minimum = Math.Min(minimum, (Math.Max(luminance, other) + 0.05) / (Math.Min(luminance, other) + 0.05));
        }
        return minimum;
    }

    private static float Linear(float channel)
        => channel <= 0.04045f ? channel / 12.92f : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);

    private static double Luminance(Vector3 rgb)
        => 0.2126 * Linear(rgb.X) + 0.7152 * Linear(rgb.Y) + 0.0722 * Linear(rgb.Z);

    private static Vector3 ToOklab(Vector3 rgb)
    {
        float r = Linear(rgb.X), g = Linear(rgb.Y), b = Linear(rgb.Z);
        float l = MathF.Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
        float m = MathF.Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
        float s = MathF.Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
        return new(0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s,
            0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s);
    }

}
