using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Xunit;

namespace Beaver.Tests;

/// <summary>Vehicles: buying the skidder parks one, entering/exiting, the winch's chokers, saving.</summary>
[Collection("ChallengeDb")]
public class VehicleTests
{
    private static readonly WorldParams P = new() { Size = 1024f, DenseDistance = 350f, BigDistance = 380f };

    public VehicleTests()
    {
        TreeSpeciesDb.LoadJson(File.ReadAllText(FindData("trees.json")));
        UpgradeDb.Clear();
        UpgradeDb.LoadJson(File.ReadAllText(FindData("upgrades.json")));
        VehicleDb.Clear();
        VehicleDb.LoadJson(File.ReadAllText(FindData("vehicles.json")));
    }

    private static string FindData(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", name))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new FileNotFoundException(name), "data", name);
    }

    private static Simulation MakeSim(double money = 0)
    {
        WorldParams.Current = P;
        var sim = new Simulation();
        sim.State.WorldSeed = 1234;
        sim.State.WorldSize = 1024f;
        sim.State.Money = money;
        return sim;
    }

    private static List<SimEvent> Run(Simulation sim, ISimCommand cmd, int playerId = Simulation.LocalPlayerId)
    {
        sim.Execute(cmd, playerId);
        var list = new List<SimEvent>();
        sim.DrainEvents(list);
        return list;
    }

    /// <summary>A felled tree lying around: stump plus two logs (bands 10–60 and 60–120).</summary>
    private static TreeData AddLogs(Simulation sim)
    {
        var tree = new TreeData { Id = sim.State.NextTreeId++, Species = "pine", Height = 6f, BaseRadius = 0.2f, Seed = 1 };
        tree.State = TreeState.Felled;
        tree.Pieces.Add(new TrunkSpan(0, 10, true));
        tree.Pieces.Add(new TrunkSpan(10, 60));
        tree.Pieces.Add(new TrunkSpan(60, 120));
        sim.State.Trees.Add(tree);
        return tree;
    }

    private static Vehicle BuySkidder(Simulation sim)
    {
        sim.State.Money += 3500;
        var events = Run(sim, new BuyUpgradeCommand("skidder"));
        Assert.Contains(events, e => e is UpgradeChanged);
        sim.Step(0.05);
        return Assert.Single(sim.State.Vehicles);
    }

    [Fact]
    public void Buying_The_Skidder_Parks_One_Next_To_Camp_Once()
    {
        var sim = MakeSim();
        sim.Step(0.05);
        Assert.Empty(sim.State.Vehicles);
        var v = BuySkidder(sim);
        Assert.Equal("skidder", v.Kind);
        Assert.Equal(0, v.Bay);
        var (bx, bz) = VehicleDb.Garage.ToYard(VehicleDb.Garage.Bays[0].X, VehicleDb.Garage.Bays[0].Z);
        Assert.Equal(P.YardX + bx, v.X, 3);
        Assert.Equal(P.YardZ + bz, v.Z, 3);
        Assert.True(v.Y > sim.World.Height(v.X, v.Z), "parks above the ground");
        for (int i = 0; i < 10; i++) sim.Step(0.05);
        Assert.Single(sim.State.Vehicles);
    }

    [Fact]
    public void One_Driver_At_A_Time_And_One_Vehicle_Per_Driver()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        Assert.Contains(Run(sim, new EnterVehicleCommand(v.Id)), e => e is VehicleEntered);
        Assert.Equal(Simulation.LocalPlayerId, v.Driver);
        var refused = Run(sim, new EnterVehicleCommand(v.Id), playerId: 1).OfType<VehicleRefused>().Single();
        Assert.Contains("someone else", refused.Reason);

        Run(sim, new SpawnVehicleCommand("skidder", 0, 50, 0, 0));
        var second = sim.State.Vehicles[1];
        Assert.Contains("already", Run(sim, new EnterVehicleCommand(second.Id)).OfType<VehicleRefused>().Single().Reason);

