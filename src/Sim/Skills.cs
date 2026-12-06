using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Beaver.Sim;

/// <summary>One effect of a skill: multiply a stat (<see cref="Mult"/>) and/or add to it (<see cref="Add"/>).</summary>
public sealed class SkillEffect
{
    public string Stat { get; set; } = "";
    public double Mult { get; set; } = 1;
    public double Add { get; set; }
}

/// <summary>One node of the skill tree (data/skills.json).</summary>
public sealed class SkillDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Column it sits in ("felling", "chainsaw", "hauling", "trade").</summary>
    public string Branch { get; set; } = "";
    /// <summary>Row within the branch, top (0) to bottom.</summary>
    public int Tier { get; set; }
    public int Cost { get; set; } = 1;
    /// <summary>Skills that must be learned first.</summary>
    public string[] Requires { get; set; } = Array.Empty<string>();
    /// <summary>An upgrade/tool that must be owned first (e.g. "chainsaw").</summary>
    public string RequiresUpgrade { get; set; } = "";
    public List<SkillEffect> Effects { get; set; } = new();
}

public sealed class SkillBranch
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "FFFFFF";
}

/// <summary>Skill tree definitions (data/skills.json) and the effects of learned skills.</summary>
public static class SkillDb
{
    private static readonly Dictionary<string, SkillDef> ById = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<SkillBranch> BranchList = new();

    /// <summary>Skill points per level gained (level 2 gives the first).</summary>
    public static int PointsPerLevel { get; set; } = 1;
    /// <summary>Price of unlearning every skill (points come back).</summary>
    public static double ResetCost { get; set; } = 100;

    public static IEnumerable<SkillDef> All => ById.Values.OrderBy(s => BranchIndex(s.Branch)).ThenBy(s => s.Tier).ThenBy(s => s.Id);
    public static IReadOnlyList<SkillBranch> Branches => BranchList;
    public static SkillDef? Get(string id) => ById.TryGetValue(id, out var s) ? s : null;
    public static void Register(SkillDef def) => ById[def.Id] = def;
    public static void Clear() { ById.Clear(); BranchList.Clear(); }

    private static int BranchIndex(string id)
    {
        int i = BranchList.FindIndex(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? int.MaxValue : i;
    }

    private sealed class File
    {
        public int PointsPerLevel { get; set; } = 1;
        public double ResetCost { get; set; } = 100;
        public List<SkillBranch> Branches { get; set; } = new();
        public List<SkillDef> Skills { get; set; } = new();
    }

    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        PointsPerLevel = Math.Max(0, file.PointsPerLevel);
        ResetCost = Math.Max(0, file.ResetCost);
        BranchList.Clear();
        BranchList.AddRange(file.Branches);
        foreach (var s in file.Skills) Register(s);
        return file.Skills.Count;
    }

    /// <summary>Product of every learned skill's multiplier for <paramref name="stat"/> (1 if none).</summary>
    public static double Mult(GameState state, string stat)
    {
        double m = 1;
        foreach (var id in state.Skills)
            if (Get(id) is { } s)
                foreach (var e in s.Effects)
                    if (string.Equals(e.Stat, stat, StringComparison.OrdinalIgnoreCase)) m *= e.Mult;
        return m;
    }

    /// <summary>Sum of every learned skill's additions to <paramref name="stat"/> (0 if none).</summary>
    public static double Add(GameState state, string stat)
    {
        double a = 0;
        foreach (var id in state.Skills)
            if (Get(id) is { } s)
                foreach (var e in s.Effects)
                    if (string.Equals(e.Stat, stat, StringComparison.OrdinalIgnoreCase)) a += e.Add;
        return a;
    }

    public static bool Has(GameState state, string id) => state.Skills.Contains(id);

    /// <summary>Points earned from levels (level 1 has none).</summary>
    public static int PointsEarned(GameState state) => Math.Max(0, Progression.Level(state) - 1) * PointsPerLevel;
    public static int PointsSpent(GameState state) => state.Skills.Sum(id => Get(id)?.Cost ?? 0);
    public static int PointsFree(GameState state) => Math.Max(0, PointsEarned(state) - PointsSpent(state));

    /// <summary>Why a skill can't be learned right now, or null if it can.</summary>
    public static string? WhyNot(GameState state, SkillDef s)
    {
        if (Has(state, s.Id)) return "already learned";
        foreach (var r in s.Requires)
            if (!Has(state, r)) return $"needs {Get(r)?.Name ?? r} first";
        if (s.RequiresUpgrade.Length > 0 && !UpgradeDb.Owns(state, s.RequiresUpgrade))
            return $"needs the {UpgradeDb.Get(s.RequiresUpgrade)?.Name ?? s.RequiresUpgrade}";
        if (PointsFree(state) < s.Cost) return s.Cost == 1 ? "needs a skill point (level up)" : $"needs {s.Cost} skill points";
        return null;
    }
}

public sealed record SkillLearned(string SkillId, int PlayerId) : SimEvent;
public sealed record SkillRefused(string SkillId, string Reason) : SimEvent;
public sealed record SkillsReset(int Refunded) : SimEvent;

/// <summary>Learn a skill with skill points (team-wide, like upgrades).</summary>
public sealed record LearnSkillCommand(string SkillId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var s = SkillDb.Get(SkillId);
        if (s == null) { ctx.Emit(new SkillRefused(SkillId, "unknown skill")); return; }
        if (SkillDb.WhyNot(ctx.State, s) is { } why) { ctx.Emit(new SkillRefused(s.Id, why)); return; }
        ctx.State.Skills.Add(s.Id);
        ctx.Emit(new SkillLearned(s.Id, ctx.PlayerId));
    }
}

/// <summary>Unlearn every skill for <see cref="SkillDb.ResetCost"/> (free with <paramref name="Free"/>, for debugging).</summary>
public sealed record ResetSkillsCommand(bool Free = false) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var state = ctx.State;
        if (state.Skills.Count == 0) { ctx.Emit(new SkillRefused("", "no skills to reset")); return; }
        if (!Free && !Economy.TrySpend(ctx, SkillDb.ResetCost, "skills:reset")) { ctx.Emit(new SkillRefused("", "not enough money")); return; }
        int refunded = SkillDb.PointsSpent(state);
        state.Skills.Clear();
        ctx.Emit(new SkillsReset(refunded));
    }
}
