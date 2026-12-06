using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.Trees;
using Beaver.Trees;
using Godot;

namespace Beaver.Player;

/// <summary>
/// Keeps the third-person camera out of nearby trees. Standing trees have a trunk collider but no
/// branch/foliage colliders (and adding physics shapes to every proxy tree would cost far more), so
/// this checks the camera's line against the tree data directly: tapered trunk, branch wood and
/// foliage (pine tiers, broadleaf tufts, top tuft). Returns how far out the camera can go.
/// </summary>
public static class CameraOcclusion
{
    public static readonly CVar<bool> Enabled =
        new("cam.collide_trees", true, "Pull the camera in when a trunk, branch or foliage is between it and you", CVarFlags.Archive);
    public static readonly CVar<float> FoliageScale =
        new CVar<float>("cam.collide_foliage", 0.85f, "Size of foliage the camera treats as solid (share of drawn size, 0 = trunks and branch wood only)").WithRange(0f, 1.5f);
    public static readonly CVar<float> Radius =
        new CVar<float>("cam.collide_radius", 0.25f, "Camera clearance from trees (m)").WithRange(0f, 1f);
    public static readonly CVar<float> Step =
        new CVar<float>("cam.collide_step", 0.08f, "Check spacing along the camera line (m); smaller = more precise, slower").WithRange(0.02f, 0.5f);

    private const float MinLength = 0.15f;
    /// <summary>No tree reaches further than this (m) from its base horizontally; cheap first filter.</summary>
    private const float MaxReach = 14f;

    private enum Kind { Trunk, Capsule, Sphere, Tier, TopCone }

    private struct Prim
    {
        public Kind Kind;
        public Vector3 A, B;      // capsule ends / sphere or tier center (A)
        public float R;           // radius (inflated)
        public float Lo, Hi;      // trunk y range; tier/cone vertical extent (relative to A.Y)
        public float Angle, Half; // tier wedge
    }

    private static readonly List<Prim> Prims = new();
    private static readonly List<(TreeView View, TreeData Data)> Near = new();

    /// <summary>
    /// Distance along the ray (<paramref name="from"/>, unit <paramref name="dir"/>) at which the camera
    /// first touches a tree, or <paramref name="length"/> if nothing is in the way. Shapes the start point is
    /// already inside (standing under a low branch) are ignored, so the camera doesn't collapse onto your head.
    /// </summary>
    public static float Clear(Vector3 from, Vector3 dir, float length)
    {
        if (!Enabled.Value || length <= MinLength || TreeManager.Instance is not { } trees) return length;
        using var _ = Profiler.Measure("Camera.Occlusion");

        Vector3 to = from + dir * length;
        Near.Clear();
        foreach (var view in trees.Views)
        {
            var p = view.GlobalPosition;
            if (DistXZ(p, from, to) > MaxReach) continue;
            if (trees.Data(view.TreeId) is { } data) Near.Add((view, data));
        }

        float best = length;
        foreach (var (view, data) in Near)
        {
            var inv = view.GlobalTransform.AffineInverse();
            Vector3 a = inv * from, d = (inv.Basis * dir).Normalized();
            if (!Build(view, data, a, a + d * best)) continue;
            best = March(a, d, best);
        }
        return Mathf.Max(best, MinLength);
    }

    /// <summary>Fills <see cref="Prims"/> with the tree's solid parts (local frame) that the segment could touch and the start isn't inside.</summary>
    private static bool Build(TreeView view, TreeData data, Vector3 a, Vector3 b)
    {
        Prims.Clear();
        float r = Radius.Value, fs = FoliageScale.Value;
        var grid = data.GridOrPristine();
        float segLo = Mathf.Min(a.Y, b.Y), segHi = Mathf.Max(a.Y, b.Y);
        float flat = DistXZ(Vector3.Zero, a, b);

        float trunkTop = view.Span.End * grid.BandHeight, trunkBottom = view.Span.Start * grid.BandHeight;
        if (trunkTop > trunkBottom && flat < grid.BaseRadius + r)
            Add(a, b, new Prim { Kind = Kind.Trunk, R = grid.BaseRadius + r, Lo = trunkBottom - r, Hi = trunkTop + r });

        if (data.State != TreeState.Standing) return Prims.Count > 0;
        bool conifer = data.SpeciesDef.CrownShape != "round";
        int whorl = System.Math.Max(2, data.SpeciesDef.WhorlSize);
        foreach (var br in data.AllBranches())
        {
            if (data.IsBranchCut(br.Index)) continue;
            // Cheap reject: the branch and everything on it lies within Length (+ foliage) of its base.
            // Same as BranchMeshBuilder.BasePoint, without building a pristine grid per branch.
            float br07 = grid.OriginalRadiusAtHeight(br.Height) * 0.7f;
            Vector3 basePt = br.IsTop ? new Vector3(0, br.Height, 0) : new Vector3(Mathf.Cos(br.Angle) * br07, br.Height, Mathf.Sin(br.Angle) * br07);
            float reach = br.Length + br.FoliageSize * 1.6f + r;
            if (basePt.Y + reach < segLo || basePt.Y - reach > segHi) continue;
            if (DistXZ(new Vector3(basePt.X, 0, basePt.Z), a, b) > reach) continue;

            Vector3 dir = BranchMeshBuilder.Direction(br);
            if (br.IsTop)
            {
                if (fs <= 0) continue;
                float f = br.FoliageSize * fs;
                if (conifer) Add(a, b, new Prim { Kind = Kind.TopCone, A = basePt, R = f + r, Lo = -0.9f * f - r, Hi = 1.5f * f + r });
                else Add(a, b, new Prim { Kind = Kind.Sphere, A = basePt, R = f + r });
                continue;
            }
            Add(a, b, new Prim { Kind = Kind.Capsule, A = basePt, B = basePt + dir * br.Length * 0.92f, R = br.Thickness + r });
            if (fs <= 0) continue;
            if (conifer)
            {
                float len = br.Length * fs;
                Add(a, b, new Prim
                {
                    Kind = Kind.Tier, A = new Vector3(0, basePt.Y, 0), R = len + r,
                    Lo = -0.22f * len - r, Hi = 0.85f * len + r,
                    Angle = br.Angle, Half = Mathf.Pi / whorl * 1.08f,
                });
            }
            else Add(a, b, new Prim { Kind = Kind.Sphere, A = basePt + dir * br.Length * 0.85f, R = br.FoliageSize * fs + r });
        }
        return Prims.Count > 0;
    }

