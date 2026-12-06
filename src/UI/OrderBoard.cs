using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Godot;

namespace Beaver.UI;

/// <summary>
/// The order board in the Foreman's Office. Top: the orders you're working on (progress, reward,
/// drop). Below: offers you can take. Deliver by selling fitting logs at the log yard.
/// Controller-first like the shop: focus starts on the first Take button, cancel/Interact closes.
/// Dropping asks twice (the first press turns the button into "Really drop?").
/// </summary>
public partial class OrderBoard : CanvasLayer
{
    public static OrderBoard? Instance { get; private set; }

    private static readonly Color Gold = UiStyle.Gold, Dim = UiStyle.Dim, Bad = UiStyle.Bad, Good = UiStyle.Good;
    public static readonly Color Accent = new("E8A15A");

    private Control _root = null!;
    private Label _status = null!;
    private Label _footer = null!;
    private Label _takenTitle = null!;
    private Button _close = null!;
    private VBoxContainer _taken = null!;
    private VBoxContainer _offers = null!;
    private Tween? _statusTween;
    private int _armedDrop = -1;
    private double _armedUntil;
    private bool _dirty;
    private VBoxContainer _ordersPage = null!;
    private CrewPanel _crew = null!;
    private Button _tabOrders = null!, _tabCrew = null!;
    private Label _hint = null!;
    private bool _crewTab;

    public bool IsOpen => _root.Visible;
    public ulong ClosedFrame { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<OrdersChanged>(OnOrdersChanged);
        events.Unsubscribe<OrderRefused>(OnRefused);
        events.Unsubscribe<OrderTaken>(OnTaken);
        events.Unsubscribe<OrderProgress>(OnProgress);
        Game.Instance.UnblockGameplayInput(this);
    }

    public override void _Ready()
    {
        Layer = 20;
        ProcessMode = ProcessModeEnum.Always;

        _root = new Control { Visible = false };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = UiStyle.Panel(720);
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        var header = new HBoxContainer();
        header.AddChild(UiStyle.Label("Foreman's Office", 30, Colors.White));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _hint = UiStyle.Label("", 16, Dim);
        _hint.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        header.AddChild(_hint);
        box.AddChild(header);

        // Tabs: Orders | Crew (also switched with the tool-switch button, Q / Triangle-Y).
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 8);
        _tabOrders = UiStyle.Button("Orders");
        _tabCrew = UiStyle.Button("Crew");
        foreach (var t in new[] { _tabOrders, _tabCrew }) { t.CustomMinimumSize = new Vector2(150, 42); tabs.AddChild(t); }
        _tabOrders.Pressed += () => ShowTab(false);
        _tabCrew.Pressed += () => ShowTab(true);
        box.AddChild(tabs);
        box.AddChild(new HSeparator());

        _ordersPage = new VBoxContainer();
        _ordersPage.AddThemeConstantOverride("separation", 12);
        box.AddChild(_ordersPage);
        _takenTitle = UiStyle.Label("", 20, Accent);
        _ordersPage.AddChild(_takenTitle);
        _taken = new VBoxContainer();
        _taken.AddThemeConstantOverride("separation", 10);
        _ordersPage.AddChild(_taken);
        _ordersPage.AddChild(new HSeparator());
        _ordersPage.AddChild(UiStyle.Label("On the board", 20, Accent));
        _offers = new VBoxContainer();
        _offers.AddThemeConstantOverride("separation", 10);
        _ordersPage.AddChild(_offers);

        _crew = new CrewPanel { Visible = false, Status = ShowStatus };
        box.AddChild(_crew);

