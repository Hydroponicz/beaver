namespace Beaver.Sim;

/// <summary>Adds (or removes, if negative) money or a resource. Used by debug tools and rewards.</summary>
public sealed record GiveCommand(string ResourceId, double Amount, string Reason = "give") : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        if (ResourceId == Economy.MoneyId) Economy.AddMoney(ctx, Amount, Reason);
        else Economy.AddResource(ctx, ResourceId, Amount, Reason);
    }
}

/// <summary>Sets money or a resource to an exact value. Debug only.</summary>
public sealed record SetResourceCommand(string ResourceId, double Value) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        if (ResourceId == Economy.MoneyId)
        {
            double previous = ctx.State.Money;
            ctx.State.Money = System.Math.Max(0, Value);
            ctx.Emit(new MoneyChanged(previous, ctx.State.Money, "set"));
        }
        else
        {
            double previous = ctx.State.GetResource(ResourceId);
            ctx.State.Resources[ResourceId] = System.Math.Max(0, Value);
            ctx.Emit(new ResourceChanged(ResourceId, previous, ctx.State.Resources[ResourceId], "set"));
        }
    }
}
