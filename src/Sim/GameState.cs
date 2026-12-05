using System.Collections.Generic;
using Beaver.Sim.Trees;

namespace Beaver.Sim;

/// <summary>
/// The complete, serializable state of a game world. Everything that must survive a
/// save/load or be synced to co-op clients lives here. Plain data only: no engine types,
/// no references to nodes.
/// </summary>
public sealed class GameState
{
    /// <summary>Number of simulation ticks run since the world was created.</summary>
    public long Tick { get; set; }

    public double Money { get; set; }

    /// <summary>Total money ever earned (used later for stats, achievements, prestige).</summary>
    public double LifetimeEarnings { get; set; }

    /// <summary>Stockpiled resources by id (e.g. "wood", "logs", "lumber").</summary>
    public Dictionary<string, double> Resources { get; set; } = new();

    public List<TreeData> Trees { get; set; } = new();
    public int NextTreeId { get; set; } = 1;

    public double GetResource(string id) => Resources.TryGetValue(id, out var v) ? v : 0;
}
