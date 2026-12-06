using System;

namespace Beaver.Sim.World;

/// <summary>
/// Deterministic 2D gradient (Perlin) noise with fBm and ridged variants. Same seed → same
/// world on every machine (co-op clients regenerate the map from the seed, never download it).
/// Pure math, no allocations after construction, safe to call from several threads.
/// </summary>
public sealed class Noise
{
    private readonly int[] _perm = new int[512];

    public Noise(int seed)
    {
        var p = new int[256];
        for (int i = 0; i < 256; i++) p[i] = i;
        var rng = new Random(seed);
        for (int i = 255; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (p[i], p[j]) = (p[j], p[i]);
        }
        for (int i = 0; i < 512; i++) _perm[i] = p[i & 255];
    }

    /// <summary>Gradient noise in about [-1, 1].</summary>
    public float Sample(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float xf = x - xi, yf = y - yi;
        xi &= 255; yi &= 255;
        float u = Fade(xf), v = Fade(yf);
        int aa = _perm[_perm[xi] + yi], ab = _perm[_perm[xi] + yi + 1];
        int ba = _perm[_perm[xi + 1] + yi], bb = _perm[_perm[xi + 1] + yi + 1];
        float x1 = Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u);
        float x2 = Lerp(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u);
        return Lerp(x1, x2, v) * 1.41f;
    }

    /// <summary>Fractal sum of octaves, roughly [-1, 1].</summary>
    public float Fbm(float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f)
    {
        float sum = 0, amp = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Sample(x + i * 17.3f, y - i * 11.7f) * amp;
            norm += amp;
            amp *= gain;
            x *= lacunarity;
            y *= lacunarity;
        }
        return sum / norm;
    }

    /// <summary>Ridged multifractal in [0, 1]: sharp crests, good for mountain ridges.</summary>
    public float Ridged(float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f)
    {
        float sum = 0, amp = 1, norm = 0, weight = 1;
        for (int i = 0; i < octaves; i++)
        {
            float n = 1f - MathF.Abs(Sample(x + i * 31.1f, y + i * 7.9f));
            n *= n * weight;
            weight = Math.Clamp(n * 2f, 0f, 1f);
            sum += n * amp;
            norm += amp;
            amp *= gain;
            x *= lacunarity;
            y *= lacunarity;
        }
        return sum / norm;
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float Grad(int hash, float x, float y) => (hash & 7) switch
    {
        0 => x + y,
        1 => -x + y,
        2 => x - y,
        3 => -x - y,
        4 => x,
        5 => -x,
        6 => y,
        _ => -y,
    };

    /// <summary>Stateless hash → [0,1). Used for per-tree random values (independent of iteration order).</summary>
    public static float Hash01(int seed, int a, int b)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u;
            h ^= (uint)a * 0x85EBCA77u;
            h = (h << 13) | (h >> 19);
            h ^= (uint)b * 0xC2B2AE3Du;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return (h >> 8) * (1f / 16777216f);
        }
    }

    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
