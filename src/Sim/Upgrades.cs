using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Beaver.Sim;

/// <summary>
/// One upgrade track, loaded from data/upgrades.json. Level 0 is what you start with;
/// <see cref="Values"/>[n] is the stat multiplier at level n and <see cref="Costs"/>[n] the price of going from n to n+1.
/// </summary>
public sealed class UpgradeDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Which stat it multiplies (e.g. "axe_power", "swing_speed", "rope_pull").</summary>
    public string Stat { get; set; } = "";
    /// <summary>How the value reads in the shop, e.g. "{0:0.##}× chop depth".</summary>
    public string Format { get; set; } = "×{0:0.##}";
    public List<double> Values { get; set; } = new() { 1 };
    public List<double> Costs { get; set; } = new();
    /// <summary>Shop order.</summary>
    public int Order { get; set; }
    /// <summary>"upgrade" (a multiplier, values start at 1) or "tool" (values [0, 1]: not owned / owned).</summary>
    public string Kind { get; set; } = "upgrade";
    /// <summary>Id of an upgrade/tool you must own first (e.g. chain upgrades need the chainsaw), or empty.</summary>
    public string Requires { get; set; } = "";
    /// <summary>Which shop sells it: "tools" (the Tool Shed) or "garage" (the garage office: vehicles and their upgrades).</summary>
    public string Shop { get; set; } = "tools";

    public bool IsTool => string.Equals(Kind, "tool", StringComparison.OrdinalIgnoreCase);

    public int MaxLevel => Math.Min(Costs.Count, Values.Count - 1);
    public double ValueAt(int level) => Values.Count == 0 ? 1 : Values[Math.Clamp(level, 0, Values.Count - 1)];
    /// <summary>Price of the next level, or null when maxed.</summary>
    public double? CostAt(int level) => level >= 0 && level < MaxLevel ? Costs[level] : null;
}

/// <summary>Upgrade definitions and helpers to read owned levels and stat multipliers from a <see cref="GameState"/>.</summary>
public static class UpgradeDb
{
    private static readonly Dictionary<string, UpgradeDef> ById = new(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<UpgradeDef> All => ById.Values.OrderBy(u => u.Order).ThenBy(u => u.Id);
    public static UpgradeDef? Get(string id) => ById.TryGetValue(id, out var u) ? u : null;
    public static void Register(UpgradeDef def) => ById[def.Id] = def;
    public static void Clear() => ById.Clear();

    private sealed class File { public List<UpgradeDef> Upgrades { get; set; } = new(); }

    /// <summary>Loads { "upgrades": [ ... ] }. Returns the count.</summary>
    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        foreach (var u in file.Upgrades) Register(u);
        return file.Upgrades.Count;
    }

    public static int Level(GameState state, string id) =>
        state.Upgrades.TryGetValue(id, out var l) ? l : 0;

    /// <summary>True when you own a tool (or have at least level 1 of an upgrade).</summary>
    public static bool Owns(GameState state, string id) => Level(state, id) > 0;

    /// <summary>False while the upgrade's requirement (e.g. the chainsaw) isn't owned yet.</summary>
    public static bool Unlocked(GameState state, UpgradeDef def) =>
        string.IsNullOrEmpty(def.Requires) || Owns(state, def.Requires);

    /// <summary>Product of every owned upgrade's multiplier for <paramref name="stat"/> (1 if none).</summary>
    public static double Stat(GameState state, string stat)
    {
        double v = 1;
        foreach (var u in ById.Values)
            if (string.Equals(u.Stat, stat, StringComparison.OrdinalIgnoreCase))
                v *= u.ValueAt(Level(state, u.Id));
        return v;
    }
}

/// <summary>Buy the next level of an upgrade (shared team wallet). Fails without money or when maxed.</summary>
public sealed record BuyUpgradeCommand(string UpgradeId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var def = UpgradeDb.Get(UpgradeId);
        if (def == null) { ctx.Emit(new UpgradeRefused(UpgradeId, "unknown upgrade")); return; }
        int level = UpgradeDb.Level(ctx.State, def.Id);
        if (!UpgradeDb.Unlocked(ctx.State, def))
        {
            ctx.Emit(new UpgradeRefused(def.Id, $"needs the {UpgradeDb.Get(def.Requires)?.Name ?? def.Requires} first"));
            return;
        }
        if (def.CostAt(level) is not double cost) { ctx.Emit(new UpgradeRefused(def.Id, def.IsTool ? "already owned" : "already maxed")); return; }
        if (!Economy.TrySpend(ctx, cost, $"upgrade:{def.Id}")) { ctx.Emit(new UpgradeRefused(def.Id, "not enough money")); return; }
        ctx.State.Upgrades[def.Id] = level + 1;
        ctx.Emit(new UpgradeChanged(def.Id, level, level + 1, ctx.PlayerId));
    }
}

/// <summary>Set an upgrade level directly (debug, no cost).</summary>
public sealed record SetUpgradeCommand(string UpgradeId, int Level) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var def = UpgradeDb.Get(UpgradeId);
        if (def == null) return;
        int previous = UpgradeDb.Level(ctx.State, def.Id);
        int next = Math.Clamp(Level, 0, def.MaxLevel);
        if (next == 0) ctx.State.Upgrades.Remove(def.Id); else ctx.State.Upgrades[def.Id] = next;
        ctx.Emit(new UpgradeChanged(def.Id, previous, next, ctx.PlayerId));
    }
}

public sealed record UpgradeChanged(string UpgradeId, int Previous, int Level, int PlayerId) : SimEvent;
public sealed record UpgradeRefused(string UpgradeId, string Reason) : SimEvent;
