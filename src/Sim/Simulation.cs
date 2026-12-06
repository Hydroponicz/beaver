using System;
using System.Collections.Generic;
using Beaver.Core;

namespace Beaver.Sim;

/// <summary>
/// Fixed-rate, engine-independent game simulation. The presentation layer feeds it frame
/// time via <see cref="Advance"/>, submits commands, and drains events.
/// Single-player is simply "host with one local player".
/// </summary>
public sealed class Simulation
{
    public const int LocalPlayerId = 0;
    /// <summary>Commands issued by the world itself (physics outcomes, systems), not a player.</summary>
    public const int WorldPlayerId = -1;

    private readonly Queue<(ISimCommand Command, int PlayerId)> _pending = new();
    private readonly List<SimEvent> _events = new();
    private readonly List<ISimSystem> _systems = new();
    private readonly SimContext _ctx;
    private double _accumulator;
    private double _tickRate = 20;

    public GameState State { get; private set; } = new();

    private Beaver.Sim.World.WorldMap? _world;

    /// <summary>
    /// The generated map for the current state (built on first use from the seed, then cached).
    /// Picks a random seed for a brand-new state.
    /// </summary>
    public Beaver.Sim.World.WorldMap World
    {
        get
        {
            if (State.WorldSeed == 0) State.WorldSeed = new Random().Next(1, int.MaxValue);
            if (State.WorldSize <= 0) State.WorldSize = Beaver.Sim.World.WorldParams.Current.Size;
            if (_world == null || _world.Seed != State.WorldSeed || Math.Abs(_world.Size - State.WorldSize) > _world.Cell)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _world = new Beaver.Sim.World.WorldMap(State.WorldSeed, State.WorldSize, Beaver.Sim.World.WorldParams.Current);
                Log.Info($"Generated world: seed {State.WorldSeed}, {_world.Size:0} m, heights {_world.MinHeight:0}..{_world.MaxHeight:0} m in {sw.ElapsedMilliseconds} ms");
            }
            return _world;
        }
    }

    /// <summary>Simulation ticks per second.</summary>
    public double TickRate
    {
        get => _tickRate;
        set => _tickRate = Math.Clamp(value, 1, 240);
    }

    /// <summary>When paused, systems stop ticking but commands are still applied.</summary>
    public bool Paused { get; set; }

    /// <summary>0..1 progress toward the next tick, for interpolating visuals.</summary>
    public double Alpha => _accumulator * _tickRate;

    public IReadOnlyList<ISimSystem> Systems => _systems;

    public Simulation()
    {
        _ctx = new SimContext(this);
        AddSystem(new DayClock());
        AddSystem(new WorkerSystem());
        AddSystem(new VehicleSystem());
    }

    public void AddSystem(ISimSystem system) => _systems.Add(system);

    public void Submit(ISimCommand command, int playerId = LocalPlayerId) =>
        _pending.Enqueue((command, playerId));

    /// <summary>
    /// Advances by real elapsed time, running as many fixed ticks as fit (capped to avoid a
    /// death spiral after a hitch). Returns the number of ticks run.
    /// </summary>
    public int Advance(double deltaSeconds, int maxTicks = 5)
    {
        if (Paused)
        {
            FlushCommands();
            return 0;
        }

        double step = 1.0 / _tickRate;
        _accumulator += deltaSeconds;
        int ticks = 0;
        while (_accumulator >= step && ticks < maxTicks)
        {
            Step(step);
            _accumulator -= step;
            ticks++;
        }
        if (ticks == maxTicks && _accumulator > step) _accumulator = step; // drop backlog
        return ticks;
    }

    /// <summary>Runs exactly one tick of length <paramref name="dt"/>.</summary>
    public void Step(double dt)
    {
        FlushCommands();
        _ctx.PlayerId = -1;
        foreach (var system in _systems)
        {
            using (Profiler.Measure("Sim.Advance/" + system.Name))
                system.Tick(_ctx, dt);
        }
        State.Tick++;
    }

    /// <summary>
    /// Runs a command immediately (host-authoritative). Used for player actions that need
    /// zero-latency feedback, like axe hits. In co-op, clients will predict and send instead.
    /// </summary>
    public void Execute(ISimCommand command, int playerId = LocalPlayerId)
    {
        _pending.Enqueue((command, playerId));
        FlushCommands();
    }

    /// <summary>
    /// Applies queued commands right now instead of on the next tick. For debug tools only
    /// (so chained console commands see each other's results); gameplay should just Submit.
    /// </summary>
    public void ApplyPendingCommands() => FlushCommands();

    private void FlushCommands()
    {
        while (_pending.Count > 0)
        {
            var (command, playerId) = _pending.Dequeue();
            _ctx.PlayerId = playerId;
            try { command.Execute(_ctx); }
            catch (Exception e) { Log.Error($"Sim command {command.GetType().Name} failed: {e.Message}"); }
        }
        _ctx.PlayerId = -1;
    }

    internal void Emit(SimEvent evt)
    {
        _events.Add(evt);
        Progression.OnEvent(_ctx, evt); // stats, challenges, XP (may emit more events)
        Orders.OnEvent(_ctx, evt);      // sold logs count towards taken orders
    }

    /// <summary>Moves all pending events into <paramref name="into"/> and clears the queue.</summary>
    public void DrainEvents(List<SimEvent> into)
    {
        into.AddRange(_events);
        _events.Clear();
    }

    /// <summary>Replaces the whole world state (used by loading and, later, co-op joins).</summary>
    public void LoadState(GameState state)
    {
        State = state;
        _pending.Clear();
        _accumulator = 0;
        Emit(new StateLoaded());
    }
}
