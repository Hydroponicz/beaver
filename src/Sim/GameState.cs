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

    /// <summary>Seed of the generated map (0 = not chosen yet; picked when the world is first built).</summary>
    public int WorldSeed { get; set; }
    /// <summary>Edge length of the map (m). 0 = the current default (world.json).</summary>
    public float WorldSize { get; set; }

    /// <summary>Trees that exist as data: placed by hand, or generated trees someone has touched.</summary>
    public List<TreeData> Trees { get; set; } = new();
    /// <summary>Generated trees (by source id) that have been claimed into <see cref="Trees"/> or removed.</summary>
    public HashSet<int> ClaimedSources { get; set; } = new();
    public int NextTreeId { get; set; } = 1;

    /// <summary>Owned upgrade levels by upgrade id (missing = level 0). Shared by the whole team.</summary>
    public Dictionary<string, int> Upgrades { get; set; } = new();

    /// <summary>Last saved position of each player, by player id.</summary>
    public Dictionary<int, PlayerPose> Players { get; set; } = new();

    public double GetResource(string id) => Resources.TryGetValue(id, out var v) ? v : 0;
}
