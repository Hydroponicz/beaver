using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Save;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Xunit;

namespace Beaver.Tests;

/// <summary>Foreman's Office orders: rolling offers, taking, delivering by selling logs, rewards.</summary>
[Collection("ChallengeDb")]
public class OrderTests
{
    public OrderTests()
    {
        TreeSpeciesDb.LoadJson(File.ReadAllText(FindData("trees.json")));
        ChallengeDb.Clear(); // no challenges: keeps money/XP assertions about orders only
        OrderDb.Clear();
        OrderDb.LoadJson(File.ReadAllText(FindData("orders.json")));
        UpgradeDb.Clear();
        UpgradeDb.LoadJson(File.ReadAllText(FindData("upgrades.json")));
    }

    private static string FindData(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", name))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new FileNotFoundException(name), "data", name);
    }

    private sealed record Raise(SimEvent Evt) : ISimCommand
    {
        public void Execute(SimContext ctx) => ctx.Emit(Evt);
    }

    private static List<SimEvent> Run(Simulation sim, ISimCommand cmd)
    {
        sim.Execute(cmd);
        var list = new List<SimEvent>();
        sim.DrainEvents(list);
        return list;
    }

    private static Simulation NewSim(int seed = 42)
    {
        var sim = new Simulation();
        sim.State.WorldSeed = seed;
        Run(sim, new RefillOrdersCommand());
        return sim;
    }

    /// <summary>A sold log that fits (or not) the given order.</summary>
    private static LogSold Sold(Order o, bool fits = true)
    {
        string species = o.Species.Length > 0 ? o.Species : "pine";
        if (!fits) species = species == "pine" ? "birch" : "pine";
        float length = o.MinLength ?? 1f;
        if (o.MaxLength is float max) length = Math.Min(length, max);
        float diameter = o.MinDiameter ?? 0.3f;
        if (!fits && o.Species.Length == 0) length = (o.MaxLength ?? 1f) + 5f; // "any species" order: break the length instead
        return new LogSold(1, 0, 20, true, Simulation.LocalPlayerId, species, length, diameter);
    }

