using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Beaver.Sim.Trees;

namespace Beaver.Sim;

/// <summary>One challenge from data/challenges.json, e.g. "Fell 5 trees" (stat trees_felled, target 5).</summary>
public sealed class ChallengeDef
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Which lifetime stat it counts (see <see cref="Stats"/>).</summary>
    public string Stat { get; set; } = "";
    public double Target { get; set; } = 1;
    public double Xp { get; set; }
    public double Money { get; set; }
    /// <summary>Order in the list. Per stat, only the first unfinished challenge is active (a ladder).</summary>
    public int Order { get; set; }
}

/// <summary>Progress of a challenge that has become active.</summary>
public sealed class ChallengeProgress
{
    /// <summary>Value of the stat when the challenge became active (progress counts from here).</summary>
    public double Baseline { get; set; }
    public bool Done { get; set; }
}

/// <summary>Stat ids counted by <see cref="Progression"/>. Team-wide, like the wallet.</summary>
public static class Stats
{
    public const string TreesFelled = "trees_felled";
    public const string DirectedFells = "directed_fells";
    public const string BranchesCut = "branches_cut";
    public const string LogsLimbed = "logs_limbed";
    public const string LogsBucked = "logs_bucked";
    public const string LogsSold = "logs_sold";
    public const string MoneyEarned = "money_earned";
    public const string UpgradesBought = "upgrades_bought";
    public const string OrdersCompleted = "orders_completed";
}

/// <summary>Challenge definitions and the XP curve (data/challenges.json).</summary>
public static class ChallengeDb
{
    private static readonly Dictionary<string, ChallengeDef> ById = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many challenges are shown/active at once.</summary>
    public static int ActiveCount { get; set; } = 3;
    /// <summary>XP needed to go from level 1 to 2; each level after needs <see cref="LevelStep"/> more.</summary>
    public static double LevelBase { get; set; } = 100;
    public static double LevelStep { get; set; } = 50;

    public static IEnumerable<ChallengeDef> All => ById.Values.OrderBy(c => c.Order).ThenBy(c => c.Id);
    public static ChallengeDef? Get(string id) => ById.TryGetValue(id, out var c) ? c : null;
    public static void Register(ChallengeDef def) => ById[def.Id] = def;
    public static void Clear() => ById.Clear();

    private sealed class Levels { public double Base { get; set; } = 100; public double Step { get; set; } = 50; }
    private sealed class File
    {
        public int Active { get; set; } = 3;
        public Levels Levels { get; set; } = new();
        public List<ChallengeDef> Challenges { get; set; } = new();
    }

    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        ActiveCount = Math.Max(1, file.Active);
        LevelBase = Math.Max(1, file.Levels.Base);
        LevelStep = Math.Max(0, file.Levels.Step);
        foreach (var c in file.Challenges) Register(c);
        return file.Challenges.Count;
    }

    /// <summary>XP needed to go from <paramref name="level"/> to the next.</summary>
    public static double XpToNext(int level) => LevelBase + LevelStep * Math.Max(0, level - 1);

    /// <summary>Level (from 1) and XP into that level for a total amount of XP.</summary>
    public static (int Level, double Into, double Needed) LevelFor(double totalXp)
    {
        int level = 1;
        double left = Math.Max(0, totalXp);
        while (left >= XpToNext(level) && level < 1000) { left -= XpToNext(level); level++; }
        return (level, left, XpToNext(level));
    }
}

public sealed record ChallengeCompleted(string ChallengeId, double Xp, double Money) : SimEvent;
public sealed record XpGained(double Amount, double Total, string Reason) : SimEvent;
public sealed record LevelUp(int Level) : SimEvent;

/// <summary>
/// Turns gameplay events into lifetime stats, challenge progress, XP and levels. Runs inside the
/// simulation (as events are emitted), so co-op hosts and saves see the same thing. Challenges are
/// team-wide; anything the world itself does (branches snapping under a log) doesn't count as a cut.
/// </summary>
public static class Progression
{
    /// <summary>Challenges currently active: per stat the first unfinished one, then the first few by order.</summary>
    public static List<ChallengeDef> Active(GameState state)
    {
        var seenStats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ChallengeDef>();
        foreach (var c in ChallengeDb.All)
        {
            if (state.Challenges.TryGetValue(c.Id, out var p) && p.Done) continue;
            if (!seenStats.Add(c.Stat)) continue;
            list.Add(c);
            if (list.Count >= ChallengeDb.ActiveCount) break;
        }
        return list;
    }

    /// <summary>Progress towards a challenge (0 before it is active).</summary>
    public static double ProgressOf(GameState state, ChallengeDef c)
    {
        if (!state.Challenges.TryGetValue(c.Id, out var p)) return 0;
        if (p.Done) return c.Target;
        return Math.Clamp(state.GetStat(c.Stat) - p.Baseline, 0, c.Target);
    }

    public static int Level(GameState state) => ChallengeDb.LevelFor(state.Xp).Level;