        Run(sim, new ExitVehicleCommand(v.Id), playerId: 1); // not theirs: ignored
        Assert.Equal(Simulation.LocalPlayerId, v.Driver);
        Assert.Contains(Run(sim, new ExitVehicleCommand(v.Id)), e => e is VehicleExited);
        Assert.Null(v.Driver);
        Assert.Contains(Run(sim, new EnterVehicleCommand(v.Id), playerId: 1), e => e is VehicleEntered);
    }

    [Fact]
    public void Chokers_Limit_Logs_On_The_Winch_And_Upgrade_Raises_It()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        var a = AddLogs(sim);
        var b = AddLogs(sim);
        Assert.Equal(2, VehicleDb.Chokers(sim.State, v));

        Run(sim, new HookLogCommand(v.Id, a.Id, 10, 0, 0.3f, 0));
        Assert.Contains("already", Run(sim, new HookLogCommand(v.Id, a.Id, 10, 0, 0.3f, 0)).OfType<VehicleRefused>().Single().Reason);
        Run(sim, new HookLogCommand(v.Id, a.Id, 60, 0, 3.3f, 0));
        Assert.Contains("chokers", Run(sim, new HookLogCommand(v.Id, b.Id, 10, 0, 0.3f, 0)).OfType<VehicleRefused>().Single().Reason);
        Assert.Contains("no such log", Run(sim, new HookLogCommand(v.Id, b.Id, 0, 0, 0, 0)).OfType<VehicleRefused>().Single().Reason); // the stump

        sim.State.Money = 500;
        Run(sim, new BuyUpgradeCommand("chokers"));
        Assert.Equal(3, VehicleDb.Chokers(sim.State, v));
        Run(sim, new HookLogCommand(v.Id, b.Id, 10, 0, 0.3f, 0));
        Assert.Equal(3, v.Hooks.Count);

        Run(sim, new UnhookLogCommand(v.Id, a.Id, 60));
        Assert.Equal(2, v.Hooks.Count);
        Run(sim, new UnhookLogCommand(v.Id));
        Assert.Empty(v.Hooks);
    }

    [Fact]
    public void Selling_A_Hooked_Log_Takes_It_Off_The_Winch()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        var tree = AddLogs(sim);
        Run(sim, new HookLogCommand(v.Id, tree.Id, 10, 0, 0.3f, 0));
        Run(sim, new HookLogCommand(v.Id, tree.Id, 60, 0, 3.3f, 0));
        Run(sim, new SellLogCommand(tree.Id, 10));
        var events = new List<SimEvent>();
        sim.Step(0.05);
        sim.DrainEvents(events);
        Assert.Single(v.Hooks);
        Assert.Equal(60, v.Hooks[0].PieceStart);
        Assert.Contains(events, e => e is VehicleHooksChanged);
    }

    [Fact]
    public void A_Log_A_Woodcutter_Is_Hauling_Cannot_Be_Hooked()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        var tree = AddLogs(sim);
        tree.Pieces[1].HauledBy = 1;
        Assert.Contains("woodcutter", Run(sim, new HookLogCommand(v.Id, tree.Id, 10, 0, 0, 0)).OfType<VehicleRefused>().Single().Reason);
    }

    [Fact]
    public void Park_Sends_It_Home_And_Drops_The_Load()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        var tree = AddLogs(sim);
        Run(sim, new HookLogCommand(v.Id, tree.Id, 10, 0, 0.3f, 0));
        Run(sim, new SetVehiclePoseCommand(v.Id, 100, 5, 100, 0.7071f, 0, 0, 0.7071f));
        Assert.Equal(100, v.X);
        Run(sim, new ParkVehicleCommand(v.Id));
        var (bx, _) = VehicleDb.Garage.ToYard(VehicleDb.Garage.Bays[v.Bay].X, VehicleDb.Garage.Bays[v.Bay].Z);
        Assert.Equal(P.YardX + bx, v.X, 3);
        Assert.Equal(1f, v.Qw, 3);
        Assert.Empty(v.Hooks);
    }

    [Fact]
    public void Garage_Frame_Turns_Like_The_Other_Buildings()
    {
        var g = new GarageDef { X = -23, Z = -2, Yaw = 180 };
        // Turned 180°: local +X goes to world -X and the open front (+Z) faces -Z.
        var (x, z) = g.ToYard(2f, 4f);
        Assert.Equal(-25f, x, 3);
        Assert.Equal(-6f, z, 3);
        Assert.Equal(0f, g.NoseOutYaw, 3);
        Assert.Equal(90f, new GarageDef { Yaw = -90 }.NoseOutYaw, 3);
    }

    [Fact]
    public void Each_Vehicle_Gets_Its_Own_Bay_And_Parking_Is_Refused_While_Driving()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        Run(sim, new SpawnVehicleCommand("skidder", 0, 50, 0, 0));
        sim.Step(0.05);
        var second = sim.State.Vehicles[1];
        Assert.Equal(1, second.Bay);
        Run(sim, new SpawnVehicleCommand("skidder", 0, 50, 0, 0));
        sim.Step(0.05);
        Assert.Equal(-1, sim.State.Vehicles[2].Bay); // two bays, both taken
        Assert.Equal(-1, VehicleDb.FreeBay(sim.State));

        Run(sim, new RemoveVehicleCommand(second.Id));
        Assert.Equal(1, VehicleDb.FreeBay(sim.State));

        Run(sim, new SetVehiclePoseCommand(v.Id, 100, 5, 100, 0, 0, 0, 1));
        Run(sim, new EnterVehicleCommand(v.Id));
        Assert.Contains(Run(sim, new ParkVehicleCommand(v.Id)), e => e is VehicleRefused);
        Assert.Equal(100, v.X);
    }

    [Fact]
    public void Old_Saves_Without_A_Bay_Get_One()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        v.Bay = -1;
        sim.Step(0.05);
        Assert.Equal(0, v.Bay);
    }

    [Fact]
    public void Vehicles_And_Hooks_Survive_Save_And_Load_But_Nobody_Is_Driving()
    {
        var sim = MakeSim();
        var v = BuySkidder(sim);
        var tree = AddLogs(sim);
        Run(sim, new HookLogCommand(v.Id, tree.Id, 60, 0.1f, 3.3f, 0));
        Run(sim, new SetVehiclePoseCommand(v.Id, 12, 3, -40, 0, 0.3826f, 0, 0.9239f));
        Run(sim, new EnterVehicleCommand(v.Id));

        string dir = Path.Combine(Path.GetTempPath(), "beaver-vehicle-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var saves = new Beaver.Save.SaveSystem(dir);
            saves.Save("t", sim.State, "test");
            var loaded = saves.Load("t").State;
            var lv = Assert.Single(loaded.Vehicles);
            Assert.Equal(("skidder", 12f, -40f), (lv.Kind, lv.X, lv.Z));
            Assert.Equal(0.3826f, lv.Qy, 4);
            Assert.Null(lv.Driver);
            Assert.Equal(0, lv.Bay);
            var hook = Assert.Single(lv.Hooks);
            Assert.Equal((tree.Id, 60, 3.3f), (hook.TreeId, hook.PieceStart, hook.Y));
            Assert.Equal(2, loaded.NextVehicleId);
        }
        finally { Directory.Delete(dir, true); }
    }
}
