using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Xunit;

namespace Beaver.Tests;

/// <summary>Skill tree: points from levels, requirements, effects, reset. Uses the real data/skills.json.</summary>
[Collection("ChallengeDb")]
public class SkillTests
{
    public SkillTests()
    {
        ChallengeDb.Clear();
        ChallengeDb.LevelBase = 100;
        ChallengeDb.LevelStep = 50;
        SkillDb.Clear();
        SkillDb.LoadJson(File.ReadAllText(FindData("skills.json")));
        UpgradeDb.Clear();
        UpgradeDb.LoadJson(File.ReadAllText(FindData("upgrades.json")));
        OrderDb.Clear();
        OrderDb.LoadJson(File.ReadAllText(FindData("orders.json")));
    }

    private static string FindData(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", name))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new FileNotFoundException(name), "data", name);
    }

    private static List<SimEvent> Run(Simulation sim, ISimCommand cmd)
    {
        sim.Execute(cmd);
        var list = new List<SimEvent>();
        sim.DrainEvents(list);
        return list;
    }

    /// <summary>A sim at the given level (XP set directly).</summary>
    private static Simulation AtLevel(int level)
    {
        var sim = new Simulation();
        double xp = 0;
        for (int l = 1; l < level; l++) xp += ChallengeDb.XpToNext(l);
        sim.State.Xp = xp;
        return sim;
    }

    [Fact]
    public void Data_Is_Well_Formed()
    {
        Assert.NotEmpty(SkillDb.All);
        var branches = SkillDb.Branches.Select(b => b.Id).ToHashSet();
        foreach (var s in SkillDb.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Name), s.Id);
            Assert.False(string.IsNullOrWhiteSpace(s.Description), s.Id);
            Assert.Contains(s.Branch, branches);
            Assert.True(s.Cost >= 1, s.Id);
            Assert.NotEmpty(s.Effects);
            foreach (var r in s.Requires)
            {
                var req = SkillDb.Get(r);
                Assert.NotNull(req);
                Assert.True(req!.Tier < s.Tier, $"{s.Id} sits below what it needs");
            }
            if (s.RequiresUpgrade.Length > 0) Assert.NotNull(UpgradeDb.Get(s.RequiresUpgrade));
        }
    }

    [Fact]
    public void Each_Level_After_The_First_Gives_A_Point()
    {
        Assert.Equal(0, SkillDb.PointsFree(AtLevel(1).State));
        Assert.Equal(1, SkillDb.PointsFree(AtLevel(2).State));
        Assert.Equal(4, SkillDb.PointsFree(AtLevel(5).State));
    }

    [Fact]
    public void Learning_Needs_Points_And_Requirements()
    {
        var sim = AtLevel(2);
        Assert.Contains(Run(sim, new LearnSkillCommand("fellers_eye")), e => e is SkillRefused);   // needs Clean Strokes
        Assert.Contains(Run(sim, new LearnSkillCommand("clean_strokes")), e => e is SkillLearned);
        Assert.Equal(0, SkillDb.PointsFree(sim.State));
        Assert.Contains(Run(sim, new LearnSkillCommand("steady_aim")), e => e is SkillRefused);    // out of points
        Assert.Contains(Run(sim, new LearnSkillCommand("clean_strokes")), e => e is SkillRefused); // already learned
    }

    [Fact]
    public void Chainsaw_Skills_Need_The_Chainsaw()
    {
        var sim = AtLevel(3);
        Assert.Contains(Run(sim, new LearnSkillCommand("long_bar")), e => e is SkillRefused);
        sim.State.Upgrades["chainsaw"] = 1;
        Assert.Contains(Run(sim, new LearnSkillCommand("long_bar")), e => e is SkillLearned);
    }

    [Fact]
    public void Effects_Multiply_And_Add()
    {
        var sim = AtLevel(10);
        Assert.Equal(1, SkillDb.Mult(sim.State, "log_price"));
        Assert.Equal(OrderDb.MaxTaken, Orders.MaxTaken(sim.State));
        foreach (var id in new[] { "foremans_favourite", "haggler", "third_hand" }) Run(sim, new LearnSkillCommand(id));
        Assert.Equal(1.1, SkillDb.Mult(sim.State, "log_price"), 6);
        Assert.Equal(OrderDb.MaxTaken + 1, Orders.MaxTaken(sim.State));
        Assert.Equal(Math.Round(40 * 1.25), Orders.BonusFor(sim.State, new Order { Bonus = 40 }));
    }

    [Fact]
    public void Reset_Costs_Money_And_Refunds_Points()
    {
        var sim = AtLevel(3);
        Run(sim, new LearnSkillCommand("strong_back"));
        Run(sim, new LearnSkillCommand("sure_footing"));
        Assert.Contains(Run(sim, new ResetSkillsCommand()), e => e is SkillRefused); // broke
        sim.State.Money = SkillDb.ResetCost + 5;
        Assert.Contains(Run(sim, new ResetSkillsCommand()), e => e is SkillsReset { Refunded: 2 });
        Assert.Empty(sim.State.Skills);
        Assert.Equal(5, sim.State.Money, 6);
        Assert.Equal(2, SkillDb.PointsFree(sim.State));
    }

    [Fact]
    public void Feller_s_Eye_Gives_Xp_For_Directed_Fells()
    {
        var sim = AtLevel(3);
        Run(sim, new LearnSkillCommand("clean_strokes"));
        Run(sim, new LearnSkillCommand("fellers_eye"));
        double before = sim.State.Xp;
        sim.Execute(new Raise(new TreeFelled(1, 0, 0, true, Simulation.LocalPlayerId)));
        Assert.Equal(before + 15, sim.State.Xp, 6);
    }

    private sealed record Raise(SimEvent Evt) : ISimCommand
    {
        public void Execute(SimContext ctx) => ctx.Emit(Evt);
    }
}
