namespace Beaver.Sim;

/// <summary>
/// A request to change the simulation. ALL state changes go through commands so that,
/// in co-op, clients can send them to the host and the host stays authoritative.
/// Commands must be small, plain data (they will be serialized over the network).
/// </summary>
public interface ISimCommand
{
    void Execute(SimContext ctx);
}

/// <summary>Context handed to commands and systems while they run.</summary>
public sealed class SimContext
{
    public Simulation Sim { get; }
    public GameState State => Sim.State;
    /// <summary>The generated map (terrain + forest) for the current state's seed.</summary>
    public Beaver.Sim.World.WorldMap World => Sim.World;
    /// <summary>The player who issued the current command (-1 for systems/world).</summary>
    public int PlayerId { get; internal set; } = -1;

    internal SimContext(Simulation sim) { Sim = sim; }

    public void Emit(SimEvent evt) => Sim.Emit(evt);
}

/// <summary>A system that runs every simulation tick (production, wages, growth, ...).</summary>
public interface ISimSystem
{
    string Name { get; }
    void Tick(SimContext ctx, double dt);
}
