using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Save;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Xunit;

namespace Beaver.Tests;

public class TreeTests
{
    static TreeTests()
    {
        TreeSpeciesDb.LoadJson(File.ReadAllText(FindData("trees.json")));
    }

    private static string FindData(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", name))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new FileNotFoundException(name), "data", name);
    }

    private static (Simulation sim, TreeData tree) MakeTree(float height = 10, float radius = 0.25f)
    {
        var sim = new Simulation();
        sim.Execute(new SpawnTreeCommand("pine", 0, 0, 0, 0, height, radius, 1));
        return (sim, sim.State.Trees[0]);
    }

    [Fact]
    public void Species_Load_From_Json()
    {
        Assert.True(TreeSpeciesDb.Has("pine"));
        Assert.True(TreeSpeciesDb.Has("birch"));
        Assert.Equal("round", TreeSpeciesDb.Get("birch").CrownShape);
    }

    [Fact]
    public void Pristine_Grid_Is_Full()
    {
        var g = new TrunkGrid(10, 0.25f, 0.07f);
        Assert.Equal(200, g.Bands);
        Assert.Equal(1f, g.RemainingFraction(0), 3);
        Assert.True(g.IsBandPristine(10));
    }

    [Fact]
    public void Chop_Makes_A_Flat_Notch_That_Deepens()
    {
        var g = new TrunkGrid(10, 0.25f, 0.07f);
        float v1 = g.Chop(0.8f, 0, 0.05f, 0.07f, 0.7f);
        float d1 = g.DepthAt(g.BandAt(0.8f), 0);
        g.Chop(0.8f, 0, 0.05f, 0.07f, 0.7f);
        float d2 = g.DepthAt(g.BandAt(0.8f), 0);
        Assert.True(v1 > 0);
        Assert.InRange(d1, 0.045f, 0.055f);
        Assert.True(d2 > d1 + 0.04f, "second hit in the same spot should deepen the notch");
        // Back side untouched.
        Assert.Equal(0f, g.DepthAt(g.BandAt(0.8f), MathF.PI), 4);
        // Bands well outside the notch untouched.
        Assert.True(g.IsBandPristine(g.BandAt(2f)));
    }

    [Fact]
    public void Single_Side_Never_Cuts_Past_Max_Depth()
    {
        var g = new TrunkGrid(10, 0.25f, 0.07f);
        for (int i = 0; i < 50; i++) g.Chop(0.8f, 0, 0.1f, 0.07f, 0.7f);
        float depth = g.DepthAt(g.BandAt(0.8f), 0);
        Assert.True(depth <= g.OriginalRadius(g.BandAt(0.8f)) * 0.95f + 1e-4f);
        Assert.True(g.RemainingFraction(g.BandAt(0.8f)) > 0f);
    }

    [Fact]
    public void Chopping_One_Side_Fells_Toward_The_Notch()
    {
        var (sim, tree) = MakeTree();
        var events = new List<SimEvent>();
        float angle = 1.0f;
        for (int i = 0; i < 40 && tree.State == TreeState.Standing; i++)
            sim.Execute(new ChopCommand(tree.Id, 0.8f, angle));
        sim.DrainEvents(events);

        Assert.Equal(TreeState.Felled, tree.State);
        var felled = events.OfType<TreeFelled>().Single();
        Assert.Equal(angle, felled.FallAngle, 3);
        Assert.Equal(2, tree.Pieces.Count);
        Assert.True(tree.Pieces[0].IsStump);
        Assert.Equal(felled.FellBand, tree.Pieces[0].End);
        Assert.Equal(felled.FellBand + 1, tree.Pieces[1].Start);
        Assert.InRange(tree.Hits, 5, 12); // should be satisfying, not a slog
    }

