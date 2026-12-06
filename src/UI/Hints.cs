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
/// A hint with "until" stays on screen until the player has done it (e.g. the notch hint stays
/// until the tree falls); others stay long enough to read. Hints are never cut short by newer ones.
/// </summary>
public partial class Hints : Control
{
    public static Hints? Instance { get; private set; }

    private static readonly CVar<bool> HintsEnabled = new("hints.enabled", true, "Show first-time hints", CVarFlags.Archive);
    private static readonly CVar<string> Seen = new("hints.seen", "", "Hints already shown (comma-separated ids)", CVarFlags.Archive);
    private static readonly CVar<float> ReadSpeed = new CVar<float>("hints.read_speed", 16f, "Characters per second used to decide how long a hint stays").WithRange(1f, 100f);

    private static readonly Regex Token = new(@"\{(\w+)\}");
    private sealed record HintDef(string Text, string? Until, float MaxSeconds);

    private readonly Dictionary<string, HintDef> _hints = new();
    private readonly Queue<string> _queue = new();
    private PanelContainer _panel = null!;
    private Label _label = null!;
    private string? _current;
    private float _shownFor;
    private bool _done;      // the "until" action happened while showing
    private bool _closing;   // fading out
    private Tween? _tween;
    private const float MinShowTime = 2.5f;

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<FaceNotched>(OnNotched);
        events.Unsubscribe<TreeFelled>(OnFelled);
        events.Unsubscribe<PieceLimbed>(OnLimbed);
        events.Unsubscribe<BranchCut>(OnBranchCut);
        Game.Instance.Events.Unsubscribe<LogSold>(OnSold);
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
        events.Subscribe<BranchCut>(OnBranchCut);
        events.Subscribe<LogSold>(OnSold);
    }

    private void Load()
    {
        const string path = "res://data/hints.json";
        using var f = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (f == null) { Log.Error($"Missing {path}"); return; }
        using var doc = JsonDocument.Parse(f.GetAsText(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var h in doc.RootElement.GetProperty("hints").EnumerateArray())
        {
            string? until = h.TryGetProperty("until", out var u) ? u.GetString() : null;
            float max = h.TryGetProperty("maxSeconds", out var m) ? m.GetSingle() : 30f;
            _hints[h.GetProperty("id").GetString()!] = new HintDef(h.GetProperty("text").GetString()!, until, max);
        }
    }

    private static HashSet<string> SeenSet() =>
        Seen.Value.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries).ToHashSet();

    /// <summary>Queue a hint if it hasn't been seen. <paramref name="force"/> ignores seen/enabled.</summary>
    public void Show(string id, bool force = false)
    {
        if (!_hints.ContainsKey(id)) { Log.Warn($"Unknown hint '{id}'"); return; }
        if (!force && (!HintsEnabled.Value || SeenSet().Contains(id) || _current == id || _queue.Contains(id))) return;
        var seen = SeenSet();
        if (seen.Add(id)) Seen.Value = string.Join(",", seen);
        _queue.Enqueue(id);
    }

    private static string Format(string text) =>
        Token.Replace(text, m => InputMap.HasAction(m.Groups[1].Value) ? InputPrompts.For(m.Groups[1].Value) : m.Value);

    /// <summary>The player did something: finishes the current hint if it was waiting for it, and drops queued ones that are now pointless.</summary>
    public void Complete(string action)
    {
        if (_current != null && _hints[_current].Until == action) _done = true;
        if (_queue.Any(id => _hints[id].Until == action))
        {
            var keep = _queue.Where(id => _hints[id].Until != action).ToList();
            _queue.Clear();
            foreach (var id in keep) _queue.Enqueue(id);
        }
    }

    private void OnNotched(FaceNotched e)
    {
        if (e.PlayerId != Simulation.LocalPlayerId) return;
        Complete("notched");
        Show("notch");
    }

    private void OnFelled(TreeFelled e)
    {
        if (e.PlayerId != Simulation.LocalPlayerId) return;
        Complete("felled");
        Show(e.Directed ? "fell_directed" : "fell_toward");
        Show("limb");
        Show("drag");
    }

    private void OnSold(LogSold e)
    {
        if (WorkerDb.IsWorker(e.PlayerId)) return; // your crew's sales don't teach you anything
        Complete("sold");
        Show("shop");
        // A few sales in, point at the Foreman's Office (unless you've found it already).
        var state = Game.Instance.Sim.State;
        if (state.GetStat(Stats.LogsSold) >= 3 && !Orders.Taken(state).Any()) Show("orders");
        // Later, once you could afford a few days of wages, point at hiring.
        else if (state.GetStat(Stats.LogsSold) >= 10 && state.Workers.Count == 0 && state.Money >= WorkerDb.Settings.WagePerDay * 3) Show("crew");
    }

    private void OnBranchCut(BranchCut e) { if (e.PlayerId == Simulation.LocalPlayerId) Complete("branch_cut"); }

    private void OnLimbed(PieceLimbed e)
    {
        if (e.PlayerId != Simulation.LocalPlayerId) return;
        Complete("limbed");
        Show("limbed");
    }

    public override void _Process(double delta)
    {
        // Poll-based trigger: first time the crosshair is on a standing tree.
        if (PlayerController.Local?.Tool.Target is { IsBranch: false } t && TreeManagerData(t.TreeId)?.State == TreeState.Standing)
            Show("chop");

        if (_current == null)
        {
            if (_closing || _queue.Count == 0) return;
            _current = _queue.Dequeue();
            _shownFor = 0;
            _done = false;
            Fade(1f, 0.25f);
        }

        // Re-format every frame so prompts follow the active device.
        var def = _hints[_current];
        _label.Text = Format(def.Text);
        _panel.ResetSize();
        var vp = GetViewport().GetVisibleRect().Size;
        _panel.Position = new Vector2((vp.X - _panel.Size.X) * 0.5f, vp.Y * 0.74f);

        _shownFor += (float)delta;
        if (_closing) return;
        float readTime = MinShowTime + def.Text.Length / ReadSpeed.Value;
        bool finished = def.Until == null
            ? _shownFor >= readTime
            : (_done && _shownFor >= MinShowTime) || _shownFor >= def.MaxSeconds;
        if (finished) Close();
    }

    private void Close()
    {
        _closing = true;
        Fade(0f, 0.3f, () => { _current = null; _closing = false; }, gap: 0.35f);
    }

    /// <summary>One tween at a time: overlapping fades could leave a hint invisible.</summary>
    private void Fade(float alpha, float seconds, System.Action? then = null, float gap = 0f)
    {
        _tween?.Kill();
        _tween = _panel.CreateTween();
        _tween.TweenProperty(_panel, "modulate:a", alpha, seconds);
        if (gap > 0) _tween.TweenInterval(gap);
        if (then != null) _tween.TweenCallback(Callable.From(then));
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
        if (!Instance._hints.ContainsKey(id)) return $"Unknown hint. Known: {string.Join(", ", Instance._hints.Keys)}";
        Instance.Show(id, force: true);
        return $"Showing '{id}'.";
    }

    [ConCommand("hints.list", "List hints: > on screen now, x already seen")]
    private static string ListCmd()
    {
        if (Instance == null) return "No HUD.";
        var seen = SeenSet();
        return string.Join("\n", Instance._hints.Select(h => $"  {(Instance._current == h.Key ? ">" : seen.Contains(h.Key) ? "x" : " ")} {h.Key}{(h.Value.Until != null ? $" (until {h.Value.Until})" : "")}"));
    }
}
