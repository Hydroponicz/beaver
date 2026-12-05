using System;

namespace Beaver.Sim;

/// <summary>Helpers for changing money and resources. Always emit events.</summary>
public static class Economy
{
    public const string MoneyId = "money";

    public static void AddMoney(SimContext ctx, double amount, string reason)
    {
        var s = ctx.State;
        double previous = s.Money;
        s.Money = Math.Max(0, s.Money + amount);
        if (amount > 0) s.LifetimeEarnings += amount;
        ctx.Emit(new MoneyChanged(previous, s.Money, reason));
    }

    public static bool TrySpend(SimContext ctx, double amount, string reason)
    {
        if (amount < 0 || ctx.State.Money < amount) return false;
        double previous = ctx.State.Money;
        ctx.State.Money -= amount;
        ctx.Emit(new MoneyChanged(previous, ctx.State.Money, reason));
        return true;
    }

    public static void AddResource(SimContext ctx, string id, double amount, string reason)
    {
        double previous = ctx.State.GetResource(id);
        double next = Math.Max(0, previous + amount);
        ctx.State.Resources[id] = next;
        ctx.Emit(new ResourceChanged(id, previous, next, reason));
    }
}
