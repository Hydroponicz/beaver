using System;
using System.Threading.Tasks;

namespace Beaver.Sim.World;

/// <summary>
/// The generated map: a heightfield built from the seed (never saved) plus the forest
/// generator on top of it. The map is centered on the origin; the log yard sits in a flat
/// valley and the land rises into mountains toward the edges.
/// </summary>
public sealed class WorldMap
{
    public int Seed { get; }
    public float Size { get; }
    public float Cell { get; }
    /// <summary>Samples per side.</summary>
    public int Samples { get; }
    /// <summary>World X/Z of sample (0,0).</summary>
    public float Origin => -Size * 0.5f;
    public float[] Heights { get; }
    public WorldParams Params { get; }
    public ForestGen Forest { get; }
    public float MinHeight { get; private set; }
    public float MaxHeight { get; private set; }

    private readonly Noise _mountains, _hills, _bumps, _warp;

    public WorldMap(int seed, float size, WorldParams p)
    {
        Seed = seed;
        Params = p;
        Cell = Math.Max(0.5f, p.Cell);
        Samples = (int)MathF.Ceiling(size / Cell) + 1;
        Size = (Samples - 1) * Cell;
        _mountains = new Noise(seed);
        _hills = new Noise(seed ^ 0x5bd1e995);
        _bumps = new Noise(seed ^ 0x1b873593);
        _warp = new Noise(seed ^ 0x2c1b3c6d);
        Heights = new float[Samples * Samples];
        Parallel.For(0, Samples, z =>
        {
            float wz = Origin + z * Cell;
            for (int x = 0; x < Samples; x++)
                Heights[z * Samples + x] = HeightRaw(Origin + x * Cell, wz);
        });
        float min = float.MaxValue, max = float.MinValue;
        foreach (float h in Heights) { if (h < min) min = h; if (h > max) max = h; }
        MinHeight = min;
        MaxHeight = max;
        Forest = new ForestGen(this);
    }

    public float DistanceToYard(float x, float z) => MathF.Sqrt((x - Params.YardX) * (x - Params.YardX) + (z - Params.YardZ) * (z - Params.YardZ));

    /// <summary>The generator's height function (exact, slow). Use <see cref="Height"/> at runtime.</summary>
    public float HeightRaw(float x, float z)
    {
        var p = Params;
        float d = DistanceToYard(x, z);
        float half = Size * 0.5f;
        // Domain warp so ridges and valleys meander instead of looking like rings.
        float wx = x + _warp.Fbm(x / 400f, z / 400f, 3) * 120f;
        float wz = z + _warp.Fbm(x / 400f + 50f, z / 400f - 30f, 3) * 120f;

        float outside = Noise.SmoothStep(p.ValleyRadius, half, d);
        float rise = MathF.Pow(outside, 1.4f) * Size * p.RiseFraction;
        float mountains = _mountains.Ridged(wx / p.MountainScale, wz / p.MountainScale, 5) * p.MountainHeight
                          * Noise.SmoothStep(p.ValleyRadius * 0.6f, p.ValleyRadius + 400f, d);
        float hills = (_hills.Fbm(wx / p.HillScale, wz / p.HillScale, 4) * 0.5f + 0.5f) * p.HillHeight
                      * Noise.SmoothStep(p.FlatRadius, p.FlatRadius + 120f, d);
        float bumps = _bumps.Fbm(x / p.BumpScale, z / p.BumpScale, 3) * p.BumpHeight
                      * Noise.SmoothStep(p.FlatRadius * 0.6f, p.FlatRadius + 20f, d);
        // Edge ring: the map ends in a wall of mountains (rugged, not a straight ramp).
        float edge = MathF.Max(MathF.Abs(x), MathF.Abs(z));
        float wall = Noise.SmoothStep(half - p.EdgeWidth, half, edge + _hills.Fbm(x / 90f, z / 90f, 3) * p.EdgeWidth * 0.35f)
                     * p.EdgeHeight * (0.75f + 0.5f * _mountains.Ridged(x / 300f, z / 300f, 3));
        return rise + mountains + hills + bumps + wall;
    }

    private float At(int x, int z) => Heights[Math.Clamp(z, 0, Samples - 1) * Samples + Math.Clamp(x, 0, Samples - 1)];

    /// <summary>Ground height at a world position (bilinear, matches collision).</summary>
    public float Height(float x, float z)
    {
        float gx = (x - Origin) / Cell, gz = (z - Origin) / Cell;
        int ix = (int)MathF.Floor(gx), iz = (int)MathF.Floor(gz);
        float fx = gx - ix, fz = gz - iz;
        float h00 = At(ix, iz), h10 = At(ix + 1, iz), h01 = At(ix, iz + 1), h11 = At(ix + 1, iz + 1);
        return (h00 + (h10 - h00) * fx) * (1 - fz) + (h01 + (h11 - h01) * fx) * fz;
    }

    /// <summary>Slope in degrees (0 = flat).</summary>
    public float Slope(float x, float z)
    {
        float e = Cell;
        float dx = (Height(x + e, z) - Height(x - e, z)) / (2 * e);
        float dz = (Height(x, z + e) - Height(x, z - e)) / (2 * e);
        return MathF.Atan(MathF.Sqrt(dx * dx + dz * dz)) * 180f / MathF.PI;
    }

    public bool Contains(float x, float z) => x >= Origin && z >= Origin && x <= -Origin && z <= -Origin;
}
