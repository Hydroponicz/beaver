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

    /// <summary>Lifetime team stats (trees felled, logs sold, ...), see <see cref="Stats"/>.</summary>
    public Dictionary<string, double> Stats { get; set; } = new();
    /// <summary>Challenges that have become active (baseline) or are done, by id.</summary>
    public Dictionary<string, ChallengeProgress> Challenges { get; set; } = new();
    /// <summary>Total experience earned by the team.</summary>
    public double Xp { get; set; }

    /// <summary>Foreman's Office orders: offered and taken.</summary>
    public List<Order> Orders { get; set; } = new();
    public int NextOrderId { get; set; } = 1;
    /// <summary>How many orders have been rolled (seeds the next roll, so it's deterministic).</summary>
    public int OrderRolls { get; set; }

    /// <summary>Learned skills (ids). Points come from levels, see <see cref="SkillDb"/>.</summary>
    public HashSet<string> Skills { get; set; } = new();

    /// <summary>In-game day (starts at 1) and seconds into it. See <see cref="DayClock"/>.</summary>
    public int Day { get; set; } = 1;
    public double TimeOfDay { get; set; }

    /// <summary>Hired woodcutters (see <see cref="WorkerSystem"/>).</summary>
    public List<Worker> Workers { get; set; } = new();
    public int NextWorkerId { get; set; } = 1;

    /// <summary>Vehicles in the world (see <see cref="VehicleSystem"/>).</summary>
    public List<Vehicle> Vehicles { get; set; } = new();
    public int NextVehicleId { get; set; } = 1;

    public double GetStat(string id) => Stats.TryGetValue(id, out var v) ? v : 0;

    public double GetResource(string id) => Resources.TryGetValue(id, out var v) ? v : 0;
}
