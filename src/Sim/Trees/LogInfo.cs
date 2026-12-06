using System;

namespace Beaver.Sim.Trees;

/// <summary>How hard a log is to move by hand. Drives the info card and the bucking preview.</summary>
public enum WeightClass
{
    /// <summary>Barely slows you down.</summary>
    Light,
    /// <summary>Draggable, but slows you down.</summary>
    Heavy,
    /// <summary>Won't move on flat ground at your current pull: buck it (it may still slide downhill).</summary>
    TooHeavy,
}

/// <summary>Everything the player needs to judge a tree or log: size, weight and value.</summary>
public readonly record struct LogInfo(
    string Species, bool Standing, bool Limbed,
    float Length, float Diameter, double Volume, double Mass,
    double ValueLimbed, double ValueNow)
{
    /// <summary>Volume (m³) × wood density (kg/m³). Matches the physics mass of the log.</summary>
    public static double MassOf(TreeData tree, TrunkSpan span) => LogPricing.Volume(tree, span) * tree.SpeciesDef.Density;

    /// <param name="priceBonus">Extra price multiplier (skills: Haggler).</param>
    public static LogInfo For(TreeData tree, TrunkSpan span, double priceBonus = 1)
    {
        var grid = tree.GridOrPristine();
        double volume = LogPricing.Volume(tree, span);
        double limbed = volume * tree.SpeciesDef.PricePerM3 * LogPricing.PriceMultiplier.Value * priceBonus;
        bool standing = tree.State == TreeState.Standing;
        // A standing tree is judged by what it yields once limbed. A log by its state now.
        bool isLimbed = !standing && tree.IsLimbed(span);
        return new LogInfo(
            tree.Species, standing, isLimbed,
            span.Length * grid.BandHeight,
            2f * grid.OriginalRadiusAtHeight(span.Start * grid.BandHeight),
            volume, volume * tree.SpeciesDef.Density,
            Math.Round(limbed, 2),
            Math.Round(standing || isLimbed ? limbed : limbed * LogPricing.UnlimbedMultiplier.Value, 2));
    }

    public static WeightClass Classify(double mass, double lightMass, double capacity) =>
        mass <= lightMass ? WeightClass.Light : mass <= capacity ? WeightClass.Heavy : WeightClass.TooHeavy;

    /// <summary>
    /// The two pieces a buck cut at <paramref name="band"/> would make (same rule as the chop command:
    /// the cut band itself becomes chips), or null if it is too close to an end.
    /// </summary>
    public static (TrunkSpan A, TrunkSpan B)? SplitAt(TrunkSpan span, int band, int minBands)
    {
        if (span.IsStump || band - span.Start < minBands || span.End - (band + 1) < minBands) return null;
        return (new TrunkSpan(span.Start, band), new TrunkSpan(band + 1, span.End));
    }
}
