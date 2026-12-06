using System;
using System.Collections.Generic;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

public readonly record struct TreeColors(Color Bark, Color Wood, Color Heart, Color Crown)
{
    public static TreeColors For(TreeSpecies s) =>
        new(new Color(s.BarkColor), new Color(s.WoodColor), new Color(s.HeartColor), new Color(s.CrownColor));
}

/// <summary>
/// Builds a flat-shaded low-poly trunk mesh for bands [start, end) of a <see cref="TrunkGrid"/>.
/// Untouched runs of bark collapse into single segments, so a pristine 10 m trunk is only a
/// few dozen triangles; detail appears only where the axe has been.
/// </summary>
public static class TrunkMeshBuilder
{
    private const float CutEpsilon = 0.003f;

    private sealed class Builder
    {
        public readonly List<Vector3> Vertices = new();
        public readonly List<Vector3> Normals = new();
        public readonly List<Color> Colors = new();

        /// <summary>Adds a triangle facing <paramref name="outward"/> (fixes winding automatically).</summary>
        public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, Color ca, Color cb, Color cc)
        {
            Vector3 n = (b - a).Cross(c - a);
            if (n.LengthSquared() < 1e-12f) return;
            // Godot treats clockwise triangles as front faces: the raw cross product must point inward.
            if (n.Dot(outward) > 0) { (b, c) = (c, b); (cb, cc) = (cc, cb); n = -n; }
            Vector3 normal = (-n).Normalized();
            Vertices.Add(a); Vertices.Add(b); Vertices.Add(c);
            Normals.Add(normal); Normals.Add(normal); Normals.Add(normal);
            Colors.Add(ca); Colors.Add(cb); Colors.Add(cc);
        }

        public ArrayMesh ToMesh()
        {
            var mesh = new ArrayMesh();
            if (Vertices.Count == 0) return mesh;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = Normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = Colors.ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    public static ArrayMesh Build(TrunkGrid g, int start, int end, TreeColors colors, bool capBottom, bool capTop, int seed)
    {
        var b = new Builder();
        if (end <= start) return b.ToMesh();
        int sectors = g.Sectors;

        // Choose which band boundaries need a ring of vertices: around cut bands, plus one band of
        // margin on each side, so the long untouched faces above/below a notch start from a full-radius
        // ring (otherwise they lean in toward the notch all the way up the tree).
        bool Cut(int band) => band >= start && band < end && !g.IsBandPristine(band);
        var rings = new List<int> { start };
        for (int k = start + 1; k < end; k++)
            if (Cut(k - 2) || Cut(k - 1) || Cut(k) || Cut(k + 1)) rings.Add(k);
        rings.Add(end);

        // A face is cut wood only if one of the bands it covers is cut on its two sides.
        bool FaceCut(int k0, int k1, int s0, int s1, out float minRatio)
        {
            minRatio = 1f;
            bool any = false;
            for (int k = k0; k < k1; k++)
            {
                if (g.IsBandPristine(k)) continue;
                float orig = g.OriginalRadiusAtHeight((k + 0.5f) * g.BandHeight);
                float r = MathF.Min(g.Get(k, s0), g.Get(k, s1));
                if (r < orig - CutEpsilon) { any = true; minRatio = MathF.Min(minRatio, r / orig); }
            }
            return any;
        }

        float RingRadius(int k, int s)
        {
            if (k <= start) return g.Get(start, s);
            if (k >= end) return g.Get(end - 1, s);
            return 0.5f * (g.Get(k - 1, s) + g.Get(k, s));
        }

        Vector3 P(int k, int s, float r)
        {
            float a = g.SectorAngle(s);
            return new Vector3(MathF.Cos(a) * r, k * g.BandHeight, MathF.Sin(a) * r);
        }

        for (int i = 0; i < rings.Count - 1; i++)
        {
            int k0 = rings[i], k1 = rings[i + 1];
            for (int s = 0; s < sectors; s++)
            {
                int s1 = (s + 1) % sectors;
                float r00 = RingRadius(k0, s), r01 = RingRadius(k0, s1), r10 = RingRadius(k1, s), r11 = RingRadius(k1, s1);
                Vector3 a = P(k0, s, r00), bb = P(k0, s1, r01), c = P(k1, s, r10), d = P(k1, s1, r11);

                bool cut = FaceCut(k0, k1, s, s1, out float minRatio);
                Color col = !cut ? Shade(colors.Bark, seed, s, k0)
                    : minRatio < 0.4f ? colors.Wood.Lerp(colors.Heart, 0.6f)
                    : Shade(colors.Wood, seed, s, k0, 0.04f);

                float mid = g.SectorAngle(s) + MathF.PI / sectors;
                var outward = new Vector3(MathF.Cos(mid), 0, MathF.Sin(mid));
                b.Tri(a, bb, d, outward, col, col, col);
                b.Tri(a, d, c, outward, col, col, col);
            }
        }

        if (capBottom) Cap(b, g, start, start, sectors, colors, Vector3.Down);
        if (capTop) Cap(b, g, end, end - 1, sectors, colors, Vector3.Up);
        return b.ToMesh();
    }

    private static void Cap(Builder b, TrunkGrid g, int boundary, int band, int sectors, TreeColors colors, Vector3 facing)
    {
        float h = boundary * g.BandHeight;
        var center = new Vector3(0, h, 0);
        for (int s = 0; s < sectors; s++)
        {
            int s1 = (s + 1) % sectors;
            float r0 = g.Get(band, s), r1 = g.Get(band, s1);
            if (r0 < 0.001f && r1 < 0.001f) continue;
            float a0 = g.SectorAngle(s), a1 = g.SectorAngle(s1);
            var p0 = new Vector3(MathF.Cos(a0) * r0, h, MathF.Sin(a0) * r0);
            var p1 = new Vector3(MathF.Cos(a1) * r1, h, MathF.Sin(a1) * r1);
            b.Tri(center, p0, p1, facing, colors.Heart, colors.Wood, colors.Wood);
        }
    }

    /// <summary>Tiny deterministic brightness variation per face for low-poly charm.</summary>
    private static Color Shade(Color c, int seed, int s, int k, float amount = 0.07f)
    {
        uint h = (uint)(seed * 73856093) ^ (uint)(s * 19349663) ^ (uint)(k * 83492791);
        h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
        float v = ((h & 0xffff) / 65535f - 0.5f) * 2f * amount;
        return new Color(Mathf.Clamp(c.R + v, 0, 1), Mathf.Clamp(c.G + v, 0, 1), Mathf.Clamp(c.B + v, 0, 1));
    }

    private static StandardMaterial3D? _material;

    /// <summary>Shared vertex-colored material for all trunks, crowns and stumps (one material = cheap batching).</summary>
    public static StandardMaterial3D Material => _material ??= new StandardMaterial3D
    {
        VertexColorUseAsAlbedo = true,
        Roughness = 1f,
        AlbedoColor = Colors.White,
    };
}
