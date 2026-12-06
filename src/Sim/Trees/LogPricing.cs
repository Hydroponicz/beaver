using System;
using Beaver.Debugging;

namespace Beaver.Sim.Trees;

/// <summary>
/// What a log is worth. Price per m³ comes from the species data; limbing matters.
/// (The sawmill's max log length and standard-length bonuses come later, see DESIGN.md.)
/// </summary>
public static class LogPricing
{
    public static readonly CVar<float> PriceMultiplier =
        new CVar<float>("econ.price_mult", 1f, "Multiplier on all log prices", CVarFlags.Cheat).WithRange(0f, 1000f);
    public static readonly CVar<float> UnlimbedMultiplier =
        new CVar<float>("econ.unlimbed_mult", 0.6f, "Price multiplier for logs that still have branches").WithRange(0f, 1f);

    /// <summary>Volume of a trunk piece (a tapered frustum) in m³.</summary>
    public static double Volume(TreeData tree, TrunkSpan span)
    {
        var grid = tree.GridOrPristine();
        float y0 = span.Start * grid.BandHeight, y1 = span.End * grid.BandHeight;
        double r0 = grid.OriginalRadiusAtHeight(y0), r1 = grid.OriginalRadiusAtHeight(y1);
        return Math.PI * (y1 - y0) / 3.0 * (r0 * r0 + r0 * r1 + r1 * r1);
    }

    /// <param name="bonus">Extra multiplier (skills: Haggler).</param>
    public static double Value(TreeData tree, TrunkSpan span, double bonus = 1)
    {
        double value = Volume(tree, span) * tree.SpeciesDef.PricePerM3 * PriceMultiplier.Value * bonus;
        if (!tree.IsLimbed(span)) value *= UnlimbedMultiplier.Value;
        return Math.Round(value, 2);
    }
}
