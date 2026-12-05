using System;
using System.Collections.Generic;

namespace Beaver.Sim.Trees;

/// <summary>
/// One branch of a tree, in the tree's base frame. Generated deterministically from the tree's
/// seed + species, so only the indices of cut branches need storing (and syncing in co-op).
/// </summary>
public readonly record struct Branch(
    int Index,
    float Height,
    int Band,
    /// <summary>Direction around the trunk (radians, tree-local, same convention as hit angles).</summary>
    float Angle,
    /// <summary>Radians above horizontal (negative = drooping).</summary>
    float Pitch,
    float Length,
    /// <summary>Wood radius at the base of the branch.</summary>
    float Thickness,
    /// <summary>Radius of the foliage tuft at its end.</summary>
    float FoliageSize,
    /// <summary>The leader/top tuft (points straight up from the tip of the trunk).</summary>
    bool IsTop)
{
    /// <summary>Unit direction the branch grows in (tree-local).</summary>
    public (float X, float Y, float Z) Direction =>
        (MathF.Cos(Angle) * MathF.Cos(Pitch), MathF.Sin(Pitch), MathF.Sin(Angle) * MathF.Cos(Pitch));
}

public static class BranchGenerator
{
    /// <summary>All branches of a tree (cut or not), deterministic for a given tree.</summary>
    public static IReadOnlyList<Branch> Generate(TreeData tree)
    {
        var def = tree.SpeciesDef;
        var grid = tree.GridOrPristine();
        var rng = new Random(unchecked(tree.Seed * 7919 + 13));
        var list = new List<Branch>();

        float y0 = tree.Height * def.BranchStart;
        float y1 = tree.Height * def.BranchEnd;
        float crownHeight = tree.Height * (1f - def.CrownStart);
        int count = def.BranchCountMin + rng.Next(Math.Max(1, def.BranchCountMax - def.BranchCountMin + 1));
        float pitch = def.BranchPitch * MathF.PI / 180f;
        float J(float amount) => (float)(rng.NextDouble() - 0.5) * 2f * amount;

        void Add(float h, float angle, float t)
        {
            // t = 0 at the lowest branch, 1 at the highest. Cones taper; round crowns bulge in the middle.
            float shape = def.CrownShape == "round" ? 0.7f + 0.6f * MathF.Sin(MathF.PI * MathF.Min(1f, 0.2f + t * 0.8f)) * 0.5f : 1f - 0.6f * t;
            float length = MathF.Max(0.5f, crownHeight * def.BranchLength * shape * (0.85f + 0.3f * (float)rng.NextDouble()));
            float trunkR = grid.OriginalRadiusAtHeight(h);
            float thickness = MathF.Max(0.03f, trunkR * def.BranchThickness * (1f - 0.4f * t));
            list.Add(new Branch(list.Count, h, grid.BandAt(h), angle, pitch + J(0.15f), length, thickness, length * def.FoliageScale, false));
        }

        if (def.BranchLayout == "whorl")
        {
            int whorlSize = Math.Max(1, def.WhorlSize);
            int whorls = Math.Max(1, (int)MathF.Round(count / (float)whorlSize));
            for (int w = 0; w < whorls; w++)
            {
                float t = whorls == 1 ? 0 : w / (float)(whorls - 1);
                float h = y0 + (y1 - y0) * t + J(0.12f);
                float spin = (float)rng.NextDouble() * MathF.Tau;
                for (int i = 0; i < whorlSize; i++)
                    Add(h, spin + i * MathF.Tau / whorlSize + J(0.3f), t);
            }
        }
        else
        {
            const float golden = 2.39996f;
            float spin = (float)rng.NextDouble() * MathF.Tau;
            for (int i = 0; i < count; i++)
            {
                float t = count == 1 ? 0 : i / (float)(count - 1);
                Add(y0 + (y1 - y0) * t + J(0.1f), spin + i * golden, t);
            }
        }

        // The top tuft rides on the trunk tip.
        float topH = tree.Height * 0.97f;
        float topSize = crownHeight * def.BranchLength * 0.55f * def.FoliageScale * 1.6f;
        list.Add(new Branch(list.Count, topH, grid.BandAt(topH), 0f, MathF.PI / 2f, MathF.Max(0.6f, crownHeight * 0.12f),
            MathF.Max(0.03f, grid.OriginalRadiusAtHeight(topH) * 0.8f), topSize, true));
        return list;
    }
}
