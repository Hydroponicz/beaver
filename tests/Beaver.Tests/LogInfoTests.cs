using System;
using System.IO;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Xunit;

namespace Beaver.Tests;

public class LogInfoTests
{
    static LogInfoTests()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", "trees.json"))) dir = Path.GetDirectoryName(dir);
        TreeSpeciesDb.LoadJson(File.ReadAllText(Path.Combine(dir!, "data", "trees.json")));
    }

    private static TreeData Pine(float height, float radius)
    {
        var sim = new Simulation();
        sim.Execute(new SpawnTreeCommand("pine", 0, 0, 0, 0, height, radius, 1));
        return sim.State.Trees[0];
    }

    [Fact]
    public void Mass_Is_Volume_Times_Density()
    {
        var tree = Pine(10, 0.25f);
        var span = tree.Pieces[0];
        Assert.Equal(LogPricing.Volume(tree, span) * tree.SpeciesDef.Density, LogInfo.MassOf(tree, span), 6);
    }

    [Fact]
    public void Standing_Tree_Shows_Limbed_Value_And_Full_Length()
    {
        var tree = Pine(12, 0.3f);
        var info = LogInfo.For(tree, tree.Pieces[0]);
        Assert.True(info.Standing);
        Assert.Equal(info.ValueLimbed, info.ValueNow);
        Assert.InRange(info.Length, 11.9f, 12.2f);
        Assert.InRange(info.Diameter, 0.55f, 0.61f);
    }

    [Fact]
    public void Bigger_Trees_Weigh_And_Earn_More()
    {
        var small = LogInfo.For(Pine(8, 0.2f), Pine(8, 0.2f).Pieces[0]);
        var big = Pine(20, 0.5f);
        var large = LogInfo.For(big, big.Pieces[0]);
        Assert.True(large.Mass > small.Mass * 10);
        Assert.True(large.ValueLimbed > small.ValueLimbed * 10);
    }

    [Fact]
    public void Split_Pieces_Add_Up_Minus_The_Cut_Band()
    {
        var tree = Pine(10, 0.25f);
        var span = new TrunkSpan(10, 150);
        var split = LogInfo.SplitAt(span, 60, 6);
        Assert.NotNull(split);
        var (a, b) = split!.Value;
        Assert.Equal((10, 60), (a.Start, a.End));
        Assert.Equal((61, 150), (b.Start, b.End));
        double whole = LogInfo.MassOf(tree, span), cutBand = LogInfo.MassOf(tree, new TrunkSpan(60, 61));
        // Frustum pieces of a curved taper only add up approximately.
        Assert.InRange(LogInfo.MassOf(tree, a) + LogInfo.MassOf(tree, b) + cutBand, whole * 0.98, whole * 1.02);
    }

    [Fact]
    public void Split_Too_Close_To_An_End_Is_Refused()
    {
        var span = new TrunkSpan(0, 100);
        Assert.Null(LogInfo.SplitAt(span, 3, 6));
        Assert.Null(LogInfo.SplitAt(span, 95, 6));
        Assert.Null(LogInfo.SplitAt(new TrunkSpan(0, 100, isStump: true), 50, 6));
        Assert.NotNull(LogInfo.SplitAt(span, 50, 6));
    }

    [Theory]
    [InlineData(200, WeightClass.Light)]
    [InlineData(900, WeightClass.Heavy)]
    [InlineData(2000, WeightClass.TooHeavy)]
    public void Weight_Classes(double kg, WeightClass expected) =>
        Assert.Equal(expected, LogInfo.Classify(kg, lightMass: 360, capacity: 1500));
}
