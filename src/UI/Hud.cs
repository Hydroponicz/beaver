using Beaver.Core;
using Beaver.Input;
using Beaver.Sim;
using Beaver.Player;
using Godot;

namespace Beaver.UI;

/// <summary>Minimal gameplay HUD: crosshair, contextual button prompt, and short feedback flashes.</summary>
public partial class Hud : CanvasLayer
{
    public static Hud? Instance { get; private set; }

    private Control _reticle = null!;
    private Label _prompt = null!;
    private Label _flash = null!;
    private Tween? _flashTween;
    private Label _money = null!;
    private Label _tool = null!;
    private Label _speed = null!;
    private double _moneyShown;
    private Tween? _moneyTween;

    // Last change to the balance, shown left of it ("+$29.91"), so a sale you didn't watch still registers.
    private static readonly Beaver.Debugging.CVar<bool> MoneyDelta = new("ui.money_delta", true, "Show the last change (+$/−$) next to your balance", Beaver.Debugging.CVarFlags.Archive);
    private static readonly Beaver.Debugging.CVar<float> MoneyDeltaTime = new Beaver.Debugging.CVar<float>("ui.money_delta_time", 4f, "Seconds the balance change stays before fading (changes in that time add up)").WithRange(0.5f, 60f);
    private Label _moneyDelta = null!;
    private double _deltaSum, _deltaAge = 999;
    private int _deltaCount;
    private string _deltaKind = "";
    private Tween? _deltaTween;
    private ulong _deltaLastMs;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        Game.Instance.Events.Unsubscribe<MoneyChanged>(OnMoneyChanged);
    }

    public override void _Ready()
    {
        Layer = 10;
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        _reticle = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, Size = new Vector2(6, 6) };
        _reticle.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(1, 1, 1, 0.85f),
            CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
            BorderColor = new Color(0, 0, 0, 0.5f),
            BorderWidthBottom = 1, BorderWidthTop = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
        });
        _reticle.SetAnchorsPreset(Control.LayoutPreset.Center);
        root.AddChild(_reticle);

        _prompt = MakeLabel(20);
        _prompt.SetAnchorsPreset(Control.LayoutPreset.Center);
        root.AddChild(_prompt);

        _flash = MakeLabel(34);
        _flash.SetAnchorsPreset(Control.LayoutPreset.Center);
        _flash.Modulate = new Color(1, 1, 1, 0);
        root.AddChild(_flash);

        // Which tool you hold, bottom right (only once you own more than one).
        _speed = MakeLabel(26);
        _speed.HorizontalAlignment = HorizontalAlignment.Right;
        _speed.Visible = false;
        _tool = MakeLabel(20);
        _tool.HorizontalAlignment = HorizontalAlignment.Right;
        _tool.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _tool.GrowHorizontal = Control.GrowDirection.Begin;
        _tool.GrowVertical = Control.GrowDirection.Begin;
        _tool.Position = new Vector2(-24, -48);
        root.AddChild(_tool);
        root.AddChild(_speed);

        root.AddChild(new Compass { Name = "Compass" });
        root.AddChild(new ChallengeTracker { Name = "Challenges" });

        // Money, top-right. Counts up toward the real value and pops on income.
        _money = MakeLabel(30);
        _money.HorizontalAlignment = HorizontalAlignment.Right;
        _money.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        _money.GrowHorizontal = Control.GrowDirection.Begin;
        _money.Position = new Vector2(-24, 18);
        _money.AddThemeColorOverride("font_color", new Color("F2D16B"));
        root.AddChild(_money);
        _moneyDelta = MakeLabel(24);
        _moneyDelta.Modulate = new Color(1, 1, 1, 0);
        root.AddChild(_moneyDelta);
        _moneyShown = Game.Instance.Sim.State.Money;
        Game.Instance.Events.Subscribe<MoneyChanged>(OnMoneyChanged);

        root.AddChild(new LogInfoCard { Name = "LogInfoCard" });
        root.AddChild(new Hints { Name = "Hints" });
    }

    private static Label MakeLabel(int size)
    {
        var l = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            GrowHorizontal = Control.GrowDirection.Both,
        };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
        l.AddThemeConstantOverride("outline_size", 6);
        return l;
    }

    private void OnMoneyChanged(MoneyChanged e)
    {
        ShowMoneyDelta(e);
        if (e.Current <= e.Previous) return;
        _money.PivotOffset = new Vector2(_money.Size.X, _money.Size.Y * 0.5f);
        _moneyTween?.Kill();
        _moneyTween = CreateTween();
        _money.Scale = Vector2.One * 1.3f;
        _moneyTween.TweenProperty(_money, "scale", Vector2.One, 0.35f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
    }

    private void ShowMoneyDelta(MoneyChanged e)
    {
        double amount = e.Current - e.Previous;
        if (!MoneyDelta.Value || System.Math.Abs(amount) < 0.005) return;
        string kind = e.Reason == "sell_log" ? "sold" : e.Reason.StartsWith("challenge:") ? "reward" : e.Reason.StartsWith("upgrade:") ? "spent" : "other";
        bool fading = _deltaAge > MoneyDeltaTime.Value;
        if (fading || kind != _deltaKind || System.Math.Sign(amount) != System.Math.Sign(_deltaSum)) { _deltaSum = 0; _deltaCount = 0; }
        _deltaSum += amount;
        _deltaCount++;
        _deltaKind = kind;
        _deltaAge = 0;
        string text = (_deltaSum >= 0 ? "+" : "−") + NumberFormat.Money(System.Math.Abs(_deltaSum));
        if (kind == "sold" && _deltaCount > 1) text += $"  ({_deltaCount} logs)";
        _moneyDelta.Text = text;
        _moneyDelta.AddThemeColorOverride("font_color", _deltaSum >= 0 ? new Color("9BD46A") : new Color("F0604D"));
        _moneyDelta.ResetSize();
        _moneyDelta.PivotOffset = new Vector2(_moneyDelta.Size.X, _moneyDelta.Size.Y * 0.5f);
        _deltaTween?.Kill();
        _deltaTween = CreateTween();
        _moneyDelta.Scale = Vector2.One * 1.25f;
        _deltaTween.TweenProperty(_moneyDelta, "scale", Vector2.One, 0.3f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
    }

    [Beaver.Debugging.ConCommand("ui.money_delta_now", "What the balance change next to your money shows right now")]
    private static string MoneyDeltaNow()
    {
        var h = Instance;
        if (h == null) return "No HUD.";
        return $"'{h._moneyDelta.Text}' visible {h._moneyDelta.Modulate.A:0.00}, age {h._deltaAge:0.0} s of {MoneyDeltaTime.Value:0.#} s, kind {h._deltaKind}";
    }

    private void UpdateMoneyDelta()
    {
        // Real time (capped per frame), so slow motion or hit-stop can't keep it up.
        ulong now = Time.GetTicksMsec();
        if (_deltaLastMs != 0) _deltaAge += System.Math.Min((now - _deltaLastMs) / 1000.0, 0.25);
        _deltaLastMs = now;
        float fade = Mathf.Clamp((float)(_deltaAge - MoneyDeltaTime.Value) / 0.8f, 0f, 1f);
        _moneyDelta.Modulate = new Color(1, 1, 1, 1f - fade);
        if (fade >= 1f) return;
        // Just left of the balance, vertically centered on it.
        var money = _money.GetGlobalRect();
        _moneyDelta.Position = new Vector2(money.Position.X - _moneyDelta.Size.X - 14f, money.Position.Y + (money.Size.Y - _moneyDelta.Size.Y) * 0.5f);
    }

    public override void _Process(double delta)
    {
        UpdateMoneyDelta();
        double money = Game.Instance.Sim.State.Money;
        // Count-up: close most of the gap quickly, then snap.
        _moneyShown = System.Math.Abs(money - _moneyShown) < 0.01 ? money : _moneyShown + (money - _moneyShown) * (1 - System.Math.Exp(-8 * delta));
        _money.Text = NumberFormat.Money(_moneyShown);

        bool blocked = Game.Instance.GameplayInputBlocked;
        var tool = PlayerController.Local?.Tool;
        bool hasTarget = !blocked && tool?.Target != null;

        var size = hasTarget ? 10f : 6f;
        _reticle.Visible = !blocked;
        _reticle.Size = new Vector2(size, size);
        _reticle.Position = (GetViewport().GetVisibleRect().Size - _reticle.Size) * 0.5f;
        _reticle.Modulate = hasTarget ? new Color("F2B544") : Colors.White;

        var player = PlayerController.Local;
        _tool.Visible = !blocked && player != null && player.OwnsChainsaw && !player.InVehicle;
        if (_tool.Visible)
        {
            string other = player!.Tool == player.Saw ? "Axe" : "Chainsaw";
            _tool.Text = $"{player.Tool.ToolName}    [{InputPrompts.For(Actions.SwitchTool)}] {other}";
            var vp = GetViewport().GetVisibleRect().Size;
            _tool.ResetSize();
            _tool.Position = new Vector2(vp.X - _tool.Size.X - 24f, vp.Y - _tool.Size.Y - 24f);
        }

        var dragger = PlayerController.Local?.Dragger;
        var vehicles = Beaver.Vehicles.VehicleManager.Instance;
        string text = "";
        _speed.Visible = !blocked && player?.Vehicle != null;
        if (player?.Vehicle is { } driving)
        {
            if (!blocked) text = Beaver.Vehicles.VehicleManager.DrivePromptText(driving);
            if (_speed.Visible)
            {
                string load = driving.CableCount > 0 ? $"\n{driving.CableCount} log{(driving.CableCount > 1 ? "s" : "")} on the winch, {driving.LoadMass:0} kg" : "";
                _speed.Text = $"{Mathf.Abs(driving.ForwardSpeed) * 3.6f:0} km/h{(driving.ForwardSpeed < -0.5f ? "  R" : "")}{(driving.ParkingBrake ? "  (P)" : "")}{load}";
                var vp = GetViewport().GetVisibleRect().Size;
                _speed.ResetSize();
                _speed.Position = new Vector2(vp.X - _speed.Size.X - 24f, vp.Y - _speed.Size.Y - 24f);
            }
        }
        else if (!blocked && dragger?.IsDragging == true)
        {
            text = dragger.Stuck ? "It won't budge: too heavy or snagged. Pull from another angle or buck it shorter    " : "";
            text += dragger.PromptText();
        }
        else if (!blocked)
        {
            text = tool?.PromptText() ?? "";
            string rope = dragger?.PromptText() ?? "";
            if (rope.Length > 0) text += (text.Length > 0 ? "    " : "") + rope;
            if (Beaver.World.ToolShed.Instance?.PlayerInRange == true) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Tool shed";
            if (Beaver.World.ForemansOffice.Instance?.PlayerInRange == true) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Order board";
            if (Beaver.World.Garage.Instance?.PlayerInRange == true) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Buy vehicles";
            if (Beaver.World.Bunkhouse.Instance?.PlayerInRange == true) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Hire crew";
            string hook = vehicles?.HookPromptText() ?? "";
            if (hook.Length > 0) text += (text.Length > 0 ? "    " : "") + hook;
            if (vehicles?.EnterCandidate != null) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Drive skidder";
        }
        _prompt.Visible = text.Length > 0;
        if (_prompt.Visible)
        {
            _prompt.Text = text;
            _prompt.ResetSize();
            var vp = GetViewport().GetVisibleRect().Size;
            _prompt.Position = new Vector2((vp.X - _prompt.Size.X) * 0.5f, vp.Y * 0.5f + 28f);
        }
    }

    private static readonly Beaver.Debugging.CVar<bool> Callouts = new("ui.callouts", false, "Center-screen callouts like 'Clean!', 'TIMBER!', 'Bucked!', 'Limbed!', 'Knocked down!' (off per producer: quests/missions will replace them)", Beaver.Debugging.CVarFlags.Archive);

    /// <summary>A reward/achievement-style callout. Off unless <c>ui.callouts</c> is on.</summary>
    public void Callout(string text, Color color, float seconds)
    {
        if (Callouts.Value) Flash(text, color, seconds);
    }

    /// <summary>Short center-screen message.</summary>
    public void Flash(string text, Color color, float seconds)
    {
        _flash.Text = text;
        _flash.AddThemeColorOverride("font_color", color);
        var vp = GetViewport().GetVisibleRect().Size;
        _flash.ResetSize();
        _flash.Position = new Vector2((vp.X - _flash.Size.X) * 0.5f, vp.Y * 0.5f - 90f);
        _flash.Scale = Vector2.One * 1.25f;
        _flash.PivotOffset = _flash.Size * 0.5f;
        _flashTween?.Kill();
        _flashTween = CreateTween();
        _flash.Modulate = new Color(1, 1, 1, 1);
        _flashTween.TweenProperty(_flash, "scale", Vector2.One, 0.12f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        _flashTween.TweenInterval(seconds * 0.6f);
        _flashTween.TweenProperty(_flash, "modulate:a", 0f, seconds * 0.4f);
    }
}
