using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Save;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Xunit;

namespace Beaver.Tests;

/// <summary>Challenges, stats and XP. Uses a small fixed list so the tests don't depend on tuning.</summary>
[Collection("ChallengeDb")]
public class ProgressionTests
{
    private const string Json = """
    {
      "active": 2,
      "levels": { "base": 100, "step": 50 },
      "challenges": [
        { "id": "fell_1", "order": 0, "text": "Fell a tree", "stat": "trees_felled", "target": 1, "xp": 60, "money": 10 },
        { "id": "fell_3", "order": 1, "text": "Fell 3 trees", "stat": "trees_felled", "target": 3, "xp": 60, "money": 0 },
        { "id": "sell_2", "order": 2, "text": "Sell 2 logs", "stat": "logs_sold", "target": 2, "xp": 10, "money": 0 },
        { "id": "limb_1", "order": 3, "text": "Limb a log", "stat": "logs_limbed", "target": 1, "xp": 10, "money": 0 }
      ]
    }
    """;

    private sealed record Raise(SimEvent Evt) : ISimCommand
    {
        public void Execute(SimContext ctx) => ctx.Emit(Evt);
    }

    private static Simulation NewSim()
    {
        ChallengeDb.Clear();
        ChallengeDb.LoadJson(Json);
        return new Simulation();
    }

    private static List<SimEvent> Do(Simulation sim, SimEvent evt, int player = Simulation.LocalPlayerId)
    {
        sim.Execute(new Raise(evt), player);
        var list = new List<SimEvent>();
        sim.DrainEvents(list);
        return list;
    }

    private static TreeFelled Felled(int player = 0) => new(1, 0, 0, false, player);

    [Fact]
    public void One_Challenge_Per_Stat_Is_Active()
    {
        var sim = NewSim();
        Assert.Equal(new[] { "fell_1", "sell_2" }, Progression.Active(sim.State).Select(c => c.Id));
    }

    [Fact]
    public void Completing_Rewards_Xp_And_Money_And_Unlocks_The_Next_Rung()
    {
        var sim = NewSim();
        var events = Do(sim, Felled());
        Assert.Contains(events, e => e is ChallengeCompleted { ChallengeId: "fell_1" });
        Assert.Equal(10, sim.State.Money);
        Assert.Equal(60, sim.State.Xp);
        Assert.Equal(new[] { "fell_3", "sell_2" }, Progression.Active(sim.State).Select(c => c.Id));
        // The fell that finished fell_1 doesn't count for fell_3.
        Assert.Equal(0, Progression.ProgressOf(sim.State, ChallengeDb.Get("fell_3")!));
        Do(sim, Felled());
        Assert.Equal(1, Progression.ProgressOf(sim.State, ChallengeDb.Get("fell_3")!));
    }

    [Fact]
    public void World_Actions_Do_Not_Count()
    {
        var sim = NewSim();
        Do(sim, Felled(Simulation.WorldPlayerId), Simulation.WorldPlayerId);
        Do(sim, new BranchCut(1, 0, 0, Simulation.WorldPlayerId), Simulation.WorldPlayerId);
        Assert.Equal(0, sim.State.GetStat(Stats.TreesFelled));
        Assert.Equal(0, sim.State.GetStat(Stats.BranchesCut));
    }

    [Fact]
    public void Selling_Counts_Logs_And_Money()
    {
        var sim = NewSim();
        Do(sim, new LogSold(1, 0, 30, true, 0));
        Do(sim, new LogSold(1, 5, 12.5, false, 0));
        Assert.Equal(2, sim.State.GetStat(Stats.LogsSold));
        Assert.Equal(42.5, sim.State.GetStat(Stats.MoneyEarned));
        Assert.True(sim.State.Challenges["sell_2"].Done);
    }

    [Fact]
    public void Levels_Follow_The_Curve()
    {
        var sim = NewSim();
        Assert.Equal(1, Progression.Level(sim.State));
        sim.Execute(new GiveXpCommand(99));
        Assert.Equal(1, Progression.Level(sim.State));
        var events = new List<SimEvent>(); sim.DrainEvents(events);
        sim.Execute(new GiveXpCommand(1 + 150 + 200)); // 100 → L2, +150 → L3, +200 → L4
        events.Clear(); sim.DrainEvents(events);
        Assert.Equal(4, Progression.Level(sim.State));
        Assert.Equal(new[] { 2, 3, 4 }, events.OfType<LevelUp>().Select(l => l.Level));
    }

    [Fact]
    public void Progress_Survives_Save_And_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-prog-" + System.Guid.NewGuid());
        try
        {
            var sim = NewSim();
            Do(sim, Felled());
            Do(sim, Felled());
            var saves = new SaveSystem(dir);
            saves.Save("p", sim.State, "test");
            var state = saves.Load("p").State;
            Assert.Equal(2, state.GetStat(Stats.TreesFelled));
            Assert.True(state.Challenges["fell_1"].Done);
            Assert.Equal(1, Progression.ProgressOf(state, ChallengeDb.Get("fell_3")!));
            Assert.Equal(60, state.Xp);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Shipped_Data_Is_Well_Formed()
    {
        string? dir = System.AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", "challenges.json"))) dir = Path.GetDirectoryName(dir);
        ChallengeDb.Clear();
        int n = ChallengeDb.LoadJson(File.ReadAllText(Path.Combine(dir!, "data", "challenges.json")));
        var all = ChallengeDb.All.ToList();
        Assert.Equal(n, all.Count);
        var known = typeof(Stats).GetFields().Select(f => (string)f.GetValue(null)!).ToHashSet();
        foreach (var c in all)
        {
            Assert.Contains(c.Stat, known);
            Assert.True(c.Target > 0 && c.Xp >= 0 && c.Money >= 0, c.Id);
            Assert.False(string.IsNullOrWhiteSpace(c.Text), c.Id);
        }
        // Each stat's ladder goes up.
        foreach (var g in all.GroupBy(c => c.Stat))
        {
            var targets = g.OrderBy(c => c.Order).Select(c => c.Target).ToList();
            Assert.True(targets.SequenceEqual(targets.OrderBy(t => t)), g.Key);
        }
        ChallengeDb.Clear();
    }
}