    [Fact]
    public void Notch_Plus_Back_Cut_Is_Faster_Than_One_Side()
    {
        var (simA, oneSide) = MakeTree();
        var (simB, technique) = MakeTree();
        for (int i = 0; i < 60 && oneSide.State == TreeState.Standing; i++) simA.Execute(new ChopCommand(oneSide.Id, 0.8f, 0f));
        for (int i = 0; i < 3; i++) simB.Execute(new ChopCommand(technique.Id, 0.8f, 0f));          // face notch
        for (int i = 0; i < 60 && technique.State == TreeState.Standing; i++) simB.Execute(new ChopCommand(technique.Id, 0.85f, MathF.PI)); // back cut
        var events = new List<SimEvent>();
        simB.DrainEvents(events);
        Assert.Contains(events.OfType<TreeHit>(), h => h.Quality == HitQuality.BackCut);
        Assert.Equal(TreeState.Felled, technique.State);
        Assert.Equal(0f, technique.FallAngle, 3); // falls toward the face notch, not the back cut
        Assert.True(technique.Hits < oneSide.Hits, $"technique {technique.Hits} vs one side {oneSide.Hits}");
    }

    [Fact]
    public void Hitting_The_Same_Notch_Is_Clean_And_Faster()
    {
        var (simA, a) = MakeTree();
        var (simB, b) = MakeTree();
        int cleanHits = 0;
        for (int i = 0; i < 40 && a.State == TreeState.Standing; i++) simA.Execute(new ChopCommand(a.Id, 0.8f, 0f));
        // Sloppy: alternate heights a long way apart.
        for (int i = 0; i < 80 && b.State == TreeState.Standing; i++) simB.Execute(new ChopCommand(b.Id, i % 2 == 0 ? 0.5f : 1.3f, 0f));
        var events = new List<SimEvent>();
        simA.DrainEvents(events);
        cleanHits = events.OfType<TreeHit>().Count(h => h.Quality == HitQuality.Clean);
        Assert.True(cleanHits > 0);
        Assert.True(a.Hits < b.Hits, $"accurate {a.Hits} hits vs sloppy {b.Hits} hits");
    }

    [Fact]
    public void Lying_Log_Splits_When_Bucked()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new ForceFellCommand(tree.Id, 0.5f, 0f));
        var log = tree.Pieces.Single(p => !p.IsStump);
        float cutHeight = (log.Start + 60) * TrunkGrid.DefaultBandHeight;
        // A log lying on the ground can be bucked from the top side alone.
        for (int i = 0; i < 60 && tree.Pieces.Count == 2; i++)
            sim.Execute(new ChopCommand(tree.Id, cutHeight, MathF.PI / 2));
        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        Assert.Single(events.OfType<LogSplit>());
        Assert.Equal(3, tree.Pieces.Count);
        Assert.All(tree.Pieces.Where(p => !p.IsStump), p => Assert.True(p.Length >= ChopRules.MinLogBands.Value));
    }

    [Fact]
    public void Stump_Never_Splits()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new ForceFellCommand(tree.Id, 1.0f, 0f));
        for (int i = 0; i < 60; i++) sim.Execute(new ChopCommand(tree.Id, 0.4f, i % 2 == 0 ? 0f : MathF.PI));
        Assert.Equal(2, tree.Pieces.Count);
    }

    [Fact]
    public void Same_Hits_Give_Identical_Grids_For_Coop()
    {
        var (simA, a) = MakeTree();
        var (simB, b) = MakeTree();
        var rng = new Random(7);
        for (int i = 0; i < 12; i++)
        {
            var cmd = new ChopCommand(a.Id, 0.5f + (float)rng.NextDouble(), (float)rng.NextDouble() * 6f);
            simA.Execute(cmd);
            simB.Execute(cmd with { TreeId = b.Id });
        }
        Assert.Equal(a.Grid!.Radii, b.Grid!.Radii);
    }

    [Fact]
    public void Trees_Survive_Save_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-tree-" + Guid.NewGuid());
        try
        {
            var (sim, tree) = MakeTree();
            sim.Execute(new ChopCommand(tree.Id, 0.8f, 0f));
            var saves = new SaveSystem(dir);
            saves.Save("t", sim.State, "test");
            var loaded = saves.Load("t").State;
            Assert.Single(loaded.Trees);
            Assert.Equal(tree.Grid!.Radii, loaded.Trees[0].Grid!.Radii);
            Assert.Equal(2, loaded.NextTreeId);
        }
        finally { Directory.Delete(dir, true); }
    }
}
