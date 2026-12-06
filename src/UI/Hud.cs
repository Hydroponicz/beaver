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
    private double _moneyShown;
    private Tween? _moneyTween;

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
        if (e.Current <= e.Previous) return;
        _money.PivotOffset = new Vector2(_money.Size.X, _money.Size.Y * 0.5f);
        _moneyTween?.Kill();
        _moneyTween = CreateTween();
        _money.Scale = Vector2.One * 1.3f;
        _moneyTween.TweenProperty(_money, "scale", Vector2.One, 0.35f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
    }

    public override void _Process(double delta)
    {
        double money = Game.Instance.Sim.State.Money;
        // Count-up: close most of the gap quickly, then snap.
        _moneyShown = System.Math.Abs(money - _moneyShown) < 0.01 ? money : _moneyShown + (money - _moneyShown) * (1 - System.Math.Exp(-8 * delta));
        _money.Text = NumberFormat.Money(_moneyShown);

        bool blocked = Game.Instance.GameplayInputBlocked;
        var axe = PlayerController.Local?.Axe;
        bool hasTarget = !blocked && axe?.Target != null;

        var size = hasTarget ? 10f : 6f;
        _reticle.Visible = !blocked;
        _reticle.Size = new Vector2(size, size);
        _reticle.Position = (GetViewport().GetVisibleRect().Size - _reticle.Size) * 0.5f;
        _reticle.Modulate = hasTarget ? new Color("F2B544") : Colors.White;

        var dragger = PlayerController.Local?.Dragger;
        string text = "";
        if (!blocked && dragger?.IsDragging == true)
        {
            text = dragger.Stuck ? "It won't budge: too heavy or snagged. Pull from another angle or buck it shorter    " : "";
            text += dragger.PromptText();
        }
        else if (!blocked)
        {
            if (hasTarget) text = $"[{InputPrompts.For(Actions.Primary)}] {(axe!.Target!.Value.IsBranch ? "Limb" : "Chop")}";
            string rope = dragger?.PromptText() ?? "";
            if (rope.Length > 0) text += (text.Length > 0 ? "    " : "") + rope;
            if (Beaver.World.ToolShed.Instance?.PlayerInRange == true) text += (text.Length > 0 ? "    " : "") + $"[{InputPrompts.For(Actions.Interact)}] Tool shed";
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