    /// <summary>Called by the simulation for every event it emits.</summary>
    public static void OnEvent(SimContext ctx, SimEvent evt)
    {
        if (ByWorker(ctx.State, evt)) return; // your crew's work earns money, not your XP or challenges
        var (stat, amount) = StatFor(evt);
        if (stat == null) return;
        var state = ctx.State;
        Activate(state); // challenges active before this event start counting from here
        state.Stats[stat] = state.GetStat(stat) + amount;
        if (evt is TreeFelled { Directed: true })
        {
            state.Stats[Stats.DirectedFells] = state.GetStat(Stats.DirectedFells) + 1;
            AddXp(ctx, SkillDb.Add(state, "directed_xp"), "skill:directed_fell"); // Feller's Eye
        }
        if (evt is LogSold sold) state.Stats[Stats.MoneyEarned] = state.GetStat(Stats.MoneyEarned) + sold.Value;
        CheckCompleted(ctx);
        Activate(state); // newly unlocked challenges count from after this event
    }

    private static bool ByWorker(GameState state, SimEvent evt) => evt switch
    {
        TreeFelled e => WorkerDb.IsWorker(e.PlayerId),
        BranchCut e => WorkerDb.IsWorker(e.PlayerId),
        LogSplit e => WorkerDb.IsWorker(e.PlayerId),
        LogSold e => WorkerDb.IsWorker(e.PlayerId),
        // A branch snapping off by itself finishes the log of whoever felled it.
        PieceLimbed e => WorkerDb.IsWorker(e.PlayerId)
            || (e.PlayerId == Simulation.WorldPlayerId && state.Trees.Find(t => t.Id == e.TreeId)?.FelledBy is int by && WorkerDb.IsWorker(by)),
        _ => false,
    };

    private static (string? Stat, double Amount) StatFor(SimEvent evt) => evt switch
    {
        TreeFelled e when e.PlayerId != Simulation.WorldPlayerId => (Stats.TreesFelled, 1),
        BranchCut e when e.PlayerId != Simulation.WorldPlayerId => (Stats.BranchesCut, 1),
        PieceLimbed => (Stats.LogsLimbed, 1), // the last branch may have snapped off by itself: still your log
        LogSplit e when e.PlayerId != Simulation.WorldPlayerId => (Stats.LogsBucked, 1),
        LogSold e => (Stats.LogsSold, 1),
        OrderCompleted => (Stats.OrdersCompleted, 1),
        MoneyChanged e when e.Reason.StartsWith("upgrade:", StringComparison.Ordinal) => (Stats.UpgradesBought, 1),
        _ => (null, 0),
    };

    private static void Activate(GameState state)
    {
        foreach (var c in Active(state))
            if (!state.Challenges.ContainsKey(c.Id))
                state.Challenges[c.Id] = new ChallengeProgress { Baseline = state.GetStat(c.Stat) };
    }

    private static void CheckCompleted(SimContext ctx)
    {
        var state = ctx.State;
        foreach (var c in Active(state))
        {
            if (!state.Challenges.TryGetValue(c.Id, out var p) || p.Done) continue;
            if (state.GetStat(c.Stat) - p.Baseline < c.Target) continue;
            p.Done = true;
            ctx.Emit(new ChallengeCompleted(c.Id, c.Xp, c.Money));
            if (c.Money > 0) Economy.AddMoney(ctx, c.Money, $"challenge:{c.Id}");
            AddXp(ctx, c.Xp, $"challenge:{c.Id}");
        }
    }

    public static void AddXp(SimContext ctx, double amount, string reason)
    {
        if (amount <= 0) return;
        var state = ctx.State;
        int before = Level(state);
        state.Xp += amount;
        ctx.Emit(new XpGained(amount, state.Xp, reason));
        for (int l = before + 1; l <= Level(state); l++) ctx.Emit(new LevelUp(l));
    }
}

/// <summary>Debug: complete the first active challenge now (rewards included).</summary>
public sealed record CompleteChallengeCommand(string? ChallengeId = null) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var state = ctx.State;
        var c = ChallengeId == null ? Progression.Active(state).FirstOrDefault() : ChallengeDb.Get(ChallengeId);
        if (c == null) return;
        if (!state.Challenges.TryGetValue(c.Id, out var p)) state.Challenges[c.Id] = p = new ChallengeProgress();
        if (p.Done) return;
        p.Done = true;
        ctx.Emit(new ChallengeCompleted(c.Id, c.Xp, c.Money));
        if (c.Money > 0) Economy.AddMoney(ctx, c.Money, $"challenge:{c.Id}");
        Progression.AddXp(ctx, c.Xp, $"challenge:{c.Id}");
    }
}

/// <summary>Debug: add XP.</summary>
public sealed record GiveXpCommand(double Amount) : ISimCommand
{
    public void Execute(SimContext ctx) => Progression.AddXp(ctx, Amount, "debug");
}