    /// <summary>Keeps a shape only if its bounding sphere touches the camera line and the start isn't already inside it.</summary>
    private static void Add(Vector3 start, Vector3 end, Prim p)
    {
        if (p.Kind != Kind.Trunk)
        {
            var (c, radius) = Bounds(p);
            if (DistToSegment(c, start, end) > radius) return;
        }
        if (!Inside(p, start)) Prims.Add(p);
    }

    private static (Vector3 Center, float Radius) Bounds(in Prim p) => p.Kind switch
    {
        Kind.Sphere => (p.A, p.R),
        Kind.Capsule => ((p.A + p.B) * 0.5f, p.A.DistanceTo(p.B) * 0.5f + p.R),
        _ => (p.A + Vector3.Up * ((p.Lo + p.Hi) * 0.5f), Mathf.Sqrt(p.R * p.R + (p.Hi - p.Lo) * (p.Hi - p.Lo) * 0.25f)),
    };

    private static float DistToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        float t = Mathf.Clamp((p - a).Dot(ab) / Mathf.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
        return p.DistanceTo(a + ab * t);
    }

    private static float March(Vector3 a, Vector3 d, float length)
    {
        float step = Step.Value;
        for (float s = step; s < length; s += step)
        {
            var p = a + d * s;
            foreach (var prim in Prims)
                if (Inside(prim, p)) return Mathf.Max(0f, s - step);
        }
        foreach (var prim in Prims)
            if (Inside(prim, a + d * length)) return Mathf.Max(0f, length - step);
        return length;
    }

    private static bool Inside(in Prim p, Vector3 q)
    {
        switch (p.Kind)
        {
            case Kind.Trunk:
                return q.Y >= p.Lo && q.Y <= p.Hi && q.X * q.X + q.Z * q.Z <= p.R * p.R;
            case Kind.Sphere:
                return (q - p.A).LengthSquared() <= p.R * p.R;
            case Kind.Capsule:
            {
                var ab = p.B - p.A;
                float t = Mathf.Clamp((q - p.A).Dot(ab) / Mathf.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
                return (q - (p.A + ab * t)).LengthSquared() <= p.R * p.R;
            }
            case Kind.TopCone:
            {
                float y = q.Y - p.A.Y;
                if (y < p.Lo || y > p.Hi) return false;
                float dx = q.X - p.A.X, dz = q.Z - p.A.Z;
                float allowed = p.R * Mathf.Clamp((p.Hi - y) / (p.Hi - p.Lo), 0f, 1f);
                return dx * dx + dz * dz <= allowed * allowed;
            }
            case Kind.Tier:
            {
                float y = q.Y - p.A.Y;
                if (y < p.Lo || y > p.Hi) return false;
                float allowed = p.R * Mathf.Min(1f, (p.Hi - y) / (p.Hi - p.Lo));
                float rad2 = q.X * q.X + q.Z * q.Z;
                if (rad2 > allowed * allowed) return false;
                // Within this branch's wedge of the tier (a cut neighbour leaves a gap).
                float diff = Mathf.Abs(Mathf.AngleDifference(p.Angle, Mathf.Atan2(q.Z, q.X)));
                return diff <= p.Half || rad2 < 0.09f;
            }
        }
        return false;
    }

    /// <summary>Horizontal distance from <paramref name="p"/> to segment a–b.</summary>
    private static float DistXZ(Vector3 p, Vector3 a, Vector3 b)
    {
        var pa = new Vector2(p.X - a.X, p.Z - a.Z);
        var ab = new Vector2(b.X - a.X, b.Z - a.Z);
        float t = Mathf.Clamp(pa.Dot(ab) / Mathf.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
        return (pa - ab * t).Length();
    }
}
