using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Beaver.Debugging;
using Beaver.Sim.Trees;

namespace Beaver.Sim;

/// <summary>What a woodcutter is doing right now. The display and the crew board read it.</summary>
public enum WorkerTask { Idle, ToTree, Chopping, Waiting, ToLog, Limbing, ToButt, Hauling, Unpaid }

/// <summary>
/// One hired woodcutter. Plain data in <see cref="GameState.Workers"/>: the <see cref="WorkerSystem"/> moves it
/// and makes it chop, limb and haul through the same commands the player uses.
/// </summary>
public sealed class Worker
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public float X { get; set; }
    public float Z { get; set; }
    /// <summary>Facing (radians, world, atan2(z, x) convention).</summary>
    public float Facing { get; set; }
    public WorkerTask Task { get; set; }
    /// <summary>Drag finished logs to the log yard and sell them (true), or leave them limbed where they fell.</summary>
    public bool Haul { get; set; } = true;

    /// <summary>Tree being worked (a virtual id until the first hit claims it), or 0.</summary>
    public int TreeId { get; set; }
    /// <summary>Generated source of that tree (reserves it so two workers never pick the same tree).</summary>
    public int TreeSource { get; set; } = -1;
    /// <summary>Fall direction (world angle) chosen for the current tree.</summary>
    public float FallDir { get; set; }
    /// <summary>The log being limbed / hauled (piece start band), or -1.</summary>
    public int PieceStart { get; set; } = -1;
    /// <summary>Far end of the hauled log (follows the worker like a rope).</summary>
    public float TailX { get; set; }
    public float TailZ { get; set; }
    public double Timer { get; set; }
    /// <summary>Seconds spent in the current task (for timeouts).</summary>
    public double TaskTime { get; set; }

    public int TreesFelled { get; set; }
    public int LogsHauled { get; set; }
    public double Earned { get; set; }
    public int HiredDay { get; set; }

    public bool Busy => Task is not (WorkerTask.Idle or WorkerTask.Unpaid);
}

/// <summary>Crew settings from data/workers.json.</summary>
public sealed class WorkerSettings
{
    /// <summary>Most woodcutters you can have at once.</summary>
    public int MaxWorkers { get; set; } = 4;
    public int MinLevel { get; set; } = 1;
    /// <summary>Paid for each worker at the start of every in-game day (hiring pays the rest of today).</summary>
    public double WagePerDay { get; set; } = 180;
    /// <summary>Seconds between axe hits (the player swings about every 0.5 s: 1.0 = half speed).</summary>
    public double HitInterval { get; set; } = 1.0;
    /// <summary>Axe power per hit (the player's unupgraded axe is 0.5).</summary>
    public float HitPower { get; set; } = 0.5f;
    /// <summary>Seconds per branch when limbing.</summary>
    public double LimbInterval { get; set; } = 1.0;
    public float WalkSpeed { get; set; } = 3.0f;
    public float HaulSpeed { get; set; } = 1.5f;
    /// <summary>How far from the log yard woodcutters look for trees (m).</summary>
    public float SearchRadius { get; set; } = 180f;
    /// <summary>Trees on steeper ground than this (degrees) are left alone.</summary>
    public float MaxSlope { get; set; } = 30f;
    /// <summary>Height of the notch and back cut (m).</summary>
    public float ChopHeight { get; set; } = 0.6f;
    /// <summary>Wait after a tree falls before walking to the log (s).</summary>
    public double FellWait { get; set; } = 4.0;
    /// <summary>A hauled log is sold once the worker is this close to the yard centre (m).</summary>
    public float SellDistance { get; set; } = 4f;
    /// <summary>Where the bunkhouse stands, relative to the log yard (the building faces camp, door toward -Z).</summary>
    public float BunkhouseX { get; set; } = 17.5f;
    public float BunkhouseZ { get; set; } = -2f;
    public List<string> Names { get; set; } = new() { "Woodcutter" };
}

/// <summary>Crew settings and helpers.</summary>
public static class WorkerDb
{
    public static WorkerSettings Settings { get; set; } = new();

    /// <summary>Speeds up or slows every woodcutter (testing; 1 = the data values).</summary>
    public static readonly CVar<float> Speed =
        new CVar<float>("worker.speed", 1f, "Multiplier on every woodcutter's work and walk speed (testing)", CVarFlags.Cheat).WithRange(0.1f, 50f);

    public static int LoadJson(string json)
    {
        Settings = JsonSerializer.Deserialize<WorkerSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new WorkerSettings();
        return Settings.MaxWorkers;
    }

    /// <summary>Workers act in the sim with their own player id, so events say who did it.</summary>
    public const int PlayerIdBase = -100;
    public static int PlayerIdOf(int workerId) => PlayerIdBase - workerId;
    public static bool IsWorker(int playerId) => playerId <= PlayerIdBase;
    public static int WorkerIdOf(int playerId) => PlayerIdBase - playerId;

    /// <summary>In front of the bunkhouse door: where new hires appear and unpaid workers wait.</summary>
    public static (float X, float Z) Home(Beaver.Sim.World.WorldMap world) =>
        (world.Params.YardX + Settings.BunkhouseX - 0.9f, world.Params.YardZ + Settings.BunkhouseZ - 2.8f);