    [Fact]
    public void Data_Is_Well_Formed()
    {
        Assert.NotEmpty(OrderDb.All);
        foreach (var t in OrderDb.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Client), t.Id);
            Assert.True(t.Count.Length is 1 or 2 && t.Count.Min() >= 1, t.Id);
            Assert.True(t.BonusPerLog.Length >= 1 && t.BonusPerLog.Min() >= 0, t.Id);
            Assert.True(t.Weight > 0, t.Id);
            if (t.Species.Length > 0) Assert.NotNull(TreeSpeciesDb.Get(t.Species));
            if (t.Requires.Length > 0) Assert.NotNull(UpgradeDb.Get(t.Requires));
        }
        Assert.Contains(OrderDb.All, t => t.MinLevel <= 1); // something to do on day one
    }

    [Fact]
    public void Board_Fills_Deterministically_With_Level_One_Orders()
    {
        var a = NewSim();
        var b = NewSim();
        Assert.Equal(OrderDb.Offers, Orders.Offered(a.State).Count());
        Assert.Equal(a.State.Orders.Select(o => o.Describe() + o.Bonus), b.State.Orders.Select(o => o.Describe() + o.Bonus));
        Assert.All(a.State.Orders, o => Assert.True(OrderDb.Get(o.Template)!.MinLevel <= 1));
        Assert.All(a.State.Orders, o => Assert.Equal("", OrderDb.Get(o.Template)!.Requires)); // no chainsaw yet
        Assert.All(a.State.Orders, o => Assert.True(o.Bonus > 0 && o.Count > 0));
        Assert.Equal(a.State.Orders.Count, a.State.Orders.Select(o => o.Template).Distinct().Count()); // no duplicates when avoidable
    }

    [Fact]
    public void Can_Take_Up_To_The_Limit_And_The_Board_Refills()
    {
        var sim = NewSim();
        var ids = Orders.Offered(sim.State).Select(o => o.Id).ToList();
        for (int i = 0; i < OrderDb.MaxTaken; i++) Run(sim, new TakeOrderCommand(ids[i]));
        Assert.Equal(OrderDb.MaxTaken, Orders.Taken(sim.State).Count());
        Assert.Equal(OrderDb.Offers, Orders.Offered(sim.State).Count());
        var extra = Orders.Offered(sim.State).First().Id;
        var events = Run(sim, new TakeOrderCommand(extra));
        Assert.Contains(events, e => e is OrderRefused);
        Assert.Equal(OrderDb.MaxTaken, Orders.Taken(sim.State).Count());
    }

    [Fact]
    public void Fitting_Logs_Complete_The_Order_With_Bonus_And_Xp()
    {
        var sim = NewSim();
        var order = Orders.Offered(sim.State).First();
        Run(sim, new TakeOrderCommand(order.Id));
        double money = sim.State.Money, xp = sim.State.Xp;

        Run(sim, new Raise(Sold(order, fits: false)));
        Assert.Equal(0, order.Delivered);

        List<SimEvent> events = new();
        for (int i = 0; i < order.Count; i++) events = Run(sim, new Raise(Sold(order)));
        Assert.Contains(events, e => e is OrderCompleted c && c.OrderId == order.Id);
        Assert.DoesNotContain(sim.State.Orders, o => o.Id == order.Id);
        Assert.Equal(money + order.Bonus, sim.State.Money);
        Assert.Equal(xp + order.Xp, sim.State.Xp);
        Assert.Equal(1, sim.State.GetStat(Stats.OrdersCompleted));
        Assert.Equal(OrderDb.Offers, Orders.Offered(sim.State).Count());
    }

    [Fact]
    public void Offers_Do_Not_Count_Until_Taken()
    {
        var sim = NewSim();
        var order = Orders.Offered(sim.State).First();
        Run(sim, new Raise(Sold(order)));
        Assert.Equal(0, order.Delivered);
    }

    [Fact]
    public void Requirements_Are_Checked()
    {
        var o = new Order { Species = "birch", Count = 2, MinLength = 3, MaxLength = 4, MinDiameter = 0.3f, Limbed = true };
        Assert.True(o.Accepts("birch", 3.5f, 0.32f, true));
        Assert.False(o.Accepts("pine", 3.5f, 0.32f, true));
        Assert.False(o.Accepts("birch", 2.9f, 0.32f, true));
        Assert.False(o.Accepts("birch", 4.2f, 0.32f, true));
        Assert.False(o.Accepts("birch", 3.5f, 0.25f, true));
        Assert.False(o.Accepts("birch", 3.5f, 0.32f, false));
        Assert.Equal("2 birch logs, 3–4 m long, at least 30 cm thick, limbed", o.Describe());
    }

    [Fact]
    public void Dropping_Replaces_The_Order()
    {
        var sim = NewSim();
        var order = Orders.Offered(sim.State).First();
        Run(sim, new TakeOrderCommand(order.Id));
        Run(sim, new DropOrderCommand(order.Id));
        Assert.Empty(Orders.Taken(sim.State));
        Assert.Equal(OrderDb.Offers, Orders.Offered(sim.State).Count());
    }

    [Fact]
    public void Selling_A_Real_Log_Counts_With_Its_Size()
    {
        var sim = new Simulation();
        sim.State.Orders.Add(new Order { Id = 1, Template = "test", Client = "Test", Species = "pine", Count = 2, MinLength = 3, Taken = true, Bonus = 10 });
        sim.Execute(new SpawnTreeCommand("pine", 0, 0, 0, 0, 10, 0.25f, 1));
        var tree = sim.State.Trees[0];
        tree.State = TreeState.Felled;
        tree.Pieces.Clear();
        tree.Pieces.Add(new TrunkSpan(0, tree.EnsureGrid().Bands));
        Run(sim, new SellLogCommand(tree.Id, 0));
        Assert.Equal(1, sim.State.Orders[0].Delivered);
    }

    [Fact]
    public void Orders_Survive_Save_And_Load()
    {
        var sim = NewSim();
        var order = Orders.Offered(sim.State).First();
        Run(sim, new TakeOrderCommand(order.Id));
        var dir = Path.Combine(Path.GetTempPath(), "beaver-order-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var saves = new SaveSystem(dir);
            saves.Save("t", sim.State, "test");
            var loaded = saves.Load("t").State;
            Assert.Equal(sim.State.Orders.Count, loaded.Orders.Count);
            Assert.True(loaded.Orders.Single(o => o.Id == order.Id).Taken);
            Assert.Equal(sim.State.OrderRolls, loaded.OrderRolls);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
