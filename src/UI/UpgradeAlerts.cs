using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim;
using Beaver.World;
using Godot;

namespace Beaver.UI;

/// <summary>
/// When your money first reaches the price of an upgrade's next level, a notice slides in saying
/// what you can buy and where (the Tool Shed or the Garage). Once per upgrade level per session; skipped while
/// you're already at the shed.
/// </summary>
public partial class UpgradeAlerts : Node
{
    private static readonly CVar<bool> Enabled = new("ui.upgrade_alerts", true, "Notice when you can afford an upgrade", CVarFlags.Archive);
    private static readonly CVar<float> Stay = new CVar<float>("ui.upgrade_alert_time", 30f, "Seconds an upgrade notice stays before fading (real time)").WithRange(2f, 120f);

    private readonly HashSet<string> _told = new();

    public override void _Ready()
    {
        Game.Instance.Events.Subscribe<MoneyChanged>(OnMoneyChanged);
        Game.Instance.Events.Subscribe<StateLoaded>(OnStateLoaded);
        Game.Instance.Events.Subscribe<UpgradeChanged>(OnUpgradeChanged);
    }

    public override void _ExitTree()
    {
        Game.Instance.Events.Unsubscribe<MoneyChanged>(OnMoneyChanged);
        Game.Instance.Events.Unsubscribe<StateLoaded>(OnStateLoaded);
        Game.Instance.Events.Unsubscribe<UpgradeChanged>(OnUpgradeChanged);
    }

    /// <summary>You went shopping: the "you can afford" list is out of date, so it goes.</summary>
    private void OnUpgradeChanged(UpgradeChanged e)
    {
        if (e.Level > e.Previous) Toasts.Dismiss("upgrades");
    }

    private void OnStateLoaded(StateLoaded e) => _told.Clear();

    private void OnMoneyChanged(MoneyChanged e)
    {
        if (!Enabled.Value || e.Current <= e.Previous) return;
        var state = Game.Instance.Sim.State;
        var fresh = new List<(UpgradeDef Def, double Cost)>();
        foreach (var def in UpgradeDb.All)
        {
            if (!UpgradeDb.Unlocked(state, def)) continue; // upgrades for a tool you don't own yet
            int level = UpgradeDb.Level(state, def.Id);
            if (def.CostAt(level) is not double cost) continue;
            if (e.Previous >= cost || e.Current < cost) continue; // only when you cross the price
            if (_told.Add($"{def.Id}:{level}")) fresh.Add((def, cost));
        }
        if (fresh.Count == 0) return;
        bool atShed = ToolShed.Instance?.PlayerInRange == true || Garage.Instance?.PlayerInRange == true || ShopMenu.Instance?.IsOpen == true;
        if (atShed) return;
        // One upgrade notice at a time: a newer one replaces it.
        Toasts.Show(fresh.Count == 1 ? "Upgrade available!" : $"{fresh.Count} upgrades available!", Body(fresh), UiStyle.Gold, Stay.Value, key: "upgrades");
    }

    private static string Body(List<(UpgradeDef Def, double Cost)> list)
    {
        var names = list.Select(u => $"{u.Def.Name} ({NumberFormat.Money(u.Cost)})").ToList();
        string what = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        var shops = list.Select(u => u.Def.Shop.ToLowerInvariant()).Distinct().ToList();
        string where = shops.Count > 1 ? "the Tool Shed and the Garage"
            : shops[0] == "garage" ? "the Garage office past the Foreman's Office" : "the Tool Shed next to the log yard";
        return $"{what}: buy {(list.Count == 1 ? "it" : "them")} at {where}.";
    }

    [ConCommand("ui.upgrade_alerts_reset", "Forget which upgrade notices were shown this session")]
    private static string Reset()
    {
        foreach (var a in Game.Instance.GetTree().Root.FindChildren("*", nameof(UpgradeAlerts), true, false).OfType<UpgradeAlerts>())
            a._told.Clear();
        return "Upgrade notices will show again.";
    }
}
