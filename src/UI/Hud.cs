using Beaver.Input;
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

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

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

    public override void _Process(double delta)
    {
        bool blocked = Game.Instance.GameplayInputBlocked;
        var axe = PlayerController.Local?.Axe;
        bool hasTarget = !blocked && axe?.Target != null;

        var size = hasTarget ? 10f : 6f;
        _reticle.Visible = !blocked;
        _reticle.Size = new Vector2(size, size);
        _reticle.Position = (GetViewport().GetVisibleRect().Size - _reticle.Size) * 0.5f;
        _reticle.Modulate = hasTarget ? new Color("F2B544") : Colors.White;

        _prompt.Visible = hasTarget;
        if (hasTarget)
        {
            _prompt.Text = $"[{InputPrompts.For(Actions.Primary)}] {(axe!.Target!.Value.IsBranch ? "Limb" : "Chop")}";
            var vp = GetViewport().GetVisibleRect().Size;
            _prompt.Position = new Vector2((vp.X - _prompt.Size.X) * 0.5f, vp.Y * 0.5f + 28f);
        }
    }

    /// <summary>Short center-screen feedback ("Clean!", "TIMBER!").</summary>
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
