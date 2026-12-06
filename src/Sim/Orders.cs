using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Beaver.Sim.Trees;

namespace Beaver.Sim;

/// <summary>
/// One kind of order from data/orders.json, e.g. "Sawmill: 2–4 pine logs, 3.5–5 m or longer, limbed".
/// Ranges ([min, max]) are rolled when an order is put on the board. A missing range = no requirement.
/// </summary>
public sealed class OrderTemplate
{
    public string Id { get; set; } = "";
    /// <summary>Who wants it ("Sawmill", "Firewood yard").</summary>
    public string Client { get; set; } = "";
    /// <summary>Species id, or empty for any.</summary>
    public string Species { get; set; } = "";
    public int[] Count { get; set; } = { 2, 3 };
    /// <summary>Logs must be at least this long (m), rolled in steps of 0.5 m.</summary>
    public float[]? MinLength { get; set; }
    /// <summary>Logs must be at most this long (m), rolled in steps of 0.5 m.</summary>
    public float[]? MaxLength { get; set; }
    /// <summary>Logs must be at least this thick at the butt (m), rolled in steps of 5 cm.</summary>
    public float[]? MinDiameter { get; set; }
    public bool Limbed { get; set; }
    /// <summary>Bonus per log on top of the sale price, rolled and rounded to whole dollars.</summary>
    public double[] BonusPerLog { get; set; } = { 5, 10 };
    public double XpPerLog { get; set; } = 5;
    /// <summary>Only offered from this level on.</summary>
    public int MinLevel { get; set; } = 1;
    /// <summary>Only offered once this upgrade/tool is owned (e.g. "chainsaw" for lots of short logs). Empty = always.</summary>
    public string Requires { get; set; } = "";
    /// <summary>How often it's picked compared to the others.</summary>
    public double Weight { get; set; } = 1;
}

/// <summary>An order on the board (offered) or being worked on (taken). Saved with the world.</summary>
public sealed class Order
{
    public int Id { get; set; }
    public string Template { get; set; } = "";
    public string Client { get; set; } = "";
    public string Species { get; set; } = "";
    public int Count { get; set; }
    public int Delivered { get; set; }
    public float? MinLength { get; set; }
    public float? MaxLength { get; set; }
    public float? MinDiameter { get; set; }
    public bool Limbed { get; set; }
    /// <summary>Paid when the last log is delivered, on top of what the logs sell for.</summary>
    public double Bonus { get; set; }
    public double Xp { get; set; }
    public bool Taken { get; set; }

    public int Left => Math.Max(0, Count - Delivered);

    /// <summary>Does a sold/inspected log fit this order?</summary>
    public bool Accepts(string species, float length, float diameter, bool limbed)
    {
        if (Species.Length > 0 && !string.Equals(Species, species, StringComparison.OrdinalIgnoreCase)) return false;
        if (MinLength is float min && length < min - 0.001f) return false;
        if (MaxLength is float max && length > max + 0.001f) return false;
        if (MinDiameter is float d && diameter < d - 0.001f) return false;
        if (Limbed && !limbed) return false;
        return true;
    }

    /// <summary>"3 pine logs, 4 m or longer, limbed".</summary>
    public string Describe()
    {
        string species = Species.Length == 0 ? "" : (TreeSpeciesDb.Get(Species)?.Name ?? Species).ToLowerInvariant() + " ";
        var parts = new List<string> { $"{Count} {species}log{(Count == 1 ? "" : "s")}" };
        if (MinLength is float min && MaxLength is float max) parts.Add($"{M(min)}–{M(max)} m long");
        else if (MinLength is float min2) parts.Add($"{M(min2)} m or longer");
        else if (MaxLength is float max2) parts.Add($"{M(max2)} m or shorter");
        if (MinDiameter is float d) parts.Add($"at least {d * 100:0} cm thick");
        if (Limbed) parts.Add("limbed");
        return string.Join(", ", parts);
    }

