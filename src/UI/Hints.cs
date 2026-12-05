using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.UI;

/// <summary>
/// One-time contextual hints, shown at the bottom of the screen. Text lives in data/hints.json;
/// {action} tokens show the right button for the current device. Seen hints are remembered
/// in settings (per machine/player), so they never nag twice.
/// </summary>
public partial class Hints : Control
{
    public static Hints? Instance { get; private set; }

    private static readonly CVar<bool> HintsEnabled = new("hints.enabled", true, "Show first-time hints", CVarFlags.Archive);
    private static readonly CVar<string> Seen = new("hints.seen", "", "Hints already shown (comma-separated ids)", CVarFlags.Archive);
    private static readonly CVar<float> ReadSpeed = new CVar<float>("hints.read_speed", 16f, "Characters per second used to decide how long a hint stays").WithRange(1f, 100f);

    private static readonly Regex Token = new(@"\{(\w+)\}");
    private readonly Dictionary<string, string> _texts = new();
    private readonly Queue<string> _queue = new();
    private PanelContainer _panel = null!;
    private Label _label = null!;
    private string? _current;
    private float _timeLeft;
    private float _shownFor;
    private const float MinShowTime = 2.5f;

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<FaceNotched>(OnNotched);
        events.Unsubscribe<TreeFelled>(OnFelled);
        events.Unsubscribe<PieceLimbed>(OnLimbed);
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        Load();

        _panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, Modulate = new Color(1, 1, 1, 0) };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.07f, 0.05f, 0.78f),
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
            ContentMarginLeft = 18, ContentMarginRight = 18, ContentMarginTop = 10, ContentMarginBottom = 10,
            BorderColor = new Color("F2B544") with { A = 0.6f }, BorderWidthLeft = 3,
        });
        _label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(520, 0), MouseFilter = MouseFilterEnum.Ignore };
        _label.AddThemeFontSizeOverride("font_size", 22);
        _panel.AddChild(_label);
        AddChild(_panel);

        var events = Game.Instance.Events;
        events.Subscribe<FaceNotched>(OnNotched);
        events.Subscribe<TreeFelled>(OnFelled);
        events.Subscribe<PieceLimbed>(OnLimbed);
    }

    private void Load()
    {
        const string path = "res://data/hints.json";
        using var f = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (f == null) { Log.Error($"Missing {path}"); return; }
        using var doc = JsonDocument.Parse(f.GetAsText(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var h in doc.RootElement.GetProperty("hints").EnumerateArray())
            _texts[h.GetProperty("id").GetString()!] = h.GetProperty("text").GetString()!;
    }

    private static HashSet<string> SeenSet() =>
        Seen.Value.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries).ToHashSet();

    /// <summary>Queue a hint if it hasn't been seen. <paramref name="force"/> ignores seen/enabled.</summary>
    public void Show(string id, bool force = false)
    {
        if (!_texts.ContainsKey(id)) { Log.Warn($"Unknown hint '{id}'"); return; }
        if (!force && (!HintsEnabled.Value || SeenSet().Contains(id) || _current == id || _queue.Contains(id))) return;
        var seen = SeenSet();
        if (seen.Add(id)) Seen.Value = string.Join(",", seen);
        _queue.Enqueue(id);
    }

    private static string Format(string text) =>
        Token.Replace(text, m => InputMap.HasAction(m.Groups[1].Value) ? InputPrompts.For(m.Groups[1].Value) : m.Value);

    private void OnNotched(FaceNotched e) { if (e.PlayerId == Simulation.LocalPlayerId) Show("notch"); }

    private void OnFelled(TreeFelled e)
    {
        if (e.PlayerId != Simulation.LocalPlayerId) return;
        Show(e.Directed ? "fell_directed" : "fell_toward");
        Show("limb");
    }

    private void OnLimbed(PieceLimbed e) { if (e.PlayerId == Simulation.LocalPlayerId) Show("limbed"); }

    public override void _Process(double delta)
    {
        // Poll-based trigger: first time the crosshair is on a standing tree.
        if (PlayerController.Local?.Axe.Target is { IsBranch: false } t && TreeManagerData(t.TreeId)?.State == TreeState.Standing)
            Show("chop");

        if (_current == null)
        {
            if (_queue.Count == 0) return;
            _current = _queue.Dequeue();
            _timeLeft = MinShowTime + _texts[_current].Length / ReadSpeed.Value;
            _shownFor = 0;
            var tween = _panel.CreateTween();
            tween.TweenProperty(_panel, "modulate:a", 1f, 0.25f);
        }

        // Re-format every frame so prompts follow the active device.
        _label.Text = Format(_texts[_current]);
        _panel.ResetSize();
        var vp = GetViewport().GetVisibleRect().Size;
        _panel.Position = new Vector2((vp.X - _panel.Size.X) * 0.5f, vp.Y * 0.74f);

        _timeLeft -= (float)delta;
        _shownFor += (float)delta;
        // A newer hint is waiting (the player has moved on): don't hold it back.
        if (_queue.Count > 0 && _shownFor >= MinShowTime) _timeLeft = 0;
        if (_timeLeft <= 0)
        {
            _current = null;
            var tween = _panel.CreateTween();
            tween.TweenProperty(_panel, "modulate:a", 0f, 0.35f);
            tween.TweenInterval(0.3f); // small gap between queued hints
        }
    }

    private static TreeData? TreeManagerData(int id) => Beaver.Trees.TreeManager.Instance?.Data(id);

    /// <summary>The hint on screen right now, if any (for tests).</summary>
    public string? Current => _current;

    // ------------------------------------------------------------------ console

    [ConCommand("hints.reset", "Forget which hints were shown, so they appear again")]
    private static string ResetCmd()
    {
        Seen.Value = "";
        return "Hints will show again.";
    }

    [ConCommand("hints.show", "Show a hint now: hints.show <id>")]
    private static string ShowCmd(string id)
    {
        if (Instance == null) return "No HUD.";
        if (!Instance._texts.ContainsKey(id)) return $"Unknown hint. Known: {string.Join(", ", Instance._texts.Keys)}";
        Instance.Show(id, force: true);
        return $"Showing '{id}'.";
    }

    [ConCommand("hints.list", "List hints and whether they've been seen")]
    private static string ListCmd()
    {
        if (Instance == null) return "No HUD.";
        var seen = SeenSet();
        return string.Join("\n", Instance._texts.Keys.Select(k => $"  {(seen.Contains(k) ? "x" : " ")} {k}"));
    }
}
