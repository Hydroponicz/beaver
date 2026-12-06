using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Save;
using Beaver.Sim;
using Xunit;

namespace Beaver.Tests;

public class UpgradeTests
{
    static UpgradeTests()
    {
        string? dir = System.AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", "upgrades.json"))) dir = Path.GetDirectoryName(dir);
        UpgradeDb.LoadJson(File.ReadAllText(Path.Combine(dir!, "data", "upgrades.json")));
    }

    private static List<SimEvent> Run(Simulation sim, ISimCommand cmd)
    {
        sim.Execute(cmd);
        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        return events;
    }

    [Fact]
    public void Chain_Needs_The_Chainsaw_First()
    {
        var sim = new Simulation();
        sim.State.Money = 5000;
        var events = Run(sim, new BuyUpgradeCommand("saw_chain"));
        Assert.Contains(events, e => e is UpgradeRefused { UpgradeId: "saw_chain" });
        Assert.Equal(5000, sim.State.Money);
        Run(sim, new BuyUpgradeCommand("chainsaw"));
        Assert.True(UpgradeDb.Owns(sim.State, "chainsaw"));
        Assert.Equal(1, UpgradeDb.Stat(sim.State, "chainsaw"));
        Assert.Contains(Run(sim, new BuyUpgradeCommand("saw_chain")), e => e is UpgradeChanged { UpgradeId: "saw_chain", Level: 1 });
        Assert.Contains(Run(sim, new BuyUpgradeCommand("chainsaw")), e => e is UpgradeRefused { Reason: "already owned" });
    }

    [Fact]
    public void Data_Is_Well_Formed()
    {
        Assert.NotEmpty(UpgradeDb.All);
        foreach (var u in UpgradeDb.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(u.Name));
            Assert.Contains(u.Shop, new[] { "tools", "garage" }); // a counter that exists
            Assert.Equal(u.Costs.Count + 1, u.Values.Count);   // one value per level, incl. level 0
            if (u.IsTool) Assert.Equal(new double[] { 0, 1 }, u.Values); // tools: not owned / owned
            else if (u.Stat == "chokers") Assert.True(u.Values[0] >= 1);  // a count: level 0 = what the skidder comes with
            else Assert.Equal(1, u.Values[0]);                   // level 0 = the stock tool
            if (u.Requires.Length > 0) Assert.NotNull(UpgradeDb.Get(u.Requires));
            for (int i = 1; i < u.Values.Count; i++) Assert.True(u.Values[i] > u.Values[i - 1], $"{u.Id} values rise");
            for (int i = 1; i < u.Costs.Count; i++) Assert.True(u.Costs[i] > u.Costs[i - 1], $"{u.Id} costs rise");
        }
    }

    [Fact]
    public void Buying_Spends_Money_And_Raises_The_Stat()
    {
        var sim = new Simulation();
        var edge = UpgradeDb.Get("axe_edge")!;
        sim.State.Money = 1000;
        Assert.Equal(1, UpgradeDb.Stat(sim.State, "axe_power"));

        var events = Run(sim, new BuyUpgradeCommand("axe_edge"));
        Assert.Equal(1, UpgradeDb.Level(sim.State, "axe_edge"));
        Assert.Equal(1000 - edge.Costs[0], sim.State.Money);
        Assert.Equal(edge.Values[1], UpgradeDb.Stat(sim.State, "axe_power"));
        Assert.Contains(events, e => e is UpgradeChanged { UpgradeId: "axe_edge", Level: 1 });
        Assert.Contains(events, e => e is MoneyChanged);
    }

    [Fact]
    public void Cannot_Buy_Without_Money()
    {
        var sim = new Simulation();
        sim.State.Money = 1;
        var events = Run(sim, new BuyUpgradeCommand("axe_edge"));
        Assert.Equal(0, UpgradeDb.Level(sim.State, "axe_edge"));
        Assert.Equal(1, sim.State.Money);
        Assert.Contains(events, e => e is UpgradeRefused { Reason: "not enough money" });
    }

    [Fact]
    public void Cannot_Buy_Past_Max()
    {
        var sim = new Simulation();
        var rope = UpgradeDb.Get("rope")!;
        sim.State.Money = 1_000_000;
        for (int i = 0; i < rope.MaxLevel + 2; i++) Run(sim, new BuyUpgradeCommand("rope"));
        Assert.Equal(rope.MaxLevel, UpgradeDb.Level(sim.State, "rope"));
        Assert.Equal(1_000_000 - rope.Costs.Sum(), sim.State.Money);
        Assert.Null(rope.CostAt(rope.MaxLevel));
    }

    [Fact]
    public void Unknown_Upgrade_Is_Refused()
    {
        var sim = new Simulation();
        sim.State.Money = 500;
        var events = Run(sim, new BuyUpgradeCommand("jetpack"));
        Assert.Equal(500, sim.State.Money);
        Assert.Contains(events, e => e is UpgradeRefused);
    }

    [Fact]
    public void Levels_Survive_Save_And_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-upg-" + System.Guid.NewGuid());
        try
        {
            var saves = new SaveSystem(dir);
            var state = new GameState();
            state.Upgrades["axe_handle"] = 3;
            saves.Save("u", state, "test");
            var loaded = saves.Load("u");
            Assert.Equal(3, UpgradeDb.Level(loaded.State, "axe_handle"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
