using Godot;

namespace Beaver.UI;

/// <summary>Shared look for menus (shop, pause): panel, labels and focus-friendly buttons.</summary>
public static class UiStyle
{
    public static readonly Color Gold = new("F2D16B");
    public static readonly Color Dim = new(1, 1, 1, 0.6f);
    public static readonly Color Bad = new("F0604D");
    public static readonly Color Good = new("9BD46A");

    private static StyleBoxFlat Rounded(Color bg, int radius = 6) => new()
    {
        BgColor = bg,
        CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
    };

    private static StyleBoxFlat Focused()
    {
        var s = Rounded(new Color(1, 1, 1, 0.16f));
        s.BorderColor = Gold;
        s.BorderWidthTop = s.BorderWidthBottom = s.BorderWidthLeft = s.BorderWidthRight = 3;
        return s;
    }

    /// <summary>Dark wooden panel with a thin border.</summary>
    public static PanelContainer Panel(float minWidth)
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(minWidth, 0) };
        var box = Rounded(new Color(0.09f, 0.08f, 0.07f, 0.94f), 10);
        box.ContentMarginLeft = 26; box.ContentMarginRight = 26; box.ContentMarginTop = 20; box.ContentMarginBottom = 18;
        box.BorderColor = new Color("6B4F33");
        box.BorderWidthTop = box.BorderWidthBottom = box.BorderWidthLeft = box.BorderWidthRight = 2;
        panel.AddThemeStyleboxOverride("panel", box);
        return panel;
    }

    public static Label Label(string text, int size, Color color)
    {
        var l = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeConstantOverride("outline_size", 4);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.6f));
        return l;
    }

    public static Button Button(string text)
    {
        var b = new Button { Text = text, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(120, 44) };
        b.AddThemeFontSizeOverride("font_size", 20);
        b.AddThemeStyleboxOverride("normal", Rounded(new Color(1, 1, 1, 0.08f)));
        b.AddThemeStyleboxOverride("hover", Focused());
        b.AddThemeStyleboxOverride("pressed", Focused());
        b.AddThemeStyleboxOverride("focus", Focused());
        b.AddThemeStyleboxOverride("disabled", Rounded(new Color(1, 1, 1, 0.03f)));
        return b;
    }

    /// <summary>A slider that shows the focus ring (gamepad left/right changes it).</summary>
    public static HSlider Slider(double min, double max, double step)
    {
        var s = new HSlider { MinValue = min, MaxValue = max, Step = step, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(260, 32), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        s.AddThemeStyleboxOverride("focus", Focused());
        var track = Rounded(new Color(1, 1, 1, 0.14f), 3);
        track.ContentMarginTop = track.ContentMarginBottom = 3;
        var filled = Rounded(new Color(Gold, 0.85f), 3);
        filled.ContentMarginTop = filled.ContentMarginBottom = 3;
        s.AddThemeStyleboxOverride("slider", track);
        s.AddThemeStyleboxOverride("grabber_area", filled);
        s.AddThemeStyleboxOverride("grabber_area_highlight", filled);
        return s;
    }

    public static CheckButton Toggle()
    {
        var c = new CheckButton { FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(80, 36) };
        c.AddThemeStyleboxOverride("focus", Focused());
        return c;
    }
}
