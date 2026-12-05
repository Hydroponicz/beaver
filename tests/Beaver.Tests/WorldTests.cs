using System;
using System.IO;
using System.Linq;
using Beaver.Save;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Xunit;

namespace Beaver.Tests;

public class WorldTests
{
    static WorldTests()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", "trees.json"))) dir = Path.GetDirectoryName(dir);
        TreeSpeciesDb.LoadJson(File.ReadAllText(Path.Combine(dir!, "data", "trees.json")));
    }

    // A small map with the density/size ramps shrunk to fit inside its edge mountains.
    private static readonly WorldParams P = new() { Size = 1024f, DenseDistance = 350f, BigDistance = 380f };

    private static Simulation MakeSim(int seed = 1234)
    {
        WorldParams.Current = P;
        var sim = new Simulation();
        sim.State.WorldSeed = seed;
        sim.State.WorldSize = 1024f;
        return sim;
    }

    [Fact]
    public void Same_Seed_Same_World()
    {
        var a = new WorldMap(42, 512, P);
        var b = new WorldMap(42, 512, P);
        var c = new WorldMap(43, 512, P);
        Assert.Equal(a.Heights, b.Heights);
        Assert.NotEqual(a.Heights, c.Heights);
        Assert.Equal(a.Forest.TreesInChunk(3, 4), b.Forest.TreesInChunk(3, 4));
    }

    [Fact]
    public void Yard_Is_Flat_And_Lowest_Area_Rises_Outward()
    {
        var map = new WorldMap(7, 1024, P);
        for (float dx = -15; dx <= 15; dx += 5)
            Assert.InRange(map.Height(P.YardX + dx, P.YardZ + dx), -0.05f, 0.05f);
        float edge = new[] { (450f, 0f), (-450f, 0f), (0f, 450f), (0f, -450f) }.Average(p => map.Height(p.Item1, p.Item2));
        Assert.True(edge > 40f, $"edges should be mountains, avg {edge}");
    }

    [Fact]
    public void Forest_Is_Sparse_Near_Camp_And_Dense_Far_Out()
    {
        var map = new WorldMap(99, 1024, P);
        int Count(float minD, float maxD)
        {
            int trees = 0, chunks = 0;
            for (int cz = 0; cz < map.Forest.ChunksPerSide; cz++)
            for (int cx = 0; cx < map.Forest.ChunksPerSide; cx++)
            {
                float x = map.Origin + (cx + 0.5f) * P.ChunkSize, z = map.Origin + (cz + 0.5f) * P.ChunkSize;
                float d = map.DistanceToYard(x, z);
                if (d < minD || d >= maxD) continue;
                chunks++;
                trees += map.Forest.TreesInChunk(cx, cz).Count;
            }
            return chunks == 0 ? 0 : trees / chunks;
        }
        int near = Count(0, 120), far = Count(250, 380); // beyond ~400 m is the bare edge ring of this 1 km test map
        Assert.True(far > near * 3, $"near {near}/chunk vs far {far}/chunk");
        Assert.DoesNotContain(map.Forest.TreesInChunk(map.Forest.ChunkAt(P.YardX, P.YardZ).Cx, map.Forest.ChunkAt(P.YardX, P.YardZ).Cz),
            t => map.DistanceToYard(t.X, t.Z) < P.ClearRadius);
    }

    [Fact]
    public void Far_Trees_Are_Bigger()
    {
        var map = new WorldMap(5, 1024, P);
        var all = Enumerable.Range(0, map.Forest.ChunksPerSide * map.Forest.ChunksPerSide)
            .SelectMany(i => map.Forest.TreesInChunk(i % map.Forest.ChunksPerSide, i / map.Forest.ChunksPerSide)).ToList();
        float near = all.Where(t => map.DistanceToYard(t.X, t.Z) < 150).Average(t => t.Scale);
        float far = all.Where(t => map.DistanceToYard(t.X, t.Z) > 300).Average(t => t.Scale);
        Assert.True(far > near + 0.4f, $"near {near}, far {far}");
    }

    [Fact]
    public void Get_Matches_Chunk_Listing()
    {
        var map = new WorldMap(3, 512, P);
        foreach (var t in map.Forest.TreesInChunk(1, 2)) Assert.Equal(t, map.Forest.Get(t.SourceId));
    }

    [Fact]
    public void Chopping_A_Generated_Tree_Claims_It_Once()
    {
        var sim = MakeSim();
        var gen = Enumerable.Range(0, 64).SelectMany(i => sim.World.Forest.TreesInChunk(i % 8, i / 8)).First();
        int virtualId = TreeClaims.VirtualId(gen.SourceId);
        var events = new System.Collections.Generic.List<SimEvent>();

        sim.Execute(new ChopCommand(virtualId, 0.6f, 0f));
        sim.Execute(new ChopCommand(virtualId, 0.6f, 0f)); // a second hit on the stale virtual id hits the same tree
        sim.DrainEvents(events);

        var tree = Assert.Single(sim.State.Trees);
        Assert.Equal(gen.SourceId, tree.Source);
        Assert.Contains(gen.SourceId, sim.State.ClaimedSources);
        Assert.Single(events.OfType<TreeClaimed>());
        Assert.Equal(2, events.OfType<TreeHit>().Count());
        Assert.Equal(gen.X, tree.X);
        var (h0, _) = ForestGen.BaseSize(tree.SpeciesDef);
        Assert.Equal(h0 * gen.Scale, tree.Height, 3);
    }

    [Fact]
    public void Seed_And_Claims_Survive_Save_Load()
    {
        var sim = MakeSim(777);
        var gen = sim.World.Forest.TreesInChunk(5, 5).Concat(sim.World.Forest.TreesInChunk(10, 10)).First();
        sim.Execute(new ForceFellCommand(TreeClaims.VirtualId(gen.SourceId), 0.5f, 0f));
        string dir = Path.Combine(Path.GetTempPath(), "beaver_world_" + Guid.NewGuid());
        try
        {
            var saves = new SaveSystem(dir);
            saves.Save("w", sim.State, "test");
            var loaded = saves.Load("w").State;
            Assert.Equal(777, loaded.WorldSeed);
            Assert.Equal(1024f, loaded.WorldSize);
            Assert.Contains(gen.SourceId, loaded.ClaimedSources);
            Assert.Equal(TreeState.Felled, loaded.Trees.Single(t => t.Source == gen.SourceId).State);
        }
        finally { Directory.Delete(dir, true); }
    }
}
