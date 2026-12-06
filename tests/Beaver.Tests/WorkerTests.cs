using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Xunit;

namespace Beaver.Tests;

/// <summary>Woodcutters: hiring, the crew cap, wages per day, and the fell → limb → haul → sell loop.</summary>
[Collection("ChallengeDb")]
public class WorkerTests
{
    private static readonly WorldParams P = new() { Size = 1024f, DenseDistance = 350f, BigDistance = 380f };

    public WorkerTests()
    {
        TreeSpeciesDb.LoadJson(File.ReadAllText(FindData("trees.json")));
        WorkerDb.LoadJson(File.ReadAllText(FindData("workers.json")));
        ChallengeDb.Clear();
        ChallengeDb.LoadJson(File.ReadAllText(FindData("challenges.json")));
        DayClock.DayLength.Value = 1800f;
        WorkerDb.Speed.Value = 1f;
    }

    private static string FindData(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", name))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new FileNotFoundException(name), "data", name);
    }

    private static Simulation MakeSim(double money = 1000)
    {
        WorldParams.Current = P;
        var sim = new Simulation();
        sim.State.WorldSeed = 1234;
        sim.State.WorldSize = 1024f;
        sim.State.Money = money;
        return sim;
    }

    private static List<SimEvent> Run(Simulation sim, ISimCommand cmd)
    {
        sim.Execute(cmd);
        var list = new List<SimEvent>();
        sim.DrainEvents(list);
        return list;
    }

    /// <summary>Steps until the condition holds (or the time runs out). Returns every event.</summary>
    private static List<SimEvent> RunUntil(Simulation sim, Func<bool> done, double maxSeconds)
    {
        var events = new List<SimEvent>();
        for (double t = 0; t < maxSeconds && !done(); t += 0.05)
        {
            sim.Step(0.05);
            sim.DrainEvents(events);
        }
        return events;
    }

    [Fact]
    public void Hiring_Pays_The_Rest_Of_Today_And_The_Crew_Is_Capped_At_Four()
    {
        var sim = MakeSim();
        sim.State.TimeOfDay = DayClock.Length * 0.75; // a quarter of the day left
        var events = Run(sim, new HireWorkerCommand());
        var hired = Assert.Single(events.OfType<WorkerHired>());
        double wage = WorkerDb.Settings.WagePerDay;
        Assert.Equal(Math.Ceiling(wage * 0.25), hired.Cost);
        Assert.Equal(1000 - hired.Cost, sim.State.Money);

        for (int i = 0; i < 3; i++) Run(sim, new HireWorkerCommand());
        Assert.Equal(4, sim.State.Workers.Count);
        Assert.Equal(4, sim.State.Workers.Select(w => w.Name).Distinct().Count());
        var refused = Run(sim, new HireWorkerCommand()).OfType<WorkerRefused>().Single();
        Assert.Contains("full", refused.Reason);
        Assert.Equal(4, sim.State.Workers.Count);

        Run(sim, new FireWorkerCommand(sim.State.Workers[0].Id));
        Assert.Equal(3, sim.State.Workers.Count);
    }

    [Fact]
    public void Cant_Hire_Without_The_Money()
    {
        var sim = MakeSim(money: 5);
        Assert.Contains(Run(sim, new HireWorkerCommand()), e => e is WorkerRefused);
        Assert.Empty(sim.State.Workers);
        Assert.Equal(5, sim.State.Money);
    }

    [Fact]
    public void Payday_Pays_Each_Worker_And_Stops_The_Ones_You_Cant_Pay()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        Run(sim, new HireWorkerCommand());
        foreach (var w in sim.State.Workers) WorkerSystem.Reset(w);
        double wage = WorkerDb.Settings.WagePerDay;
        sim.State.Money = wage * 1.5; // one wage, not two

        var events = Run(sim, new SkipDayCommand());
        Assert.Equal(2, sim.State.Day);
        var wages = Assert.Single(events.OfType<WagesPaid>());
        Assert.Equal((wage, 1, 1), (wages.Total, wages.Paid, wages.Unpaid));
        Assert.Equal(wage * 0.5, sim.State.Money);
        Assert.Equal(WorkerTask.Unpaid, sim.State.Workers[1].Task);