    private static string M(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>Order templates and board settings (data/orders.json).</summary>
public static class OrderDb
{
    private static readonly Dictionary<string, OrderTemplate> ById = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Orders offered on the board at once (not counting taken ones).</summary>
    public static int Offers { get; set; } = 3;
    /// <summary>How many orders you can work on at once.</summary>
    public static int MaxTaken { get; set; } = 2;

    public static IEnumerable<OrderTemplate> All => ById.Values.OrderBy(t => t.Id);
    public static OrderTemplate? Get(string id) => ById.TryGetValue(id, out var t) ? t : null;
    public static void Register(OrderTemplate t) => ById[t.Id] = t;
    public static void Clear() => ById.Clear();

    private sealed class File
    {
        public int Offers { get; set; } = 3;
        public int MaxTaken { get; set; } = 2;
        public List<OrderTemplate> Orders { get; set; } = new();
    }

    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        Offers = Math.Max(1, file.Offers);
        MaxTaken = Math.Max(1, file.MaxTaken);
        foreach (var t in file.Orders) Register(t);
        return file.Orders.Count;
    }
}

public sealed record OrderTaken(int OrderId, int PlayerId) : SimEvent;
public sealed record OrderDropped(int OrderId, int PlayerId) : SimEvent;
/// <summary>A sold log counted towards a taken order (<paramref name="Delivered"/> of <paramref name="Count"/>).</summary>
public sealed record OrderProgress(int OrderId, int Delivered, int Count) : SimEvent;
public sealed record OrderCompleted(int OrderId, string Client, double Bonus, double Xp) : SimEvent;
public sealed record OrderRefused(string Reason) : SimEvent;
/// <summary>The board changed (new offers, removed ones). Presentation refreshes.</summary>
public sealed record OrdersChanged : SimEvent;

/// <summary>
/// The Foreman's Office order board. Offers are rolled from the templates (deterministically, from a
/// counter in the state, so co-op hosts and saves agree). You take up to <see cref="OrderDb.MaxTaken"/>;
/// every log sold at the yard that fits a taken order counts towards it (oldest order first), and the
/// last one pays the bonus and XP. Logs sell for their normal price either way.
/// </summary>
public static class Orders
{
    public static IEnumerable<Order> Offered(GameState state) => state.Orders.Where(o => !o.Taken);
    public static IEnumerable<Order> Taken(GameState state) => state.Orders.Where(o => o.Taken);

    /// <summary>The first taken order a log would count towards, if any.</summary>
    public static Order? TakenFor(GameState state, string species, float length, float diameter, bool limbed) =>
        Taken(state).OrderBy(o => o.Id).FirstOrDefault(o => o.Left > 0 && o.Accepts(species, length, diameter, limbed));

    /// <summary>Tops the board up to <see cref="OrderDb.Offers"/> offers. Emits <see cref="OrdersChanged"/> if it added any.</summary>
    public static void Refill(SimContext ctx)
    {
        var state = ctx.State;
        int level = Progression.Level(state);
        var pool = OrderDb.All.Where(t => t.MinLevel <= level && t.Weight > 0
                                          && (t.Requires.Length == 0 || UpgradeDb.Owns(state, t.Requires))).ToList();
        if (pool.Count == 0) return;
        bool added = false;
        while (Offered(state).Count() < OrderDb.Offers)
        {
            // Variety: prefer a kind nobody has on the board or in hand, then one not already offered.
            var onBoard = state.Orders.Select(o => o.Template).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var offered = Offered(state).Select(o => o.Template).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var choices = pool.Where(t => !onBoard.Contains(t.Id)).ToList();
            if (choices.Count == 0) choices = pool.Where(t => !offered.Contains(t.Id)).ToList();
            if (choices.Count == 0) choices = pool;
            state.Orders.Add(Roll(state, choices));
            added = true;
        }
        if (added) ctx.Emit(new OrdersChanged());
    }

    /// <summary>A new order from one of the templates.</summary>
    public static Order Roll(GameState state, IReadOnlyList<OrderTemplate> choices)
    {
        var rng = new Random(Mix(state.WorldSeed, state.OrderRolls));
        state.OrderRolls++;
        double total = choices.Sum(t => t.Weight);
        double pick = rng.NextDouble() * total;
        var template = choices[^1];
        foreach (var t in choices)
        {
            pick -= t.Weight;
            if (pick < 0) { template = t; break; }
        }

        int count = RollInt(rng, template.Count);
        var order = new Order
        {
            Id = state.NextOrderId++,
            Template = template.Id,
            Client = template.Client,
            Species = template.Species,
            Count = count,
            MinLength = RollStep(rng, template.MinLength, 0.5f),
            MaxLength = RollStep(rng, template.MaxLength, 0.5f),
            MinDiameter = RollStep(rng, template.MinDiameter, 0.05f),
            Limbed = template.Limbed,
            Xp = Math.Round(template.XpPerLog * count),
        };
        if (order.MinLength is float min && order.MaxLength is float max && max < min + 0.5f) order.MaxLength = min + 0.5f;
        double perLog = template.BonusPerLog.Length == 0 ? 0
            : template.BonusPerLog.Length == 1 ? template.BonusPerLog[0]
            : template.BonusPerLog[0] + rng.NextDouble() * (template.BonusPerLog[1] - template.BonusPerLog[0]);
        order.Bonus = Math.Round(perLog * count);
        return order;
    }