        box.AddChild(new HSeparator());
        _status = UiStyle.Label(" ", 18, Dim);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_status);
        var bottom = new HBoxContainer();
        _footer = UiStyle.Label("", 16, Dim);
        bottom.AddChild(_footer);
        bottom.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _close = UiStyle.Button("Close");
        _close.Pressed += Close;
        bottom.AddChild(_close);
        box.AddChild(bottom);

        var events = Game.Instance.Events;
        events.Subscribe<OrdersChanged>(OnOrdersChanged);
        events.Subscribe<OrderRefused>(OnRefused);
        events.Subscribe<OrderTaken>(OnTaken);
        events.Subscribe<OrderProgress>(OnProgress);
    }

    /// <summary>Rebuild both lists. Keeps focus on the same button (by order id and action) when it still exists.</summary>
    private void Rebuild()
    {
        string? focusKey = GetViewport().GuiGetFocusOwner() is Button { } f && f.HasMeta("key") ? f.GetMeta("key").AsString() : null;
        foreach (var c in _taken.GetChildren()) { _taken.RemoveChild(c); c.QueueFree(); }
        foreach (var c in _offers.GetChildren()) { _offers.RemoveChild(c); c.QueueFree(); }

        var state = Game.Instance.Sim.State;
        var taken = Orders.Taken(state).OrderBy(o => o.Id).ToList();
        int maxTaken = Orders.MaxTaken(state);
        bool full = taken.Count >= maxTaken;
        _takenTitle.Text = $"Your orders ({taken.Count}/{maxTaken})";
        if (taken.Count == 0) _taken.AddChild(UiStyle.Label("None yet: take one from the board below.", 17, Dim));
        foreach (var o in taken)
        {
            bool armed = _armedDrop == o.Id;
            var button = UiStyle.Button(armed ? "Really drop?" : "Drop");
            button.AddThemeColorOverride("font_color", armed ? Bad : Dim);
            int id = o.Id;
            button.Pressed += () => Drop(id);
            _taken.AddChild(Row(o, $"{o.Delivered}/{o.Count} delivered", button, $"drop:{o.Id}"));
        }

        foreach (var o in Orders.Offered(state).OrderBy(o => o.Id))
        {
            var button = UiStyle.Button(full ? "Hands full" : "Take");
            button.Disabled = full;
            if (!full)
            {
                button.AddThemeColorOverride("font_color", Gold);
                button.AddThemeColorOverride("font_focus_color", Gold);
                button.AddThemeColorOverride("font_hover_color", Gold);
            }
            int id = o.Id;
            button.Pressed += () => Take(id);
            _offers.AddChild(Row(o, "", button, $"take:{o.Id}"));
        }
        UpdateFooter();

        var buttons = AllButtons();
        var again = focusKey == null ? null : buttons.FirstOrDefault(b => b.GetMeta("key").AsString() == focusKey && !b.Disabled);
        if (again != null) again.GrabFocus();
        else if (IsOpen && GetViewport().GuiGetFocusOwner() is not Button { Disabled: false, Visible: true }) FocusBest();
    }

    private static Control Row(Order o, string progress, Button button, string key)
    {
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 16);
        var info = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        info.AddThemeConstantOverride("separation", 2);
        info.AddChild(UiStyle.Label(o.Client, 21, Colors.White));
        var what = UiStyle.Label(Capitalize(o.Describe()), 17, new Color(1, 1, 1, 0.85f));
        what.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        info.AddChild(what);
        string reward = $"+{NumberFormat.Money(Orders.BonusFor(Game.Instance.Sim.State, o))} bonus   +{o.Xp:0} XP";
        info.AddChild(UiStyle.Label(progress.Length > 0 ? $"{progress}      {reward}" : reward, 17, Good));
        line.AddChild(info);
        button.CustomMinimumSize = new Vector2(170, 54);
        button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        button.SetMeta("key", key);
        line.AddChild(button);
        return line;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private List<Button> AllButtons() =>
        _taken.GetChildren().Concat(_offers.GetChildren())
            .SelectMany(c => c is HBoxContainer h ? h.GetChildren().OfType<Button>() : Enumerable.Empty<Button>())
            .Where(b => !b.IsQueuedForDeletion()).ToList();

    private void FocusBest()
    {
        if (_crewTab) { _crew.FocusBest(); return; }
        var buttons = AllButtons();
        var take = buttons.FirstOrDefault(b => !b.Disabled && b.GetMeta("key").AsString().StartsWith("take:"));
        (take ?? buttons.FirstOrDefault(b => !b.Disabled) ?? _close).GrabFocus();
    }

    private void Take(int id)
    {
        _armedDrop = -1;
        Game.Instance.Sim.Execute(new TakeOrderCommand(id));
        Game.Instance.PumpSimEvents();
    }

    private void Drop(int id)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (_armedDrop != id || now > _armedUntil)
        {
            _armedDrop = id;
            _armedUntil = now + 3.0;
            Rebuild();
            return;
        }
        _armedDrop = -1;
        Game.Instance.Sim.Execute(new DropOrderCommand(id));
        Game.Instance.PumpSimEvents();
        ShowStatus("Order dropped. A new one went up on the board.", Dim);
    }

    private void OnOrdersChanged(OrdersChanged e) { if (IsOpen) _dirty = true; }
    private void OnProgress(OrderProgress e) { if (IsOpen) _dirty = true; }

    private void OnTaken(OrderTaken e)
    {
        if (!IsOpen) return;
        ShowStatus("Order taken! Sell fitting logs at the log yard to fill it.", Good);
        var p = PlayerController.Local;
        if (p != null) FxManager.Instance?.Play(SynthSounds.Cash, p.GlobalPosition, -8f, 0.8f);
        Rumble.Play(0.2f, 0.1f, 0.1f);
        _dirty = true;
    }

    private void OnRefused(OrderRefused e)
    {
        if (!IsOpen) return;
        ShowStatus($"Can't take that: {e.Reason}.", Bad);
        Rumble.Play(0.15f, 0f, 0.08f);
    }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.Modulate = color;
        _statusTween?.Kill();
        _statusTween = CreateTween();
        _statusTween.TweenInterval(2.5f);
        _statusTween.TweenProperty(_status, "modulate:a", 0f, 0.6f);
    }

    private void UpdateFooter() =>
        _footer.Text = $"[{InputPrompts.For("ui_accept")}] {(_crewTab ? "Select" : "Take / drop")}    [{InputPrompts.For(Actions.SwitchTool)}] {(_crewTab ? "Orders" : "Crew")}    [{InputPrompts.For("ui_cancel")}] Close";

    /// <summary>Switch between the order board and the crew.</summary>
    private void ShowTab(bool crew)
    {
        _crewTab = crew;
        _ordersPage.Visible = !crew;
        _crew.Visible = crew;
        _hint.Text = crew ? "Woodcutters work while you do" : "Sell fitting logs at the log yard";
        foreach (var (tab, on) in new[] { (_tabOrders, !crew), (_tabCrew, crew) })
            foreach (var key in new[] { "font_color", "font_focus_color", "font_hover_color" })
                tab.AddThemeColorOverride(key, on ? Accent : Dim);
        if (crew) _crew.Opened();
        else _dirty = true;
        UpdateFooter();
        CallDeferred(MethodName.FocusBest);
    }

    public static void Open() => Open(false);

    public static void Open(bool crew)
    {
        var b = Instance;
        if (b == null) return;
        if (b.IsOpen) { b.ShowTab(crew); return; }
        Game.Instance.Sim.Execute(new RefillOrdersCommand());
        Game.Instance.PumpSimEvents();
        b._armedDrop = -1;
        b._root.Visible = true;
        b._status.Text = " ";
        Game.Instance.BlockGameplayInput(b);
        b.Rebuild();
        b.ShowTab(crew);
        Hints.Instance?.Complete("orders_opened");
    }

    public void Close()
    {
        if (!IsOpen) return;
        _root.Visible = false;
        ClosedFrame = Engine.GetProcessFrames();
        GetViewport().GuiReleaseFocus();
        Game.Instance.UnblockGameplayInput(this);
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        if (_armedDrop >= 0 && Time.GetTicksMsec() / 1000.0 > _armedUntil) { _armedDrop = -1; _dirty = true; }
        if (_dirty) { _dirty = false; Rebuild(); }
        UpdateFooter();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsOpen) return;
        if (e.IsActionPressed("ui_cancel") || e.IsActionPressed(Actions.Interact) || e.IsActionPressed(Actions.Pause))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
        else if (e is not InputEventMouseButton && e.IsActionPressed(Actions.SwitchTool) && !e.IsEcho())
        {
            ShowTab(!_crewTab);
            GetViewport().SetInputAsHandled();
        }
    }

    // ------------------------------------------------------------------ console

    [ConCommand("orders.open", "Open the Foreman's Office order board (anywhere)")]
    private static string OpenCmd() { Open(); return Instance == null ? "No order board." : "Order board open."; }

    [ConCommand("crew.open", "Open the Foreman's Office on the Crew tab (anywhere)")]
    private static string CrewOpenCmd() { Open(true); return Instance == null ? "No order board." : "Crew tab open."; }

    [ConCommand("orders.close", "Close the order board")]
    private static string CloseCmd()
    {
        if (Instance?.IsOpen != true) return "The board wasn't open.";
        Instance.Close();
        return "Board closed.";
    }

    [ConCommand("orders.list", "Orders you're working on and the ones on the board")]
    private static string ListCmd()
    {
        var state = Game.Instance.Sim.State;
        if (state.Orders.Count == 0) return "No orders yet (orders.open or orders.reroll fills the board).";
        return string.Join("\n", state.Orders.OrderBy(o => !o.Taken).ThenBy(o => o.Id).Select(o =>
            $"  #{o.Id,-3} {(o.Taken ? $"TAKEN {o.Delivered}/{o.Count}" : "offer"),-11} {o.Client,-16} {o.Describe()}  +{NumberFormat.Money(Orders.BonusFor(state, o))} +{o.Xp:0} XP  [{o.Template}]"));
    }

    [ConCommand("orders.take", "Take an order: orders.take <id> (see orders.list)")]
    private static string TakeCmd(int id)
    {
        Game.Instance.Sim.Execute(new TakeOrderCommand(id));
        Game.Instance.PumpSimEvents();
        return ListCmd();
    }

    [ConCommand("orders.drop", "Drop an order: orders.drop <id>")]
    private static string DropCmd(int id)
    {
        Game.Instance.Sim.Execute(new DropOrderCommand(id));
        Game.Instance.PumpSimEvents();
        return ListCmd();
    }

    [ConCommand("orders.reroll", "Replace every offer on the board (taken orders stay)")]
    private static string RerollCmd()
    {
        Game.Instance.Sim.Execute(new RerollOrdersCommand());
        Game.Instance.PumpSimEvents();
        return ListCmd();
    }

    [ConCommand("orders.complete", "Finish a taken order now, with rewards: orders.complete [id] (default: oldest)")]
    private static string CompleteCmd(int id = -1)
    {
        Game.Instance.Sim.Execute(new CompleteOrderCommand(id));
        Game.Instance.PumpSimEvents();
        return ListCmd();
    }
}