        // Still broke: the unpaid one waits. With money they go back to work by themselves.
        sim.Step(0.05);
        Assert.Equal(WorkerTask.Unpaid, sim.State.Workers[1].Task);
        sim.State.Money = wage + 40;
        var back = RunUntil(sim, () => sim.State.Workers[1].Task != WorkerTask.Unpaid, 1);
        Assert.Contains(back, e => e is WorkerBackToWork);
        Assert.Equal(40, sim.State.Money);
    }

    [Fact]
    public void Woodcutter_Fells_Limbs_Hauls_And_Sells_Without_Earning_Your_Xp()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        var w = sim.State.Workers[0];
        double money = sim.State.Money;

        var events = RunUntil(sim, () => w.LogsHauled > 0, 1800);

        Assert.Equal(1, w.LogsHauled);
        var felled = events.OfType<TreeFelled>().First();
        Assert.True(felled.Directed, "notch + back cut should give a directed fell");
        Assert.Equal(WorkerDb.PlayerIdOf(w.Id), felled.PlayerId);
        Assert.Contains(events, e => e is WorkerHaulStarted);
        var sold = Assert.Single(events.OfType<LogSold>());
        Assert.True(sold.Limbed);
        Assert.True(w.Earned > 0);
        Assert.True(sim.State.Money > money, "the sale is paid to you");
        // Your stats, challenges and XP only count your own work.
        Assert.Equal(0, sim.State.Xp);
        Assert.Equal(0, sim.State.GetStat(Stats.TreesFelled));
        Assert.Equal(0, sim.State.GetStat(Stats.LogsSold));
        // The log ended up at the yard.
        var p = sim.World.Params;
        Assert.InRange(MathF.Sqrt((w.X - p.YardX) * (w.X - p.YardX) + (w.Z - p.YardZ) * (w.Z - p.YardZ)), 0, WorkerDb.Settings.SellDistance + 0.5f);
    }

    [Fact]
    public void Chopping_Is_Half_Player_Speed()
    {
        // Same tree, same hit power: a woodcutter hits every second, the player about every half second.
        Assert.Equal(1.0, WorkerDb.Settings.HitInterval);
        Assert.Equal(0.5f, WorkerDb.Settings.HitPower);
    }

    [Fact]
    public void With_Hauling_Off_The_Log_Is_Left_Limbed_And_They_Move_On()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        var w = sim.State.Workers[0];
        Run(sim, new SetWorkerHaulCommand(w.Id, false));

        RunUntil(sim, () => w.TreesFelled >= 2, 1800);

        Assert.True(w.TreesFelled >= 2);
        Assert.Equal(0, w.LogsHauled);
        var first = sim.State.Trees.First(t => t.State == TreeState.Felled);
        var log = first.Pieces.First(pc => !pc.IsStump);
        Assert.True(first.IsLimbed(log));
        Assert.Equal(0, log.HauledBy);
    }

    [Fact]
    public void Two_Workers_Never_Pick_The_Same_Tree()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        Run(sim, new HireWorkerCommand());
        RunUntil(sim, () => sim.State.Workers.All(w => w.TreeSource >= 0), 30);
        var sources = sim.State.Workers.Select(w => w.TreeSource).ToList();
        Assert.All(sources, s => Assert.True(s >= 0));
        Assert.Equal(sources.Count, sources.Distinct().Count());
    }

    [Fact]
    public void Leaves_Trees_You_Touched_Alone()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        var w = sim.State.Workers[0];
        var first = WorkerSystem.FindTree(new SimContextProbe(sim).Ctx, w);
        Assert.NotNull(first);
        // You hit it first: now it's yours, and the worker picks another one.
        Run(sim, new ChopCommand(TreeClaims.VirtualId(first!.Value.SourceId), 0.6f, 0f, 0.5f));
        var next = WorkerSystem.FindTree(new SimContextProbe(sim).Ctx, w);
        Assert.NotNull(next);
        Assert.NotEqual(first.Value.SourceId, next!.Value.SourceId);
    }

    [Fact]
    public void New_Hires_Come_Out_Of_The_Bunkhouse_And_Unpaid_Ones_Go_Back()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        var w = sim.State.Workers[0];
        var (hx, hz) = WorkerDb.Home(sim.World);
        Assert.InRange(MathF.Abs(w.X - hx) + MathF.Abs(w.Z - hz), 0, 1.5f);
        RunUntil(sim, () => w.TreesFelled > 0, 1800); // out in the forest now
        sim.State.Money = 0;
        Run(sim, new SkipDayCommand());
        Assert.Equal(WorkerTask.Unpaid, w.Task);
        RunUntil(sim, () => MathF.Abs(w.X - hx) + MathF.Abs(w.Z - hz) < 1.5f, 300);
        Assert.InRange(MathF.Abs(w.X - hx) + MathF.Abs(w.Z - hz), 0, 1.5f);
    }

    [Fact]
    public void Crew_Mid_Haul_Survives_Save_And_Load()
    {
        var sim = MakeSim();
        Run(sim, new HireWorkerCommand());
        var w = sim.State.Workers[0];
        RunUntil(sim, () => w.Task == WorkerTask.Hauling, 1800);
        Assert.Equal(WorkerTask.Hauling, w.Task);
        var dir = Path.Combine(Path.GetTempPath(), "beaver-worker-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var saves = new Beaver.Save.SaveSystem(dir);
            saves.Save("t", sim.State, "test");
            var loaded = saves.Load("t").State;
            var lw = Assert.Single(loaded.Workers);
            Assert.Equal((w.Name, WorkerTask.Hauling, w.TreeId, w.PieceStart), (lw.Name, lw.Task, lw.TreeId, lw.PieceStart));
            Assert.Equal(sim.State.Day, loaded.Day);
            var piece = loaded.Trees.Single(t => t.Id == lw.TreeId).Pieces.Single(pc => pc.Start == lw.PieceStart);
            Assert.Equal(lw.Id, piece.HauledBy);

            // ...and finishes the job after loading.
            var again = MakeSim();
            again.LoadState(loaded);
            var w2 = again.State.Workers[0];
            RunUntil(again, () => w2.LogsHauled > w.LogsHauled, 600);
            Assert.Equal(w.LogsHauled + 1, w2.LogsHauled);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>Grabs the simulation's context through a command (it's internal to the sim).</summary>
    private sealed class SimContextProbe
    {
        public SimContext Ctx { get; private set; } = null!;
        public SimContextProbe(Simulation sim) => sim.Execute(new Grab(this));
        private sealed record Grab(SimContextProbe Probe) : ISimCommand
        {
            public void Execute(SimContext ctx) => Probe.Ctx = ctx;
        }
    }
}
