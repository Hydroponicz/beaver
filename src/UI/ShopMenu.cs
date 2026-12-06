using System.Collections.Generic;
using System.Globalization;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Tools;
using Godot;

namespace Beaver.UI;

/// <summary>
/// Upgrade shop opened at the tool shed. One row per upgrade track from data/upgrades.json:
/// name, what it does, level pips, current → next value, and a buy button.
/// Controller-first: focus starts on the first thing you can buy, D-pad/stick moves between
/// buttons, accept buys, cancel/Interact closes. Mouse works too.
/// </summary>
public partial class ShopMenu : CanvasLayer
{
    public static ShopMenu? Instance { get; private set; }

    private static readonly Color Gold = new("F2D16B");
    private static readonly Color Dim = new(1, 1, 1, 0.6f);
    private static readonly Color Bad = new("F0604D");
    private static readonly Color Good = new("9BD46A");

    private sealed class Row
    {
        public UpgradeDef Def = null!;
        public Label Value = null!;
        public HBoxContainer Pips = null!;
        public Button Buy = null!;
    }

    private Control _root = null!;
    private Label _money = null!;
    private Label _status = null!;
    private Label _footer = null!;
    private Button _close = null!;
    private VBoxContainer _rows = null!;
    private readonly List<Row> _rowList = new();
    private Tween? _statusTween;

