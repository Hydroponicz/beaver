using System;
using System.Collections.Generic;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// Builds low-poly branches (tapered wood + a foliage tuft) in the tree's base frame.
/// The crown of a standing tree IS its branches, so limbing a felled tree visibly strips it.
/// Conifers get flat cone "fronds" that stack into tiers; broadleaf trees get round blobs.
/// Each branch uses its own RNG (tree seed + index), so removing one never changes the others.
/// </summary>
public static class BranchMeshBuilder
{
    private sealed class Builder
    {
        public readonly List<Vector3> Verts = new();
        public readonly List<Vector3> Normals = new();
        public readonly List<Color> Colors = new();

        public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, Color col)
        {
            Vector3 n = (b - a).Cross(c - a);
            if (n.LengthSquared() < 1e-12f) return;
            if (n.Dot(outward) > 0) { (b, c) = (c, b); n = -n; }
            var nn = (-n).Normalized();
            Verts.Add(a); Verts.Add(b); Verts.Add(c);
            Normals.Add(nn); Normals.Add(nn); Normals.Add(nn);
            Colors.Add(col); Colors.Add(col); Colors.Add(col);
        }

        public ArrayMesh? ToMesh()
        {
            if (Verts.Count == 0) return null;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Verts.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = Normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = Colors.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    /// <summary>Where a branch starts (on the trunk surface), tree-local.</summary>
    public static Vector3 BasePoint(TreeData tree, Branch b)
    {
        if (b.IsTop) return new Vector3(0, b.Height, 0);
        float r = tree.GridOrPristine().OriginalRadiusAtHeight(b.Height) * 0.7f;
        return new Vector3(Mathf.Cos(b.Angle) * r, b.Height, Mathf.Sin(b.Angle) * r);
    }

    public static Vector3 Direction(Branch b)
    {
        var (x, y, z) = b.Direction;
        return new Vector3(x, y, z);
    }

    /// <summary>An orthonormal basis whose Y axis is <paramref name="dir"/> (for capsules along a branch).</summary>
    public static Basis AlongY(Vector3 dir)
    {
        dir = dir.Normalized();
        var helper = Mathf.Abs(dir.Y) < 0.9f ? Vector3.Up : Vector3.Right;
        var x = helper.Cross(dir).Normalized();
        return new Basis(x, dir, x.Cross(dir));
    }

    /// <summary>Center of the foliage tuft, tree-local (for leaf bursts and hitboxes).</summary>
    public static Vector3 FoliageCenter(TreeData tree, Branch b) =>
        BasePoint(tree, b) + Direction(b) * b.Length * (b.IsTop ? 0.5f : 0.7f);

    /// <summary>All given branches merged into one mesh (tree-local). Null if none.</summary>
    public static ArrayMesh? Build(TreeData tree, IEnumerable<Branch> branches)
    {
        var builder = new Builder();
        foreach (var b in branches) AddBranch(builder, tree, b, Vector3.Zero);
        return builder.ToMesh();
    }

    /// <summary>One branch with its base at the origin (for the debris that flies off when cut).</summary>
    public static ArrayMesh? BuildSingle(TreeData tree, Branch b)
    {
        var builder = new Builder();
        AddBranch(builder, tree, b, -BasePoint(tree, b));
        return builder.ToMesh();
    }

    /// <summary>
    /// Points for a hitbox that matches what you see (tree-local): the branch's own vertices,
    /// pushed out from their center by <paramref name="inflate"/> so aiming is forgiving.
    /// </summary>
    public static Vector3[] HullPoints(TreeData tree, Branch b, float inflate)
    {
        var builder = new Builder();
        AddBranch(builder, tree, b, Vector3.Zero);
        var unique = new HashSet<Vector3>(builder.Verts);
        var center = Vector3.Zero;
        foreach (var v in unique) center += v;
        center /= Mathf.Max(1, unique.Count);
        var points = new Vector3[unique.Count];
        int i = 0;
        foreach (var v in unique) points[i++] = center + (v - center) * inflate;
        return points;
    }

    private static void AddBranch(Builder m, TreeData tree, Branch b, Vector3 offset)
    {
        var def = tree.SpeciesDef;
        var colors = TreeColors.For(def);
        var rng = new Random(unchecked(tree.Seed * 31 + b.Index * 977));
        float J(float amount) => (float)(rng.NextDouble() - 0.5) * 2f * amount;
        Color foliage = colors.Crown.Lightened(J(0.08f) + (b.IsTop ? 0.04f : 0f));

        Vector3 basePoint = BasePoint(tree, b) + offset;
        Vector3 dir = Direction(b);
        bool conifer = def.CrownShape != "round";

        if (!b.IsTop) Prism(m, basePoint, basePoint + dir * b.Length * 0.92f, b.Thickness, b.Thickness * 0.35f, colors.Bark, rng);

        if (b.IsTop)
        {
            Vector3 c = basePoint;
            if (conifer) Cone(m, c - Vector3.Up * b.FoliageSize * 0.9f, c + Vector3.Up * b.FoliageSize * 1.5f, b.FoliageSize, foliage, rng);
            else Blob(m, c, b.FoliageSize, foliage, rng);
            return;
        }

        if (conifer)
        {
            // A wedge of a tier: the whorl's branches together form one cone layer around the trunk,
            // so the tree keeps the classic tiered-pine silhouette and limbing visibly slices it away.
            int whorl = Math.Max(2, def.WhorlSize);
            float half = Mathf.Pi / whorl * 1.08f; // slight overlap so tiers look solid
            float h = BasePoint(tree, b).Y;
            var center = new Vector3(0, h, 0) + offset;
            var apex = center + Vector3.Up * b.Length * 0.85f;
            var under = center + Vector3.Up * b.Length * 0.02f;
            const int seg = 3;
            var arc = new Vector3[seg + 1];
            for (int i = 0; i <= seg; i++)
            {
                float a = b.Angle - half + 2 * half * i / seg;
                float r = b.Length * (0.9f + 0.2f * (float)rng.NextDouble());
                arc[i] = center + new Vector3(Mathf.Cos(a) * r, -b.Length * 0.22f + J(b.Length * 0.05f), Mathf.Sin(a) * r);
            }
            for (int i = 0; i < seg; i++)
            {
                var mid = (arc[i] + arc[i + 1]) * 0.5f - center;
                m.Tri(arc[i], arc[i + 1], apex, new Vector3(mid.X, b.Length * 0.6f, mid.Z), foliage.Lightened(i % 2 == 0 ? 0.04f : 0f));
                m.Tri(arc[i], arc[i + 1], under, Vector3.Down, foliage.Darkened(0.22f));
            }
            // Close the wedge sides so a gap left by a cut branch shows a clean face.
            var side = foliage.Darkened(0.1f);
            m.Tri(apex, under, arc[0], new Vector3(Mathf.Cos(b.Angle - half - Mathf.Pi / 2), 0, Mathf.Sin(b.Angle - half - Mathf.Pi / 2)), side);
            m.Tri(apex, under, arc[seg], new Vector3(Mathf.Cos(b.Angle + half + Mathf.Pi / 2), 0, Mathf.Sin(b.Angle + half + Mathf.Pi / 2)), side);
        }
        else
        {
            Blob(m, basePoint + dir * b.Length * 0.85f, b.FoliageSize, foliage, rng);
        }
    }

    private static void Prism(Builder m, Vector3 a, Vector3 b, float r0, float r1, Color col, Random rng)
    {
        const int sides = 4;
        Vector3 axis = (b - a).Normalized();
        Vector3 u = Mathf.Abs(axis.Dot(Vector3.Up)) > 0.9f ? Vector3.Right : axis.Cross(Vector3.Up).Normalized();
        Vector3 v = axis.Cross(u).Normalized();
        float spin = (float)rng.NextDouble() * Mathf.Pi;
        var ring0 = new Vector3[sides];
        var ring1 = new Vector3[sides];
        for (int s = 0; s < sides; s++)
        {
            float t = spin + s * Mathf.Tau / sides;
            var off = u * Mathf.Cos(t) + v * Mathf.Sin(t);
            ring0[s] = a + off * r0;
            ring1[s] = b + off * r1;
        }
        for (int s = 0; s < sides; s++)
        {
            int n = (s + 1) % sides;
            var mid = (ring0[s] + ring0[n] + ring1[s] + ring1[n]) * 0.25f;
            var outward = mid - (a + b) * 0.5f;
            var shade = col.Darkened(s % 2 == 0 ? 0f : 0.15f);
            m.Tri(ring0[s], ring0[n], ring1[n], outward, shade);
            m.Tri(ring0[s], ring1[n], ring1[s], outward, shade);
        }
        m.Tri(ring1[0], ring1[1], ring1[2], axis, col);
        m.Tri(ring1[0], ring1[2], ring1[3], axis, col);
    }

    private static void Cone(Builder m, Vector3 baseCenter, Vector3 apex, float radius, Color col, Random rng)
    {
        const int seg = 7;
        float J(float amount) => (float)(rng.NextDouble() - 0.5) * 2f * amount;
        var ring = new Vector3[seg];
        float spin = (float)rng.NextDouble() * Mathf.Tau;
        for (int s = 0; s < seg; s++)
        {
            float t = spin + s * Mathf.Tau / seg;
            float r = radius * (0.85f + 0.3f * (float)rng.NextDouble());
            ring[s] = baseCenter + new Vector3(Mathf.Cos(t) * r, J(radius * 0.1f), Mathf.Sin(t) * r);
        }
        var under = baseCenter - Vector3.Up * radius * 0.12f;
        for (int s = 0; s < seg; s++)
        {
            var a = ring[s];
            var b = ring[(s + 1) % seg];
            var mid = (a + b) * 0.5f - baseCenter;
            var outward = new Vector3(mid.X, radius * 0.4f, mid.Z);
            m.Tri(a, b, apex, outward, col.Lightened(s % 2 == 0 ? 0.04f : 0f));
            m.Tri(a, b, under, Vector3.Down, col.Darkened(0.22f));
        }
    }

    private static void Blob(Builder m, Vector3 c, float r, Color col, Random rng)
    {
        const int seg = 6, rings = 4;
        var pts = new Vector3[rings + 1, seg];
        for (int i = 0; i <= rings; i++)
        {
            float phi = Mathf.Pi * i / rings;
            for (int s = 0; s < seg; s++)
            {
                float th = Mathf.Tau * s / seg + (i % 2) * Mathf.Pi / seg;
                float rr = r * (0.85f + 0.3f * (float)rng.NextDouble());
                pts[i, s] = c + new Vector3(Mathf.Sin(phi) * Mathf.Cos(th) * rr, Mathf.Cos(phi) * rr * 0.85f, Mathf.Sin(phi) * Mathf.Sin(th) * rr);
            }
        }
        for (int i = 0; i < rings; i++)
            for (int s = 0; s < seg; s++)
            {
                var a = pts[i, s]; var b = pts[i, (s + 1) % seg];
                var d = pts[i + 1, s]; var e = pts[i + 1, (s + 1) % seg];
                var mid = (a + b + d + e) * 0.25f - c;
                var shade = mid.Y > 0 ? col.Lightened(0.06f) : col.Darkened(0.12f);
                m.Tri(a, b, e, mid, shade);
                m.Tri(a, e, d, mid, shade);
            }
    }
}
