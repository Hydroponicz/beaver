using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Godot;

namespace Beaver.UI;

/// <summary>
/// Notices that slide in at the right edge of the screen (middle height), stay a few seconds and
/// slide out: upgrades you can afford, finished challenges, level ups. Never needs input, never
/// steals focus. At most a few at once; the rest wait their turn.
/// </summary>
public partial class Toasts : CanvasLayer
{
    public static Toasts? Instance { get; private set; }

    private static readonly CVar<bool> Enabled = new("ui.toasts", true, "Slide-in notices (upgrades you can afford, challenges, level ups)", CVarFlags.Archive);
    private static readonly CVar<float> Duration = new CVar<float>("ui.toast_time", 5.5f, "How long a notice stays (s)").WithRange(1f, 30f);
    private static readonly CVar<int> MaxVisible = new CVar<int>("ui.toast_max", 3, "Notices on screen at once").WithRange(1, 8);

    private const float Width = 360f, Margin = 24f, Gap = 10f, SlideIn = 0.35f, SlideOut = 0.3f;

    private sealed class Entry
    {
        public PanelContainer Panel = null!;
        public double Age;
        public float Y;
        public bool Placed;
    }

    private readonly List<Entry> _shown = new();
    private readonly Queue<(string Title, string Body, Color Accent)> _waiting = new();
    private Control _holder = null!;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public override void _Ready()
    {
        Layer = 12;
        _holder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _holder.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_holder);
    }

    /// <summary>Show a notice (queued if the screen is full).</summary>
    public static void Show(string title, string body, Color accent)
    {
        Log.Info($"[notice] {title}: {body}");
        if (!Enabled.Value || Instance == null) return;
        Instance._waiting.Enqueue((title, body, accent));
    }

    private Entry Make(string title, string body, Color accent)
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(Width, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.08f, 0.07f, 0.9f),
            CornerRadiusTopLeft = 8, CornerRadiusBottomLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomRight = 8,
            BorderColor = accent, BorderWidthLeft = 6,
            ContentMarginLeft = 18, ContentMarginRight = 16, ContentMarginTop = 10, ContentMarginBottom = 12,
        };
        panel.AddThemeStyleboxOverride("panel", style);
        var box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 2);
        box.AddChild(UiStyle.Label(title, 21, accent));
        if (body.Length > 0)
        {
            var text = UiStyle.Label(body, 17, new Color(1, 1, 1, 0.88f));
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.CustomMinimumSize = new Vector2(Width - 34, 0);
            box.AddChild(text);
        }
        panel.AddChild(box);
        _holder.AddChild(panel);
        panel.Position = new Vector2(10000, 0); // off screen until laid out
        return new Entry { Panel = panel };
    }

    public override void _Process(double delta)
    {
        using var _ = Profiler.Measure("UI.Toasts");
        while (_waiting.Count > 0 && _shown.Count < MaxVisible.Value)
        {
            var (t, b, a) = _waiting.Dequeue();
            _shown.Add(Make(t, b, a));
        }
        if (_shown.Count == 0) return;

        var vp = _holder.GetViewportRect().Size;
        float total = 0;
        foreach (var e in _shown) total += e.Panel.Size.Y + Gap;
        float y = vp.Y * 0.47f - total * 0.5f; // centered around the middle of the right edge

        float stay = Duration.Value;
        for (int i = 0; i < _shown.Count; i++)
        {
            var e = _shown[i];
            e.Age += delta;
            float slide;
            if (e.Age < SlideIn) slide = 1f - EaseOut((float)(e.Age / SlideIn));
            else if (e.Age < SlideIn + stay) slide = 0f;
            else slide = EaseIn((float)((e.Age - SlideIn - stay) / SlideOut));

            // Glide to its slot when the ones above leave.
            e.Y = e.Placed ? Mathf.Lerp(e.Y, y, 1f - Mathf.Exp(-12f * (float)delta)) : y;
            e.Placed = true;
            float x = vp.X - Width - Margin + slide * (Width + Margin + 20f);
            e.Panel.Position = new Vector2(x, e.Y);
            e.Panel.Modulate = new Color(1, 1, 1, 1f - slide * 0.6f);
            y += e.Panel.Size.Y + Gap;

            if (e.Age >= SlideIn + stay + SlideOut)
            {
                e.Panel.QueueFree();
                _shown.RemoveAt(i--);
            }
        }
    }

    private static float EaseOut(float t) { t = Mathf.Clamp(t, 0f, 1f); return 1f - (1f - t) * (1f - t) * (1f - t); }
    private static float EaseIn(float t) { t = Mathf.Clamp(t, 0f, 1f); return t * t; }

    [ConCommand("ui.toast", "Show a test notice: ui.toast <title> [body]")]
    private static string Test(string title, string body = "")
    {
        Show(title, body, UiStyle.Gold);
        return "Shown.";
    }
}
