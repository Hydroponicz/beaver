using System.Collections.Generic;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.UI;
using Godot;

namespace Beaver.Workers;

/// <summary>
/// Shows the crew: one <see cref="WorkerView"/> per hired woodcutter (kept in step with the sim every frame),
/// axe swings on their hits, and notices for hiring, paydays and unpaid workers. Also the worker.* console commands.
/// </summary>
public partial class WorkerManager : Node3D
{
    public static WorkerManager? Instance { get; private set; }
    public static readonly Color Accent = new("D9774A");

    private readonly Dictionary<int, WorkerView> _views = new();

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        var events = Game.Instance.Events;
        events.Subscribe<TreeHit>(OnHit);
        events.Subscribe<BranchCut>(OnBranchCut);
        events.Subscribe<WorkerHired>(OnHired);
        events.Subscribe<WorkerFired>(OnFired);
        events.Subscribe<WagesPaid>(OnWages);
        events.Subscribe<WorkerBackToWork>(OnBack);
    }

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<TreeHit>(OnHit);
        events.Unsubscribe<BranchCut>(OnBranchCut);
        events.Unsubscribe<WorkerHired>(OnHired);
        events.Unsubscribe<WorkerFired>(OnFired);
        events.Unsubscribe<WagesPaid>(OnWages);
        events.Unsubscribe<WorkerBackToWork>(OnBack);
    }

    public override void _Process(double delta)
    {
        var state = Game.Instance.Sim.State;
        if (state.Workers.Count == 0 && _views.Count == 0) return;
        using var _ = Profiler.Measure("Workers.Views");

        foreach (var id in _views.Keys.Where(id => state.Workers.All(w => w.Id != id)).ToList())
        {
            _views[id].QueueFree();
            _views.Remove(id);
        }
        var cam = GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
        foreach (var w in state.Workers)
        {
            if (!_views.TryGetValue(w.Id, out var view))
            {
                view = new WorkerView();
                AddChild(view);
                view.Init(w);
                _views[w.Id] = view;
            }
            view.UpdateFrom(w, state, cam, delta);
        }
    }

    public WorkerView? ViewOf(int workerId) => _views.GetValueOrDefault(workerId);

    private void OnHit(TreeHit e) { if (WorkerDb.IsWorker(e.PlayerId)) ViewOf(WorkerDb.WorkerIdOf(e.PlayerId))?.Swing(); }

    private void OnBranchCut(BranchCut e)
    {
        if (!WorkerDb.IsWorker(e.PlayerId)) return;
        var view = ViewOf(WorkerDb.WorkerIdOf(e.PlayerId));
        if (view == null) return;
        view.Swing();
        Fx.FxManager.Instance?.ChopSound(view.GlobalPosition + Vector3.Up, HitQuality.Normal);
    }

    private static string NameOf(int id) => WorkerDb.Get(Game.Instance.Sim.State, id)?.Name ?? "A woodcutter";

    private void OnHired(WorkerHired e)
    {
        Hints.Instance?.Complete("crew_hired");
        Toasts.Show($"{NameOf(e.WorkerId)} joined your crew",
            $"They fell and limb trees near the log yard. Wages {NumberFormat.Money(WorkerDb.Settings.WagePerDay)} a day.", Accent);
    }

    private void OnFired(WorkerFired e) => Toasts.Show($"{e.Name} left your crew", "Hire someone new at the Foreman's Office.", UiStyle.Dim);

    private void OnWages(WagesPaid e)
    {
        if (e.Paid > 0)
            Toasts.Show($"Day {e.Day}: payday", $"Paid {NumberFormat.Money(e.Total)} in wages ({e.Paid} woodcutter{(e.Paid == 1 ? "" : "s")}).", Accent, key: "wages");
        if (e.Unpaid > 0)
            Toasts.Show("Not enough money for wages", $"{e.Unpaid} woodcutter{(e.Unpaid == 1 ? " stopped" : "s stopped")} working. They start again once you have the money.", UiStyle.Bad, key: "unpaid");
    }

    private void OnBack(WorkerBackToWork e) =>
        Toasts.Show($"{NameOf(e.WorkerId)} is back to work", $"Paid {NumberFormat.Money(e.Wage)} in owed wages.", Accent);

    // ------------------------------------------------------------------ console

    private static void Run(ISimCommand cmd)
    {
        Game.Instance.Sim.Execute(cmd);
        Game.Instance.PumpSimEvents();
    }

    [ConCommand("worker.list", "Your woodcutters: what they're doing, trees felled, logs hauled, money earned")]
    private static string ListCmd()
    {
        var state = Game.Instance.Sim.State;
        var s = WorkerDb.Settings;
        var sb = new StringBuilder();
        sb.AppendLine($"Day {state.Day}, {DayClock.SecondsLeft(state):0}s to payday. Crew {state.Workers.Count}/{s.MaxWorkers}, wages {NumberFormat.Money(s.WagePerDay)}/day each. Hire now: {NumberFormat.Money(WorkerDb.HireCost(state))}{(WorkerDb.WhyNotHire(state) is { } why ? $" ({why})" : "")}");
        foreach (var w in state.Workers)
            sb.AppendLine($"  #{w.Id,-2} {w.Name,-8} {WorkerDb.Describe(state, w),-26} haul {(w.Haul ? "on " : "off")}  felled {w.TreesFelled}  hauled {w.LogsHauled}  earned {NumberFormat.Money(w.Earned)}  at ({w.X:0}, {w.Z:0})  tree {w.TreeId}");
        return sb.ToString().TrimEnd();
    }

    [ConCommand("worker.hire", "Hire a woodcutter (pays the rest of today's wage): worker.hire [count]")]
    private static string HireCmd(int count = 1)
    {
        string? why = null;
        void Refused(WorkerRefused e) => why = e.Reason;
        Game.Instance.Events.Subscribe<WorkerRefused>(Refused);
        for (int i = 0; i < count && why == null; i++) Run(new HireWorkerCommand());
        Game.Instance.Events.Unsubscribe<WorkerRefused>(Refused);
        return (why != null ? $"Can't hire: {why}.\n" : "") + ListCmd();
    }

    [ConCommand("worker.fire", "Let a woodcutter go: worker.fire <id> (see worker.list)")]
    private static string FireCmd(int id) { Run(new FireWorkerCommand(id)); return ListCmd(); }

    [ConCommand("worker.haul", "Should a woodcutter drag logs to the yard and sell them: worker.haul <id> <0|1> (id 0 = everyone)")]
    private static string HaulCmd(int id, bool on)
    {
        foreach (var w in Game.Instance.Sim.State.Workers.Where(w => id == 0 || w.Id == id).ToList())
            Run(new SetWorkerHaulCommand(w.Id, on));
        return ListCmd();
    }

    [ConCommand("worker.tp", "Teleport to a woodcutter: worker.tp [id] (default: the first)")]
    private static string TpCmd(int id = 0)
    {
        var state = Game.Instance.Sim.State;
        var w = id == 0 ? state.Workers.FirstOrDefault() : WorkerDb.Get(state, id);
        if (w == null) return "No such woodcutter.";
        var p = PlayerController.Local;
        if (p == null) return "No player.";
        var world = Game.Instance.Sim.World;
        float x = w.X - 4f, z = w.Z - 4f;
        p.GlobalPosition = new Vector3(x, world.Height(x, z) + 0.2f, z);
        p.Velocity = Vector3.Zero;
        Game.Instance.Console.Execute(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"lookat {w.X:0.##} {world.Height(w.X, w.Z) + 1f:0.##} {w.Z:0.##}"));
        return $"Teleported to {w.Name}.";
    }

    [ConCommand("day.skip", "Jump to the start of the next in-game day (payday)")]
    private static string SkipDayCmd() { Run(new SkipDayCommand()); return DayCmd(); }

    [ConCommand("day", "The in-game day and time to payday")]
    private static string DayCmd()
    {
        var state = Game.Instance.Sim.State;
        return $"Day {state.Day}, {DayClock.Fraction(state) * 100:0}% through ({DayClock.SecondsLeft(state):0}s to payday, days last {DayClock.Length:0}s)";
    }
}
