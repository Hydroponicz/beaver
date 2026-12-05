using System;

namespace Beaver.Sim.Trees;

/// <summary>
/// The cut state of one trunk: a grid of (height band × angular sector) cells, each storing
/// the remaining radius of wood in that direction. Axe hits flatten the trunk with a chord
/// (a flat cut face), which gives real-looking notches. Deterministic and engine-free, so
/// every co-op client rebuilds identical notches from the same hit events.
///
/// Conventions (shared with the mesh builder): tree-local space, Y up, base at y = 0,
/// sector s sits at angle s * 2π / Sectors, point = (cos a * r, h, sin a * r).
/// </summary>
public sealed class TrunkGrid
{
    public const float DefaultBandHeight = 0.05f;
    public const int DefaultSectors = 16;

    public int Bands { get; set; }
    public int Sectors { get; set; }
    public float BandHeight { get; set; }
    public float BaseRadius { get; set; }
    public float TopRadius { get; set; }
    /// <summary>Remaining radius per cell, index = band * Sectors + sector.</summary>
    public float[] Radii { get; set; } = Array.Empty<float>();

    /// <summary>For serialization only.</summary>
    public TrunkGrid() { }

    public TrunkGrid(float height, float baseRadius, float topRadius,
        float bandHeight = DefaultBandHeight, int sectors = DefaultSectors)
    {
        BandHeight = bandHeight;
        Sectors = sectors;
        Bands = Math.Max(1, (int)MathF.Ceiling(height / bandHeight));
        BaseRadius = baseRadius;
        TopRadius = topRadius;
        Radii = new float[Bands * Sectors];
        for (int b = 0; b < Bands; b++)
        {
            float r = OriginalRadius(b);
            for (int s = 0; s < Sectors; s++) Radii[b * Sectors + s] = r;
        }
    }

    public float Height => Bands * BandHeight;
    public float SectorAngle(int s) => s * MathF.Tau / Sectors;

    public float OriginalRadius(int band) =>
        BaseRadius + (TopRadius - BaseRadius) * ((band + 0.5f) / Bands);

    public float OriginalRadiusAtHeight(float h) =>
        BaseRadius + (TopRadius - BaseRadius) * Math.Clamp(h / Height, 0f, 1f);

    public int BandAt(float height) => Math.Clamp((int)MathF.Floor(height / BandHeight), 0, Bands - 1);

    public int SectorAt(float angle)
    {
        float a = angle % MathF.Tau;
        if (a < 0) a += MathF.Tau;
        return (int)MathF.Round(a / MathF.Tau * Sectors) % Sectors;
    }

    public float Get(int band, int sector) => Radii[band * Sectors + sector];

    /// <summary>How deep the wood is already cut at this band/angle (meters, 0 = untouched).</summary>
    public float DepthAt(int band, float angle) => OriginalRadius(band) - Get(band, SectorAt(angle));

    public bool IsBandPristine(int band)
    {
        float r = OriginalRadius(band) - 0.0005f;
        for (int s = 0; s < Sectors; s++) if (Radii[band * Sectors + s] < r) return false;
        return true;
    }

    /// <summary>
    /// Carves a V-shaped notch centered at (height, angle). The center gets cut
    /// <paramref name="bite"/> deeper than it currently is; neighbouring bands get a shallower
    /// cut, and the notch grows taller as it deepens (like a real axe notch).
    /// A single side can cut at most <paramref name="maxDepthFraction"/> of the radius.
    /// Returns the wood volume removed (m³).
    /// </summary>
    public float Chop(float height, float angle, float bite, float halfHeight, float widen, float maxDepthFraction = 0.95f)
    {
        int centerBand = BandAt(height);
        float centerOrig = OriginalRadius(centerBand);
        float centerDepth = MathF.Min(DepthAt(centerBand, angle) + bite, centerOrig * maxDepthFraction);
        float notchHalf = halfHeight + centerDepth * widen;

        int from = BandAt(height - notchHalf);
        int to = BandAt(height + notchHalf);
        float removed = 0;
        float sectorArea = 0.5f * MathF.Sin(MathF.Tau / Sectors);

        for (int b = from; b <= to; b++)
        {
            float bandCenter = (b + 0.5f) * BandHeight;
            // Full depth in the band that was hit, sloping down above and below (V profile).
            float t = b == centerBand ? 1f : 1f - (MathF.Abs(bandCenter - height) - BandHeight * 0.5f) / notchHalf;
            if (t <= 0) continue;
            float orig = OriginalRadius(b);
            float depth = MathF.Min(centerDepth * t, orig * maxDepthFraction);
            float planeDistance = orig - depth;

            float before = 0, after = 0;
            for (int s = 0; s < Sectors; s++)
            {
                int i = b * Sectors + s;
                int next = b * Sectors + (s + 1) % Sectors;
                before += Radii[i] * Radii[next];
                float c = MathF.Cos(SectorAngle(s) - angle);
                if (c > 0.01f)
                {
                    float limit = MathF.Max(planeDistance / c, 0f);
                    if (limit < Radii[i]) Radii[i] = limit;
                }
            }
            for (int s = 0; s < Sectors; s++)
                after += Radii[b * Sectors + s] * Radii[b * Sectors + (s + 1) % Sectors];
            removed += (before - after) * sectorArea * BandHeight;
        }
        return removed;
    }

    /// <summary>Remaining cross-section area of a band as a fraction of the uncut trunk (0..1).</summary>
    public float RemainingFraction(int band)
    {
        float orig = OriginalRadius(band);
        float full = orig * orig * Sectors;
        float sum = 0;
        for (int s = 0; s < Sectors; s++)
            sum += Radii[band * Sectors + s] * Radii[band * Sectors + (s + 1) % Sectors];
        return full <= 0 ? 0 : sum / full;
    }

    /// <summary>Weakest band in [from, to). Returns (-1, 1) if the range is empty.</summary>
    public (int Band, float Fraction) Weakest(int from, int to)
    {
        int best = -1;
        float bestFraction = 1f;
        for (int b = Math.Max(0, from); b < Math.Min(to, Bands); b++)
        {
            float f = RemainingFraction(b);
            if (f < bestFraction) { bestFraction = f; best = b; }
        }
        return (best, bestFraction);
    }
}
