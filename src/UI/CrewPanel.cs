using System;
using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Sim;
using Godot;

namespace Beaver.UI;

/// <summary>
/// The bunkhouse's crew list (inside <see cref="CrewBoard"/>): hire woodcutters (up to the cap), see what each is doing,
/// switch hauling on/off per worker, and let them go (asks twice). Controller-first: every action is a button.
/// Rows are rebuilt only when the crew changes; their text refreshes a few times a second.
/// </summary>
public partial class CrewPanel : VBoxContainer
{
    private static readonly Color Gold = UiStyle.Gold, Dim = UiStyle.Dim, Bad = UiStyle.Bad, Good = UiStyle.Good;

    private Label _title = null!, _info = null!, _hireText = null!;
    private VBoxContainer _rows = null!;
    private Button _hire = null!;
    private readonly Dictionary<int, (Label Status, Label Stats, Button Haul, Button Fire)> _rowParts = new();
    private string _shape = "";
    private int _armedFire = -1;
    private double _armedUntil, _refresh;

    /// <summary>Shows a line in the board's status area.</summary>
    public Action<string, Color>? Status { get; set; }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 10);
        _title = UiStyle.Label("", 20, WorkerManagerAccent);
        AddChild(_title);
        _info = UiStyle.Label("", 16, Dim);
        AddChild(_info);
        _rows = new VBoxContainer();
        _rows.AddThemeConstantOverride("separation", 10);
        AddChild(_rows);
        AddChild(new HSeparator());

        var hireLine = new HBoxContainer();
        hireLine.AddThemeConstantOverride("separation", 16);
        _hireText = UiStyle.Label("", 17, new Color(1, 1, 1, 0.85f));
        _hireText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _hireText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hireLine.AddChild(_hireText);
        _hire = UiStyle.Button("Hire");
        _hire.CustomMinimumSize = new Vector2(200, 54);
        _hire.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _hire.SetMeta("key", "hire");
        _hire.Pressed += Hire;
        hireLine.AddChild(_hire);
        AddChild(hireLine);

        var events = Game.Instance.Events;
        events.Subscribe<WorkerRefused>(OnRefused);
        events.Subscribe<WorkerHired>(OnHired);
    }

    public override void _ExitTree()
    {
        var events = Game.Instance.Events;
        events.Unsubscribe<WorkerRefused>(OnRefused);
        events.Unsubscribe<WorkerHired>(OnHired);
    }

    private static Color WorkerManagerAccent => Beaver.Workers.WorkerManager.Accent;

    /// <summary>Called when the tab is shown.</summary>
    public void Opened()
    {
        _armedFire = -1;
        _shape = "";
        Refresh();
    }

    public void FocusBest() => (_rowParts.Values.Select(p => p.Haul).FirstOrDefault() is { } first && _hire.Disabled ? first : _hire).GrabFocus();

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        if (_armedFire >= 0 && Time.GetTicksMsec() / 1000.0 > _armedUntil) { _armedFire = -1; _shape = ""; }
        _refresh -= delta;
        if (_refresh > 0 && _shape == Shape()) return;
        _refresh = 0.25;
        Refresh();
    }

    /// <summary>Everything that needs the rows rebuilt (not just relabelled).</summary>
    private string Shape() => string.Join(",", Game.Instance.Sim.State.Workers.Select(w => w.Id)) + $"|{_armedFire}";

    private void Refresh()
    {
        var state = Game.Instance.Sim.State;
        var s = WorkerDb.Settings;
        if (_shape != Shape()) Rebuild();

        _title.Text = $"Your crew ({state.Workers.Count}/{s.MaxWorkers} woodcutters)";
        var left = TimeSpan.FromSeconds(DayClock.SecondsLeft(state));
        _info.Text = $"Day {state.Day}   ·   payday in {(int)left.TotalMinutes}:{left.Seconds:00}   ·   wages {NumberFormat.Money(s.WagePerDay)} per woodcutter each day";

        foreach (var w in state.Workers)
        {
            if (!_rowParts.TryGetValue(w.Id, out var parts)) continue;
            parts.Status.Text = WorkerDb.Describe(state, w);
            parts.Status.Modulate = w.Task == WorkerTask.Unpaid ? Bad : Colors.White;
            parts.Stats.Text = $"{w.TreesFelled} tree{(w.TreesFelled == 1 ? "" : "s")} felled   ·   {w.LogsHauled} log{(w.LogsHauled == 1 ? "" : "s")} hauled   ·   {NumberFormat.Money(w.Earned)} earned";
            parts.Haul.Text = w.Haul ? "Hauling to yard" : "Leaving logs";
            foreach (var key in new[] { "font_color", "font_focus_color", "font_hover_color" })
                parts.Haul.AddThemeColorOverride(key, w.Haul ? Good : Gold);
        }

        string? why = WorkerDb.WhyNotHire(state);
        double cost = WorkerDb.HireCost(state);
        bool full = state.Workers.Count >= s.MaxWorkers;
        _hire.Text = full ? "Crew full" : $"Hire ({NumberFormat.Money(cost)})";
        _hire.Disabled = why != null;
        foreach (var key in new[] { "font_color", "font_focus_color", "font_hover_color" })
            _hire.AddThemeColorOverride(key, why == null ? Gold : Dim);
        _hireText.Text = full
            ? $"Your crew is full ({s.MaxWorkers} woodcutters)."
            : $"Hire a woodcutter: fells and limbs trees near the log yard at about half your speed, then hauls the logs to the yard and sells them for you. " +
              $"Pay {NumberFormat.Money(cost)} now for the rest of today, then {NumberFormat.Money(s.WagePerDay)} a day." +
              (why != null && !full ? $"  ({Capitalize(why)}.)" : "");
    }

    private void Rebuild()
    {
        string? focusKey = GetViewport().GuiGetFocusOwner() is Button { } f && f.HasMeta("key") ? f.GetMeta("key").AsString() : null;
        foreach (var c in _rows.GetChildren()) { _rows.RemoveChild(c); c.QueueFree(); }
        _rowParts.Clear();
        var state = Game.Instance.Sim.State;
        if (state.Workers.Count == 0) _rows.AddChild(UiStyle.Label("Nobody yet. Hire your first woodcutter below.", 17, Dim));
        foreach (var w in state.Workers.OrderBy(w => w.Id))
        {
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 12);
            var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            info.AddThemeConstantOverride("separation", 2);
            info.AddChild(UiStyle.Label(w.Name, 21, Colors.White));
            var status = UiStyle.Label("", 17, Colors.White);
            info.AddChild(status);
            var stats = UiStyle.Label("", 16, Good);
            info.AddChild(stats);
            line.AddChild(info);

            int id = w.Id;
            var haul = UiStyle.Button("");
            haul.CustomMinimumSize = new Vector2(190, 54);
            haul.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            haul.SetMeta("key", $"haul:{id}");
            haul.Pressed += () => ToggleHaul(id);
            line.AddChild(haul);

            bool armed = _armedFire == id;
            var fire = UiStyle.Button(armed ? "Really let go?" : "Let go");
            fire.CustomMinimumSize = new Vector2(armed ? 170 : 120, 54);
            fire.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            fire.SetMeta("key", $"fire:{id}");
            fire.AddThemeColorOverride("font_color", armed ? Bad : Dim);
            fire.Pressed += () => Fire(id);
            line.AddChild(fire);

            _rows.AddChild(line);
            _rowParts[id] = (status, stats, haul, fire);
        }
        _shape = Shape();

        var buttons = _rowParts.Values.SelectMany(p => new[] { p.Haul, p.Fire }).Append(_hire).ToList();
        var again = focusKey == null ? null : buttons.FirstOrDefault(b => b.GetMeta("key").AsString() == focusKey && !b.Disabled);
        if (again != null) again.CallDeferred(Control.MethodName.GrabFocus);
        else if (IsVisibleInTree() && focusKey != null) CallDeferred(MethodName.FocusBest);
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private void Hire()
    {
        _armedFire = -1;
        Game.Instance.Sim.Execute(new HireWorkerCommand());
        Game.Instance.PumpSimEvents();
        Refresh();
    }

    private void ToggleHaul(int id)
    {
        var w = WorkerDb.Get(Game.Instance.Sim.State, id);
        if (w == null) return;
        Game.Instance.Sim.Execute(new SetWorkerHaulCommand(id, !w.Haul));
        Game.Instance.PumpSimEvents();
        Status?.Invoke(w.Haul ? $"{w.Name} will drag logs to the yard and sell them." : $"{w.Name} will leave limbed logs where they fall for you to haul.", Dim);
        Refresh();
    }

    private void Fire(int id)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (_armedFire != id || now > _armedUntil)
        {
            _armedFire = id;
            _armedUntil = now + 3.0;
            Refresh();
            return;
        }
        _armedFire = -1;
        Game.Instance.Sim.Execute(new FireWorkerCommand(id));
        Game.Instance.PumpSimEvents();
        Refresh();
        CallDeferred(MethodName.FocusBest);
    }

    private void OnRefused(WorkerRefused e) { if (IsVisibleInTree()) Status?.Invoke($"Can't hire: {e.Reason}.", Bad); }
    private void OnHired(WorkerHired e) { if (IsVisibleInTree()) Status?.Invoke("Hired! They head out from the office to the nearest trees.", Good); }
}
