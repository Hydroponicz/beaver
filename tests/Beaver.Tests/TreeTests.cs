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
        Assert.True(events.OfType<TreeFelled>().Single().Directed);
        var oneSideEvents = new List<SimEvent>();
        simA.DrainEvents(oneSideEvents);
        Assert.False(oneSideEvents.OfType<TreeFelled>().Single().Directed);
    }

    [Theory]
    [InlineData(1.07f, 0.85f)] // back cut a bit below the notch (what players do in practice)
    [InlineData(0.80f, 0.85f)] // textbook: slightly above
    [InlineData(0.80f, 0.80f)] // level
    [InlineData(0.80f, 1.10f)] // well above
    public void Notch_Then_Back_Cut_Counts_As_Directed_Even_If_Heights_Differ(float notchHeight, float backHeight)
    {
        var (sim, tree) = MakeTree(11, 0.24f);
        float face = 1.38f;
        for (int i = 0; i < 4; i++) sim.Execute(new ChopCommand(tree.Id, notchHeight, face));
        for (int i = 0; i < 40 && tree.State == TreeState.Standing; i++) sim.Execute(new ChopCommand(tree.Id, backHeight, face + MathF.PI));
        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        var felled = events.OfType<TreeFelled>().Single();
        Assert.True(felled.Directed, $"fell at band {felled.FellBand} after {tree.Hits} hits");
        Assert.Equal(face, felled.FallAngle, 3);
    }

    [Fact]
    public void Back_Cut_From_Behind_And_A_Bit_To_The_Side_Still_Counts()
    {
        // Third-person aim: notch at 79°, "back" swings landed at -170° (111° away) in a real run.
        var (sim, tree) = MakeTree(11, 0.24f);
        float face = 79f * MathF.PI / 180f, back = -170f * MathF.PI / 180f;
        for (int i = 0; i < 4; i++) sim.Execute(new ChopCommand(tree.Id, 1.05f, face));
        for (int i = 0; i < 40 && tree.State == TreeState.Standing; i++) sim.Execute(new ChopCommand(tree.Id, 0.85f, back));
        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        Assert.Contains(events.OfType<TreeHit>(), h => h.Quality == HitQuality.BackCut);
        Assert.True(events.OfType<TreeFelled>().Single().Directed);
    }

    [Fact]
    public void Face_Notch_Is_Announced_Once()
    {
        var (sim, tree) = MakeTree();
        for (int i = 0; i < 4; i++) sim.Execute(new ChopCommand(tree.Id, 0.8f, 0.5f));
        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        var notch = events.OfType<FaceNotched>().Single();
        Assert.Equal(0.5f, notch.Angle, 3);
    }

    [Fact]
    public void Branches_Are_Deterministic_And_Within_Species_Range()
    {
        var (_, a) = MakeTree();
        var (_, b) = MakeTree();
        var ba = a.AllBranches();
        Assert.Equal(ba, b.AllBranches());
        var def = a.SpeciesDef;
        int regular = ba.Count(x => !x.IsTop);
        Assert.InRange(regular, def.BranchCountMin - def.WhorlSize, def.BranchCountMax + def.WhorlSize);
        Assert.Single(ba, x => x.IsTop);
        Assert.All(ba, x => Assert.InRange(x.Height, a.Height * def.BranchStart - 0.5f, a.Height));
    }

    [Fact]
    public void Standing_Trees_Cannot_Be_Limbed()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new LimbCommand(tree.Id, 0));
        Assert.Empty(tree.CutBranches);
    }

    [Fact]
    public void Limbing_Cuts_Each_Branch_Once_And_Reports_When_Done()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new ForceFellCommand(tree.Id, 0.5f, 0f));
        var log = tree.Pieces.Single(p => !p.IsStump);
        int total = tree.BranchesOn(log).Count();
        Assert.Equal(tree.AllBranches().Count, total); // all branches are above the cut
        Assert.False(tree.IsLimbed(log));

        foreach (var b in tree.AllBranches()) sim.Execute(new LimbCommand(tree.Id, b.Index));
        sim.Execute(new LimbCommand(tree.Id, 0)); // already cut: ignored

        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        Assert.Equal(total, events.OfType<BranchCut>().Count());
        Assert.Single(events.OfType<PieceLimbed>());
        Assert.True(tree.IsLimbed(log));
    }

    [Fact]
    public void Branches_Follow_Their_Piece_After_Bucking()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new ForceFellCommand(tree.Id, 0.5f, 0f));
        // Buck the log in the middle of the crown so branches end up on both pieces.
        var grid = tree.Grid!;
        float cut = tree.Height * 0.6f;
        for (int i = 0; i < 80 && tree.Pieces.Count < 3; i++)
            sim.Execute(new ChopCommand(tree.Id, cut, i % 2 == 0 ? MathF.PI / 2 : -MathF.PI / 2));
        Assert.Equal(3, tree.Pieces.Count);
        var logs = tree.Pieces.Where(p => !p.IsStump).ToList();
        int sum = logs.Sum(l => tree.BranchesOn(l).Count());
        Assert.Equal(tree.AllBranches().Count, sum); // every branch belongs to exactly one log
        Assert.All(logs, l => Assert.NotEmpty(tree.BranchesOn(l)));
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
            Assert.Equal(tree.AllBranches(), loaded.Trees[0].AllBranches());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Selling_A_Log_Pays_And_Removes_It()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new ForceFellCommand(tree.Id, 0.5f, 0f));
        var log = tree.Pieces.Single(p => !p.IsStump);
        double expected = LogPricing.Value(tree, log);
        Assert.True(expected > 0);

        sim.Execute(new SellLogCommand(tree.Id, log.Start));
        sim.Execute(new SellLogCommand(tree.Id, log.Start)); // already sold: ignored
        var events = new List<SimEvent>();
        sim.DrainEvents(events);

        Assert.Equal(expected, sim.State.Money, 2);
        Assert.Single(events.OfType<LogSold>());
        Assert.DoesNotContain(tree.Pieces, p => !p.IsStump);
        Assert.Single(tree.Pieces); // the stump stays
    }

    [Fact]
    public void Limbed_Logs_Are_Worth_More_And_Stumps_Cannot_Be_Sold()
    {
        var (simA, a) = MakeTree();
        var (simB, b) = MakeTree();
        simA.Execute(new ForceFellCommand(a.Id, 0.5f, 0f));
        simB.Execute(new ForceFellCommand(b.Id, 0.5f, 0f));
        foreach (var br in b.AllBranches()) simB.Execute(new LimbCommand(b.Id, br.Index));
        var logA = a.Pieces.Single(p => !p.IsStump);
        var logB = b.Pieces.Single(p => !p.IsStump);
        Assert.True(LogPricing.Value(b, logB) > LogPricing.Value(a, logA));

        simA.Execute(new SellLogCommand(a.Id, 0)); // the stump
        Assert.Equal(0, simA.State.Money);
    }

    [Fact]
    public void Standing_Trees_Cannot_Be_Sold()
    {
        var (sim, tree) = MakeTree();
        sim.Execute(new SellLogCommand(tree.Id, 0));
        Assert.Equal(0, sim.State.Money);
        Assert.Single(tree.Pieces);
    }

    [Fact]
    public void Log_Poses_Survive_Save_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-pose-" + Guid.NewGuid());
        try
        {
            var (sim, tree) = MakeTree();
            sim.Execute(new ForceFellCommand(tree.Id, 0.5f, 0f));
            var log = tree.Pieces.Single(p => !p.IsStump);
            var pose = new LogPose(1, 2, 3, 0, 0.7071f, 0, 0.7071f);
            sim.Execute(new SetLogPosesCommand(new[] { (tree.Id, log.Start, pose) }));
            var saves = new SaveSystem(dir);
            saves.Save("p", sim.State, "test");
            var loaded = saves.Load("p").State.Trees[0].Pieces.Single(p => !p.IsStump);
            Assert.Equal(pose, loaded.Pose);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Crushing_Fells_Young_Trees_Flattens_Shrubs_And_Spares_Canopy()
    {
        var sim = new Simulation();
        sim.Execute(new SpawnTreeCommand("young_pine", 0, 0, 0, 0, 4f, 0.06f, 1));
        sim.Execute(new SpawnTreeCommand("bush", 3, 0, 0, 0, 1.6f, 0.04f, 2));
        sim.Execute(new SpawnTreeCommand("pine", 6, 0, 0, 0, 12f, 0.25f, 3));
        int young = sim.State.Trees[0].Id, bush = sim.State.Trees[1].Id, pine = sim.State.Trees[2].Id;
        var events = new System.Collections.Generic.List<SimEvent>();
        sim.DrainEvents(events);
        events.Clear();

        sim.Execute(new CrushTreeCommand(young, 1f));
        sim.Execute(new CrushTreeCommand(bush, 0f));
        sim.Execute(new CrushTreeCommand(pine, 0f));
        sim.DrainEvents(events);

        Assert.Equal(TreeState.Felled, sim.State.Trees.Single(t => t.Id == young).State);
        Assert.DoesNotContain(sim.State.Trees, t => t.Id == bush);
        Assert.Equal(TreeState.Standing, sim.State.Trees.Single(t => t.Id == pine).State);
        Assert.Equal(2, events.OfType<TreeCrushed>().Count());
        Assert.Single(events.OfType<TreeFelled>(), e => e.TreeId == young && e.FellBand <= 3);
        Assert.Single(events.OfType<TreeRemoved>(), e => e.TreeId == bush);
    }

    [Fact]
    public void Undergrowth_Species_Have_Roles()
    {
        Assert.True(TreeSpeciesDb.Get("pine").IsCanopy);
        Assert.Equal("young", TreeSpeciesDb.Get("young_pine").Role);
        Assert.Equal("pine", TreeSpeciesDb.Get("young_pine").FamilyOrId);
        Assert.True(TreeSpeciesDb.Get("bush").IsBush);
    }
}