    /// <summary>Scrambles (seed, roll) so neighbouring rolls aren't alike (System.Random's first values follow close seeds).</summary>
    private static int Mix(int seed, int roll)
    {
        ulong z = unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + (ulong)(uint)roll * 0xBF58476D1CE4E5B9UL + 0x94D049BB133111EBUL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (int)(z & 0x7FFFFFFF);
    }

    private static int RollInt(Random rng, int[] range) => range.Length switch
    {
        0 => 1,
        1 => Math.Max(1, range[0]),
        _ => Math.Max(1, rng.Next(Math.Min(range[0], range[1]), Math.Max(range[0], range[1]) + 1)),
    };

    private static float? RollStep(Random rng, float[]? range, float step)
    {
        if (range == null || range.Length == 0) return null;
        if (range.Length == 1) return range[0];
        float lo = Math.Min(range[0], range[1]), hi = Math.Max(range[0], range[1]);
        int steps = (int)MathF.Round((hi - lo) / step);
        return lo + rng.Next(steps + 1) * step;
    }

    /// <summary>Called by the simulation for every event: sold logs count towards taken orders.</summary>
    public static void OnEvent(SimContext ctx, SimEvent evt)
    {
        if (evt is not LogSold sold || sold.Species.Length == 0) return;
        var order = TakenFor(ctx.State, sold.Species, sold.Length, sold.Diameter, sold.Limbed);
        if (order == null) return;
        order.Delivered++;
        ctx.Emit(new OrderProgress(order.Id, order.Delivered, order.Count));
        if (order.Left > 0) return;

        Complete(ctx, order);
    }

    /// <summary>The bonus an order pays with your skills (Foreman's Favourite).</summary>
    public static double BonusFor(GameState state, Order o) => Math.Round(o.Bonus * SkillDb.Mult(state, "order_bonus"));

    /// <summary>How many orders you can work on at once (Third Hand adds one).</summary>
    public static int MaxTaken(GameState state) => Math.Max(1, OrderDb.MaxTaken + (int)Math.Round(SkillDb.Add(state, "max_orders")));

    /// <summary>Pays an order out (bonus + XP), takes it off the board and puts a new offer up.</summary>
    public static void Complete(SimContext ctx, Order order)
    {
        double bonus = BonusFor(ctx.State, order);
        ctx.State.Orders.Remove(order);
        ctx.Emit(new OrderCompleted(order.Id, order.Client, bonus, order.Xp));
        if (bonus > 0) Economy.AddMoney(ctx, bonus, $"order:{order.Template}");
        Progression.AddXp(ctx, order.Xp, $"order:{order.Template}");
        Refill(ctx);
    }
}

/// <summary>Make sure the board has offers (when the office is opened, at load).</summary>
public sealed record RefillOrdersCommand : ISimCommand
{
    public void Execute(SimContext ctx) => Orders.Refill(ctx);
}

/// <summary>Take an offered order (up to <see cref="OrderDb.MaxTaken"/> at once).</summary>
public sealed record TakeOrderCommand(int OrderId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var state = ctx.State;
        var order = state.Orders.Find(o => o.Id == OrderId);
        if (order == null || order.Taken) { ctx.Emit(new OrderRefused("that order is gone")); return; }
        int max = Orders.MaxTaken(state);
        if (Orders.Taken(state).Count() >= max) { ctx.Emit(new OrderRefused($"you can only work on {max} orders at once")); return; }
        order.Taken = true;
        ctx.Emit(new OrderTaken(order.Id, ctx.PlayerId));
        Orders.Refill(ctx);
        ctx.Emit(new OrdersChanged());
    }
}

/// <summary>Give up a taken order (or remove an offer). Logs already delivered stay sold; a new offer takes its place.</summary>
public sealed record DropOrderCommand(int OrderId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var order = ctx.State.Orders.Find(o => o.Id == OrderId);
        if (order == null) return;
        ctx.State.Orders.Remove(order);
        ctx.Emit(new OrderDropped(order.Id, ctx.PlayerId));
        Orders.Refill(ctx);
        ctx.Emit(new OrdersChanged());
    }
}

/// <summary>Debug: replace every offer (taken orders stay).</summary>
public sealed record RerollOrdersCommand : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        ctx.State.Orders.RemoveAll(o => !o.Taken);
        Orders.Refill(ctx);
        ctx.Emit(new OrdersChanged());
    }
}

/// <summary>Debug: finish a taken order now (first taken if no id), with its rewards.</summary>
public sealed record CompleteOrderCommand(int OrderId = -1) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var order = OrderId < 0 ? Orders.Taken(ctx.State).OrderBy(o => o.Id).FirstOrDefault() : ctx.State.Orders.Find(o => o.Id == OrderId);
        if (order == null) return;
        Orders.Complete(ctx, order);
    }
}