    public static Worker? Get(GameState state, int id) => state.Workers.Find(w => w.Id == id);

    /// <summary>What hiring costs right now: the wage for what's left of today.</summary>
    public static double HireCost(GameState state) =>
        Math.Ceiling(Settings.WagePerDay * (1 - DayClock.Fraction(state)));

    /// <summary>Why you can't hire right now, or null.</summary>
    public static string? WhyNotHire(GameState state)
    {
        if (state.Workers.Count >= Settings.MaxWorkers) return $"your crew is full ({Settings.MaxWorkers} woodcutters)";
        if (Progression.Level(state) < Settings.MinLevel) return $"reach level {Settings.MinLevel} first";
        if (state.Money < HireCost(state)) return "not enough money";
        return null;
    }

    public static string Describe(GameState state, Worker w) => w.Task switch
    {
        WorkerTask.Idle => "Looking for a tree",
        WorkerTask.ToTree => "Walking to a tree",
        WorkerTask.Chopping => "Chopping",
        WorkerTask.Waiting => "Timber!",
        WorkerTask.ToLog or WorkerTask.Limbing => "Limbing",
        WorkerTask.ToButt => "Tying the rope",
        WorkerTask.Hauling => "Hauling to the yard",
        WorkerTask.Unpaid => "Unpaid: waiting at the bunkhouse",
        _ => w.Task.ToString(),
    };
}

// ---------------------------------------------------------------------- events

public sealed record WorkerHired(int WorkerId, double Cost) : SimEvent;
public sealed record WorkerFired(int WorkerId, string Name) : SimEvent;
public sealed record WorkerRefused(string Reason) : SimEvent;
public sealed record WorkerChanged(int WorkerId) : SimEvent;
/// <summary>Payday: Paid workers got their wage (Total), Unpaid ones stopped working.</summary>
public sealed record WagesPaid(int Day, double Total, int Paid, int Unpaid) : SimEvent;
public sealed record WorkerUnpaid(int WorkerId) : SimEvent;
public sealed record WorkerBackToWork(int WorkerId, double Wage) : SimEvent;
/// <summary>A woodcutter started dragging a log to the yard (the display stops simulating it and follows the sim's pose).</summary>
public sealed record WorkerHaulStarted(int WorkerId, int TreeId, int PieceStart) : SimEvent;
public sealed record WorkerHaulEnded(int WorkerId, int TreeId, int PieceStart) : SimEvent;

// ---------------------------------------------------------------------- commands

/// <summary>Hire a woodcutter at the Foreman's Office. Pays the wage for the rest of today.</summary>
public sealed record HireWorkerCommand : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var state = ctx.State;
        var s = WorkerDb.Settings;
        if (WorkerDb.WhyNotHire(state) is { } why) { ctx.Emit(new WorkerRefused(why)); return; }
        double cost = WorkerDb.HireCost(state);
        if (!Economy.TrySpend(ctx, cost, "wages:hire")) { ctx.Emit(new WorkerRefused("not enough money")); return; }
        int id = state.NextWorkerId++;
        var (hx, hz) = WorkerDb.Home(ctx.World);
        float x = hx + (id % 3 - 1) * 0.8f, z = hz;
        var names = s.Names.Count > 0 ? s.Names : new List<string> { "Woodcutter" };
        // Each new hire gets the next unused name (the list is shuffled by the world seed).
        var taken = state.Workers.Select(w => w.Name).ToHashSet();
        int start = (int)((uint)(state.WorldSeed * 31 + id * 7) % (uint)names.Count);
        string name = Enumerable.Range(0, names.Count).Select(i => names[(start + i) % names.Count]).FirstOrDefault(n => !taken.Contains(n)) ?? $"Woodcutter {id}";
        state.Workers.Add(new Worker { Id = id, Name = name, X = x, Z = z, Facing = MathF.PI / 2, HiredDay = state.Day });
        ctx.Emit(new WorkerHired(id, cost));
    }
}

public sealed record FireWorkerCommand(int WorkerId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var w = WorkerDb.Get(ctx.State, WorkerId);
        if (w == null) { ctx.Emit(new WorkerRefused("no such worker")); return; }
        WorkerSystem.StopHauling(ctx, w);
        ctx.State.Workers.Remove(w);
        ctx.Emit(new WorkerFired(w.Id, w.Name));
    }
}

/// <summary>Choose whether a woodcutter drags finished logs to the yard (and sells them) or leaves them.</summary>
public sealed record SetWorkerHaulCommand(int WorkerId, bool Haul) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var w = WorkerDb.Get(ctx.State, WorkerId);
        if (w == null) return;
        w.Haul = Haul;
        // Switching hauling off mid-haul drops the log where it is.
        if (!Haul && w.Task is WorkerTask.ToButt or WorkerTask.Hauling)
        {
            WorkerSystem.StopHauling(ctx, w);
            WorkerSystem.Reset(w);
        }
        ctx.Emit(new WorkerChanged(w.Id));
    }
}

/// <summary>Debug: jump to the start of the next day (payday).</summary>
public sealed record SkipDayCommand : ISimCommand
{
    public void Execute(SimContext ctx) => DayClock.Advance(ctx, DayClock.Length - ctx.State.TimeOfDay + 0.001);
}