    public bool IsOpen => _root.Visible;
    /// <summary>Process frame the shop was last closed on (so the Interact press that closed it doesn't reopen it).</summary>
    public ulong ClosedFrame { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        Game.Instance.Events.Unsubscribe<UpgradeChanged>(OnUpgradeChanged);
        Game.Instance.Events.Unsubscribe<UpgradeRefused>(OnUpgradeRefused);
        Game.Instance.Events.Unsubscribe<MoneyChanged>(OnMoneyChanged);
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

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(680, 0) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.08f, 0.07f, 0.94f),
            CornerRadiusTopLeft = 10, CornerRadiusTopRight = 10, CornerRadiusBottomLeft = 10, CornerRadiusBottomRight = 10,
            ContentMarginLeft = 26, ContentMarginRight = 26, ContentMarginTop = 20, ContentMarginBottom = 18,
            BorderColor = new Color("6B4F33"), BorderWidthTop = 2, BorderWidthBottom = 2, BorderWidthLeft = 2, BorderWidthRight = 2,
        });
        center.AddChild(panel);

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        var header = new HBoxContainer();
        header.AddChild(MakeLabel("Tool Shed", 30, Colors.White));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _money = MakeLabel("", 26, Gold);
        header.AddChild(_money);
        box.AddChild(header);
        box.AddChild(new HSeparator());

        _rows = new VBoxContainer();
        _rows.AddThemeConstantOverride("separation", 14);
        box.AddChild(_rows);

        box.AddChild(new HSeparator());
        _status = MakeLabel(" ", 18, Dim);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_status);

        var bottom = new HBoxContainer();
        _footer = MakeLabel("", 16, Dim);
        bottom.AddChild(_footer);
        bottom.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _close = MakeButton("Close");
        _close.Pressed += Close;
        bottom.AddChild(_close);
        box.AddChild(bottom);

        var events = Game.Instance.Events;
        events.Subscribe<UpgradeChanged>(OnUpgradeChanged);
        events.Subscribe<UpgradeRefused>(OnUpgradeRefused);
        events.Subscribe<MoneyChanged>(OnMoneyChanged);
    }

    private void BuildRows()
    {
        foreach (var child in _rows.GetChildren()) child.QueueFree();
        _rowList.Clear();
        foreach (var def in UpgradeDb.All)
        {
            var row = new Row { Def = def };
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 16);

            var info = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            info.AddThemeConstantOverride("separation", 3);
            var titleLine = new HBoxContainer();
            titleLine.AddThemeConstantOverride("separation", 12);
            titleLine.AddChild(MakeLabel(def.Name, 22, Colors.White));
            row.Pips = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            row.Pips.AddThemeConstantOverride("separation", 4);
            titleLine.AddChild(row.Pips);
            info.AddChild(titleLine);
            info.AddChild(MakeLabel(def.Description, 16, Dim));
            row.Value = MakeLabel("", 17, Good);
            info.AddChild(row.Value);
            line.AddChild(info);

            row.Buy = MakeButton("");
            row.Buy.CustomMinimumSize = new Vector2(170, 54);
            row.Buy.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            string id = def.Id;
            row.Buy.Pressed += () => Buy(id);
            line.AddChild(row.Buy);

            _rows.AddChild(line);
            _rowList.Add(row);
        }
    }

    private void Refresh()
    {
        var state = Game.Instance.Sim.State;
        _money.Text = NumberFormat.Money(state.Money);
        foreach (var row in _rowList)
        {
            var def = row.Def;
            int level = UpgradeDb.Level(state, def.Id);

            foreach (var pip in row.Pips.GetChildren()) pip.QueueFree();
            for (int i = 0; i < def.MaxLevel; i++)
                row.Pips.AddChild(new ColorRect { CustomMinimumSize = new Vector2(18, 8), Color = i < level ? Gold : new Color(1, 1, 1, 0.18f), MouseFilter = Control.MouseFilterEnum.Ignore });

            string now = Describe(def, level);
            if (def.CostAt(level) is double cost)
            {
                row.Value.Text = $"{now}   →   {Describe(def, level + 1)}";
                bool afford = state.Money >= cost;
                row.Buy.Text = $"Buy  {NumberFormat.Money(cost)}";
                row.Buy.Disabled = false;
                row.Buy.AddThemeColorOverride("font_color", afford ? Gold : Bad);
                row.Buy.AddThemeColorOverride("font_focus_color", afford ? Gold : Bad);
                row.Buy.AddThemeColorOverride("font_hover_color", afford ? Gold : Bad);
            }
            else
            {
                row.Value.Text = $"{now}   (max level)";
                row.Buy.Text = "Maxed";
                row.Buy.Disabled = true;
            }
        }
        UpdateFooter();
    }

    /// <summary>What a level gives, in words. The rope also shows how heavy a log it drags.</summary>
    private static string Describe(UpgradeDef def, int level)
    {
        double value = def.ValueAt(level);
        string text = string.Format(CultureInfo.InvariantCulture, def.Format, value);
        if (def.Stat == "rope_pull")
        {
            // Capacity scales with pull: swap the owned level's multiplier for this level's.
            double cap = LogDragger.Capacity / def.ValueAt(UpgradeDb.Level(Game.Instance.Sim.State, def.Id)) * value;
            text += $" (drags up to ~{cap / 1000.0:0.0} t)";
        }
        return text;
    }

    private void UpdateFooter() =>
        _footer.Text = $"[{InputPrompts.For("ui_accept")}] Buy    [{InputPrompts.For("ui_cancel")}] Close";

    private void Buy(string id)
    {
        Game.Instance.Sim.Execute(new BuyUpgradeCommand(id));
        Game.Instance.PumpSimEvents();
    }

    private void OnUpgradeChanged(UpgradeChanged e)
    {
        if (!IsOpen) return;
        Refresh();
        var def = UpgradeDb.Get(e.UpgradeId);
        if (e.Level > e.Previous && def != null)
        {
            ShowStatus($"{def.Name} upgraded to level {e.Level}!", Good);
            var p = PlayerController.Local;
            if (p != null) FxManager.Instance?.Play(SynthSounds.Cash, p.GlobalPosition, -4f, 1.15f);
            Rumble.Play(0.3f, 0.2f, 0.12f);
        }
        // Keep focus useful: if that track just maxed out, move to the next buyable button.
        if (GetViewport().GuiGetFocusOwner() is not Button { Disabled: false }) FocusBest();
    }

    private void OnUpgradeRefused(UpgradeRefused e)
    {
        if (!IsOpen) return;
        ShowStatus(e.Reason == "not enough money" ? "Not enough money yet. Sell more logs!" : $"Can't buy that: {e.Reason}.", Bad);
        Rumble.Play(0.15f, 0f, 0.08f);
    }

    private void OnMoneyChanged(MoneyChanged e) { if (IsOpen) Refresh(); }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.Modulate = color;
        _statusTween?.Kill();
        _statusTween = CreateTween();
        _statusTween.TweenInterval(2.5f);
        _statusTween.TweenProperty(_status, "modulate:a", 0f, 0.6f);
    }

    private void FocusBest()
    {
        var state = Game.Instance.Sim.State;
        Button? best = null;
        foreach (var row in _rowList)
        {
            if (row.Buy.Disabled) continue;
            best ??= row.Buy;
            if (row.Def.CostAt(UpgradeDb.Level(state, row.Def.Id)) is double c && state.Money >= c) { best = row.Buy; break; }
        }
        (best ?? _close).GrabFocus();
    }

    public static void Open()
    {
        var m = Instance;
        if (m == null || m.IsOpen) return;
        m.BuildRows();
        m._root.Visible = true;
        m._status.Text = " ";
        Game.Instance.BlockGameplayInput(m);
        m.Refresh();
        m.CallDeferred(MethodName.FocusBest); // rows are laid out next frame
        Hints.Instance?.Complete("shop_opened");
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
        if (IsOpen) UpdateFooter(); // prompts follow the active device
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsOpen) return;
        if (e.IsActionPressed("ui_cancel") || e.IsActionPressed(Actions.Interact) || e.IsActionPressed(Actions.Pause))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    private static Label MakeLabel(string text, int size, Color color)
    {
        var l = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeConstantOverride("outline_size", 4);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.6f));
        return l;
    }

    private static Button MakeButton(string text)
    {
        var b = new Button { Text = text, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(120, 44) };
        b.AddThemeFontSizeOverride("font_size", 20);
        var normal = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.08f), CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6 };
        var focus = new StyleBoxFlat
        {
            BgColor = new Color(1, 1, 1, 0.16f), CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6,
            BorderColor = Gold, BorderWidthTop = 3, BorderWidthBottom = 3, BorderWidthLeft = 3, BorderWidthRight = 3,
        };
        b.AddThemeStyleboxOverride("normal", normal);
        b.AddThemeStyleboxOverride("hover", focus);
        b.AddThemeStyleboxOverride("pressed", focus);
        b.AddThemeStyleboxOverride("focus", focus);
        b.AddThemeStyleboxOverride("disabled", new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.03f), CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6 });
        return b;
    }

    // ------------------------------------------------------------------ console

    [ConCommand("shop.open", "Open the upgrade shop (anywhere)")]
    private static string OpenCmd() { Open(); return Instance == null ? "No shop." : "Shop open."; }

    [ConCommand("shop.close", "Close the upgrade shop")]
    private static string CloseCmd()
    {
        if (Instance?.IsOpen != true) return "The shop wasn't open.";
        Instance.Close();
        return "Shop closed.";
    }

    [ConCommand("upgrade.list", "List upgrades, owned levels and next prices")]
    private static string List()
    {
        var state = Game.Instance.Sim.State;
        var sb = new System.Text.StringBuilder();
        foreach (var u in UpgradeDb.All)
        {
            int l = UpgradeDb.Level(state, u.Id);
            sb.AppendLine($"  {u.Id,-11} {u.Name,-15} level {l}/{u.MaxLevel}  {Describe(u, l)}  next: {(u.CostAt(l) is double c ? NumberFormat.Money(c) : "maxed")}");
        }
        sb.Append($"  stats: axe power ×{AxeTool.PowerNow:0.##}, swing speed ×{AxeTool.SwingSpeed:0.##}, rope pull ×{LogDragger.PullMult:0.##} (drags ~{LogDragger.Capacity / 1000:0.0} t)");
        return sb.ToString();
    }

    [ConCommand("upgrade.buy", "Buy the next level of an upgrade (costs money): upgrade.buy <id>")]
    private static string BuyCmd(string id)
    {
        if (UpgradeDb.Get(id) == null) return $"Unknown upgrade '{id}'. See upgrade.list";
        Game.Instance.Sim.Execute(new BuyUpgradeCommand(id));
        int level = UpgradeDb.Level(Game.Instance.Sim.State, id);
        Game.Instance.PumpSimEvents();
        return $"{id}: level {level}, money {NumberFormat.Money(Game.Instance.Sim.State.Money)}";
    }

    [ConCommand("upgrade.set", "Set an upgrade level for free (debug): upgrade.set <id> <level>")]
    private static string SetCmd(string id, int level)
    {
        if (UpgradeDb.Get(id) == null) return $"Unknown upgrade '{id}'. See upgrade.list";
        Game.Instance.Sim.Execute(new SetUpgradeCommand(id, level));
        Game.Instance.PumpSimEvents();
        return $"{id}: level {UpgradeDb.Level(Game.Instance.Sim.State, id)}";
    }

    [ConCommand("upgrade.reset", "Set every upgrade back to level 0 (debug)")]
    private static string ResetCmd()
    {
        foreach (var u in UpgradeDb.All) Game.Instance.Sim.Execute(new SetUpgradeCommand(u.Id, 0));
        Game.Instance.PumpSimEvents();
        return "All upgrades at level 0.";
    }
}
