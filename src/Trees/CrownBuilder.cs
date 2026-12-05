using System;
using System.Collections.Generic;
using Godot;

namespace Beaver.Trees;

/// <summary>Procedural low-poly crowns: stacked cones (conifers) or jittered blobs (broadleaf).</summary>
public static class CrownBuilder
{
    public static ArrayMesh Build(string shape, float height, float crownStart, float trunkRadius, Color color, int seed)
    {
        var rng = new Random(seed);
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var cols = new List<Color>();

        void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, Color col)
        {
            Vector3 n = (b - a).Cross(c - a);
            if (n.LengthSquared() < 1e-12f) return;
            if (n.Dot(outward) > 0) { (b, c) = (c, b); n = -n; }
            var nn = (-n).Normalized();
            verts.Add(a); verts.Add(b); verts.Add(c);
            normals.Add(nn); normals.Add(nn); normals.Add(nn);
            cols.Add(col); cols.Add(col); cols.Add(col);
        }

        Color Vary(float amount) =>
            color.Lightened((float)(rng.NextDouble() - 0.5) * amount).Darkened(0f);

        float J(float amount) => (float)(rng.NextDouble() - 0.5) * 2f * amount;

        float y0 = height * crownStart;
        float crownHeight = height - y0;

        if (shape == "round")
        {
            int blobs = 4;
            for (int i = 0; i < blobs; i++)
            {
                float t = (i + 0.5f) / blobs;
                float r = crownHeight * (0.3f + 0.12f * (float)rng.NextDouble()) * (1f - 0.35f * MathF.Abs(t - 0.45f));
                var c = new Vector3(J(crownHeight * 0.18f), y0 + crownHeight * t, J(crownHeight * 0.18f));
                Blob(c, r, Vary(0.15f));
            }
        }
        else
        {
            int layers = 3;
            for (int i = 0; i < layers; i++)
            {
                float t0 = (float)i / layers;
                float baseY = y0 + crownHeight * t0 * 0.85f;
                float topY = i == layers - 1 ? height + 0.4f : y0 + crownHeight * (t0 + 0.55f);
                float radius = MathF.Max(trunkRadius * 3f, crownHeight * 0.32f * (1f - t0 * 0.55f));
                Cone(baseY, topY, radius, Vary(0.12f));
            }
        }

        var mesh = new ArrayMesh();
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = cols.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;

        void Cone(float baseY, float topY, float radius, Color col)
        {
            const int seg = 8;
            var apex = new Vector3(J(0.15f), topY, J(0.15f));
            var ring = new Vector3[seg];
            float spin = (float)rng.NextDouble() * MathF.Tau;
            for (int s = 0; s < seg; s++)
            {
                float a = spin + s * MathF.Tau / seg;
                float r = radius * (0.85f + 0.3f * (float)rng.NextDouble());
                ring[s] = new Vector3(MathF.Cos(a) * r, baseY + J(0.25f), MathF.Sin(a) * r);
            }
            for (int s = 0; s < seg; s++)
            {
                var a = ring[s];
                var b = ring[(s + 1) % seg];
                var mid = (a + b) * 0.5f;
                var outward = new Vector3(mid.X, 0.4f, mid.Z).Normalized();
                Tri(a, b, apex, outward, col.Lightened(s % 2 == 0 ? 0.04f : 0f));
                Tri(a, b, new Vector3(0, baseY - 0.2f, 0), Vector3.Down, col.Darkened(0.35f));
            }
        }

        void Blob(Vector3 c, float r, Color col)
        {
            // Low-poly UV sphere (6 segments × 4 rings) with jitter.
            const int seg = 6, rings = 4;
            var pts = new Vector3[rings + 1, seg];
            for (int i = 0; i <= rings; i++)
            {
                float phi = MathF.PI * i / rings;
                for (int s = 0; s < seg; s++)
                {
                    float th = MathF.Tau * s / seg + (i % 2) * MathF.PI / seg;
                    float rr = r * (0.85f + 0.3f * (float)rng.NextDouble());
                    pts[i, s] = c + new Vector3(MathF.Sin(phi) * MathF.Cos(th) * rr, MathF.Cos(phi) * rr * 0.85f, MathF.Sin(phi) * MathF.Sin(th) * rr);
                }
            }
            for (int i = 0; i < rings; i++)
                for (int s = 0; s < seg; s++)
                {
                    var a = pts[i, s]; var b = pts[i, (s + 1) % seg];
                    var d = pts[i + 1, s]; var e = pts[i + 1, (s + 1) % seg];
                    var mid = (a + b + d + e) * 0.25f - c;
                    var shade = mid.Y > 0 ? col.Lightened(0.06f) : col.Darkened(0.12f);
                    Tri(a, b, e, mid, shade);
                    Tri(a, e, d, mid, shade);
                }
        }
    }
}
