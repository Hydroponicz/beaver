using System;
using System.Linq;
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
    private static readonly CVar<float> Duration = new CVar<float>("ui.toast_time", 5.5f, "How long a notice stays before fading (s, real time)").WithRange(1f, 120f);
    private static readonly CVar<int> MaxVisible = new CVar<int>("ui.toast_max", 3, "Notices on screen at once").WithRange(1, 8);

    private const float Width = 360f, Margin = 24f, Gap = 10f, SlideIn = 0.35f, FadeOut = 1.2f;

    private sealed class Entry
    {
        public PanelContainer Panel = null!;
        public double Age;
        public float Stay;
        public string? Key;
        public float Y;
        public bool Placed;
    }

    private readonly List<Entry> _shown = new();
    private readonly List<(string Title, string Body, Color Accent, float Stay, string? Key)> _waiting = new();
    private ulong _lastMs;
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

    /// <summary>
    /// Show a notice (queued if the screen is full). <paramref name="stay"/>: seconds before it fades
    /// (default ui.toast_time). A <paramref name="key"/> makes it replace an earlier notice with the same key.
    /// </summary>
    public static void Show(string title, string body, Color accent, float? stay = null, string? key = null)
    {
        Log.Info($"[notice] {title}: {body}");
        if (!Enabled.Value || Instance == null) return;
        var t = Instance;
        if (key != null) Dismiss(key); // the old one fades out now
        t._waiting.Add((title, body, accent, stay ?? Duration.Value, key));
    }

    /// <summary>Fade out the notice with this key now (and drop it if it's still waiting).</summary>
    public static void Dismiss(string key)
    {
        var t = Instance;
        if (t == null) return;
        t._waiting.RemoveAll(w => w.Key == key);
        foreach (var e in t._shown)
            if (e.Key == key) e.Age = Math.Max(e.Age, SlideIn + e.Stay);
    }

    private Entry Make(string title, string body, Color accent, float stay, string? key)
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
        return new Entry { Panel = panel, Stay = stay, Key = key };
    }

    public override void _Process(double delta)
    {
        using var _ = Profiler.Measure("UI.Toasts");
        // Real time, so hit-stop, slow motion (timescale) or slow frames never keep a notice up longer.
        // Capped per frame so coming back from the pause menu doesn't skip them.
        ulong now = Time.GetTicksMsec();
        double dt = _lastMs == 0 ? delta : Math.Min((now - _lastMs) / 1000.0, 0.25);
        _lastMs = now;

        while (_waiting.Count > 0 && _shown.Count(e => e.Age < SlideIn + e.Stay) < MaxVisible.Value)
        {
            var w = _waiting[0];
            _waiting.RemoveAt(0);
            _shown.Add(Make(w.Title, w.Body, w.Accent, w.Stay, w.Key));
        }
        if (_shown.Count == 0) return;

        var vp = _holder.GetViewportRect().Size;
        float total = 0;
        foreach (var e in _shown) total += e.Panel.Size.Y + Gap;
        float y = vp.Y * 0.47f - total * 0.5f; // centered around the middle of the right edge

        for (int i = 0; i < _shown.Count; i++)
        {
            var e = _shown[i];
            e.Age += dt;
            float slide = 0f, alpha = 1f;
            if (e.Age < SlideIn) slide = 1f - EaseOut((float)(e.Age / SlideIn));
            else if (e.Age >= SlideIn + e.Stay)
            {
                float f = Mathf.Clamp((float)((e.Age - SlideIn - e.Stay) / FadeOut), 0f, 1f);
                alpha = 1f - f;           // fade away
                slide = EaseIn(f) * 0.25f; // drifting a little to the right
            }

            // Glide to its slot when the ones above leave.
            e.Y = e.Placed ? Mathf.Lerp(e.Y, y, 1f - Mathf.Exp(-12f * (float)dt)) : y;
            e.Placed = true;
            float x = vp.X - Width - Margin + slide * (Width + Margin + 20f);
            e.Panel.Position = new Vector2(x, e.Y);
            e.Panel.Modulate = new Color(1, 1, 1, alpha * (e.Age < SlideIn ? 1f - slide * 0.6f : 1f));
            y += e.Panel.Size.Y + Gap;

            if (e.Age >= SlideIn + e.Stay + FadeOut)
            {
                e.Panel.QueueFree();
                _shown.RemoveAt(i--);
            }
        }
    }

    private static float EaseOut(float t) { t = Mathf.Clamp(t, 0f, 1f); return 1f - (1f - t) * (1f - t) * (1f - t); }
    private static float EaseIn(float t) { t = Mathf.Clamp(t, 0f, 1f); return t * t; }

    [ConCommand("ui.toast_list", "Notices on screen (age in seconds) and waiting")]
    private static string ListCmd()
    {
        var t = Instance;
        if (t == null) return "No notices layer.";
        var lines = t._shown.Select(e => $"  {e.Age:0.0}s of {SlideIn + e.Stay + FadeOut:0.0}s  {((Label)e.Panel.GetChild(0).GetChild(0)).Text}");
        return $"{t._shown.Count} on screen, {t._waiting.Count} waiting, time scale {Engine.TimeScale:0.##}\n" + string.Join("\n", lines);
    }

    [ConCommand("ui.toast", "Show a test notice: ui.toast <title> [body]")]
    private static string Test(string title, string body = "")
    {
        Show(title, body, UiStyle.Gold);
        return "Shown.";
    }
}
