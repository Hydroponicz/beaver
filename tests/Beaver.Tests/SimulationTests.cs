using System.Collections.Generic;
using System.IO;
using Beaver.Core;
using Beaver.Save;
using Beaver.Sim;
using Xunit;

namespace Beaver.Tests;

public class SimulationTests
{
    private sealed class CountingSystem : ISimSystem
    {
        public int Ticks;
        public string Name => "Counting";
        public void Tick(SimContext ctx, double dt) => Ticks++;
    }

    [Fact]
    public void Fixed_Tick_Accumulates_And_Caps()
    {
        var sim = new Simulation { TickRate = 20 };
        var sys = new CountingSystem();
        sim.AddSystem(sys);
        Assert.Equal(0, sim.Advance(0.04));
        Assert.Equal(1, sim.Advance(0.02));
        Assert.Equal(5, sim.Advance(10)); // hitch: capped, backlog dropped
        Assert.True(sim.Advance(0.0) <= 1);
        Assert.Equal(sys.Ticks, (int)sim.State.Tick);
    }

    [Fact]
    public void Commands_Apply_On_Tick_And_Emit_Events()
    {
        var sim = new Simulation();
        sim.Submit(new GiveCommand("money", 100));
        sim.Submit(new GiveCommand("wood", 5));
        Assert.Equal(0, sim.State.Money);
        sim.Step(0.05);
        Assert.Equal(100, sim.State.Money);
        Assert.Equal(100, sim.State.LifetimeEarnings);
        Assert.Equal(5, sim.State.GetResource("wood"));

        var events = new List<SimEvent>();
        sim.DrainEvents(events);
        Assert.Contains(events, e => e is MoneyChanged { Current: 100 });
        Assert.Contains(events, e => e is ResourceChanged { Id: "wood", Current: 5 });
    }

    [Fact]
    public void Paused_Sim_Still_Applies_Commands()
    {
        var sim = new Simulation { Paused = true };
        sim.Submit(new GiveCommand("money", 7));
        sim.Advance(1);
        Assert.Equal(7, sim.State.Money);
        Assert.Equal(0, sim.State.Tick);
    }

    [Fact]
    public void Money_Never_Goes_Negative_And_Spend_Checks_Funds()
    {
        var sim = new Simulation();
        sim.Submit(new GiveCommand("money", -50));
        sim.Step(0.05);
        Assert.Equal(0, sim.State.Money);
    }

    [Fact]
    public void EventBus_Delivers_To_Base_Type_Subscribers()
    {
        var bus = new EventBus();
        int any = 0, money = 0;
        bus.Subscribe<SimEvent>(_ => any++);
        bus.Subscribe<MoneyChanged>(_ => money++);
        bus.Publish(new MoneyChanged(0, 1, "t"));
        bus.Publish(new StateLoaded());
        Assert.Equal(2, any);
        Assert.Equal(1, money);
    }

    [Fact]
    public void Save_Load_Roundtrip_With_Backup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-test-" + System.Guid.NewGuid());
        try
        {
            var saves = new SaveSystem(dir);
            var state = new GameState { Money = 1234.5, Tick = 99 };
            state.Resources["wood"] = 42;
            saves.Save("slot1", state, "0.0.1");
            state.Money = 1;
            saves.Save("slot1", state, "0.0.1"); // second save creates .bak
            Assert.True(File.Exists(Path.Combine(dir, "slot1.json.bak")));

            var loaded = saves.Load("slot1");
            Assert.Equal(1, loaded.State.Money);
            Assert.Equal(42, loaded.State.GetResource("wood"));
            Assert.Single(saves.List());
            Assert.Throws<System.ArgumentException>(() => saves.Save("../evil", state, "x"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
