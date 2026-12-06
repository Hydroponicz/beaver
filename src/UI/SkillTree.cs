using System.Collections.Generic;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Godot;

namespace Beaver.UI;

/// <summary>
/// The skill tree (K, or "Skills" in the pause menu on a controller). One column per branch,
/// skills top to bottom by tier. Every level after the first gives skill points; learning is a
/// <see cref="LearnSkillCommand"/>. The focused skill's details show at the bottom. Reset costs money
/// and asks twice. Controller-first: focus starts on the first skill you can learn.
/// </summary>
public partial class SkillTree : CanvasLayer
{
    public static SkillTree? Instance { get; private set; }

    private static readonly Color Gold = UiStyle.Gold, Dim = UiStyle.Dim, Bad = UiStyle.Bad, Good = UiStyle.Good;

    private Control _root = null!;
    private Label _points = null!, _detail = null!, _status = null!, _footer = null!;
    private HBoxContainer _columns = null!;
    private Button _reset = null!, _close = null!;
    private Tween? _statusTween;
    private bool _resetArmed;
    private double _resetArmedUntil;
    private bool _dirty;
    private string? _focused;

    public bool IsOpen => _root.Visible;
    public ulong ClosedFrame { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<SkillLearned>(OnLearned);
        events.Unsubscribe<SkillRefused>(OnRefused);
        events.Unsubscribe<SkillsReset>(OnReset);
        events.Unsubscribe<LevelUp>(OnLevelUp);
        Game.Instance.UnblockGameplayInput(this);
    }

    public override void _Ready()
    {
        Layer = 20;
        ProcessMode = ProcessModeEnum.Always;

        _root = new Control { Visible = false };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.5f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = UiStyle.Panel(1180);
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        var header = new HBoxContainer();
        header.AddChild(UiStyle.Label("Skills", 30, Colors.White));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _points = UiStyle.Label("", 20, Gold);
        _points.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        header.AddChild(_points);
        box.AddChild(header);
        box.AddChild(new HSeparator());

        _columns = new HBoxContainer();
        _columns.AddThemeConstantOverride("separation", 18);
        box.AddChild(_columns);

        box.AddChild(new HSeparator());
        _detail = UiStyle.Label(" ", 18, Colors.White);
        _detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.CustomMinimumSize = new Vector2(0, 78);
        box.AddChild(_detail);
        _status = UiStyle.Label(" ", 18, Dim);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_status);

        var bottom = new HBoxContainer();
        bottom.AddThemeConstantOverride("separation", 12);
        _footer = UiStyle.Label("", 16, Dim);
        _footer.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        bottom.AddChild(_footer);
        bottom.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _reset = UiStyle.Button("");
        _reset.CustomMinimumSize = new Vector2(230, 44);
        _reset.Pressed += Reset;
        _reset.FocusEntered += () => ShowDetail(null);
        bottom.AddChild(_reset);
        _close = UiStyle.Button("Close");
        _close.Pressed += Close;
        _close.FocusEntered += () => ShowDetail(null);
        bottom.AddChild(_close);
        box.AddChild(bottom);

        var events = Game.Instance.Events;
        events.Subscribe<SkillLearned>(OnLearned);
        events.Subscribe<SkillRefused>(OnRefused);
        events.Subscribe<SkillsReset>(OnReset);
        events.Subscribe<LevelUp>(OnLevelUp);
    }

    // ------------------------------------------------------------------ building

    private void Rebuild()
    {
        string? keep = _focused;
        foreach (var c in _columns.GetChildren()) { _columns.RemoveChild(c); c.QueueFree(); }

        var state = Game.Instance.Sim.State;
        int free = SkillDb.PointsFree(state);
        _points.Text = $"Level {Progression.Level(state)}    " +
                       (free == 1 ? "1 skill point" : $"{free} skill points");
        _points.Modulate = free > 0 ? Gold : Dim;

        foreach (var branch in SkillDb.Branches)
        {
            var color = Color.FromString(branch.Color, Colors.White);
            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            col.AddThemeConstantOverride("separation", 10);
            col.AddChild(UiStyle.Label(branch.Name, 22, color));
            foreach (var s in SkillDb.All.Where(s => s.Branch == branch.Id))
                col.AddChild(Node(s, color, state));
            _columns.AddChild(col);
        }

        _reset.Text = _resetArmed ? "Really reset?" : $"Reset skills ({NumberFormat.Money(SkillDb.ResetCost)})";
        _reset.AddThemeColorOverride("font_color", _resetArmed ? Bad : Dim);
        _reset.Disabled = state.Skills.Count == 0;
        UpdateFooter();

        var again = keep == null ? null : AllNodes().FirstOrDefault(b => b.GetMeta("skill").AsString() == keep);
        if (again != null) again.GrabFocus();
        else if (IsOpen && (GetViewport().GuiGetFocusOwner() is not { } owner || owner.IsQueuedForDeletion()))
            FocusBest();
    }

    private Button Node(SkillDef s, Color branchColor, GameState state)
    {
        bool learned = SkillDb.Has(state, s.Id);
        string? why = learned ? null : SkillDb.WhyNot(state, s);
        bool lockedHard = why != null && !why.StartsWith("needs a skill point") && !why.StartsWith($"needs {s.Cost} skill points");

        string cost = s.Cost == 1 ? "1 point" : $"{s.Cost} points";
        string line2 = learned ? "Learned" : why == null ? $"Learn: {cost}" : lockedHard ? Capitalize(why) : $"{cost}";
        var b = UiStyle.Button($"{s.Name}\n{line2}");
        b.CustomMinimumSize = new Vector2(265, 74);
        b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        b.AddThemeFontSizeOverride("font_size", 17);
        b.SetMeta("skill", s.Id);

        Color text = learned ? Good : why == null ? Gold : lockedHard ? new Color(1, 1, 1, 0.4f) : new Color(1, 1, 1, 0.75f);
        foreach (var key in new[] { "font_color", "font_focus_color", "font_hover_color" })
            b.AddThemeColorOverride(key, text);

        // Branch-colored left edge; brighter when learned.
        var edge = new ColorRect
        {
            Color = learned ? branchColor : branchColor with { A = why == null ? 0.7f : 0.25f },
            CustomMinimumSize = new Vector2(6, 0),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        edge.SetAnchorsPreset(Control.LayoutPreset.LeftWide);
        edge.OffsetRight = 6;
        b.AddChild(edge);

        string id = s.Id;
        b.Pressed += () => Learn(id);
        b.FocusEntered += () => { _focused = id; ShowDetail(id); };
        b.MouseEntered += () => ShowDetail(id);
        return b;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private List<Button> AllNodes() =>
        _columns.GetChildren().SelectMany(c => c.GetChildren().OfType<Button>())
            .Where(b => !b.IsQueuedForDeletion()).ToList();

    private void FocusBest()
    {
        var state = Game.Instance.Sim.State;
        var nodes = AllNodes();
        var best = nodes.FirstOrDefault(b => SkillDb.Get(b.GetMeta("skill").AsString()) is { } s && SkillDb.WhyNot(state, s) == null)
                   ?? nodes.FirstOrDefault();
        (best ?? (Control)_close).GrabFocus();
    }

    private void ShowDetail(string? id)
    {
        var s = id == null ? null : SkillDb.Get(id);
        if (s == null)
        {
            var state0 = Game.Instance.Sim.State;
            _detail.Text = "You earn a skill point every level. Levels come from challenges, orders and good felling.\n" +
                           $"Resetting gives every point back for {NumberFormat.Money(SkillDb.ResetCost)}.";
            _detail.Modulate = Dim;
            if (state0.Skills.Count == 0 && _reset.HasFocus()) _detail.Text += " (Nothing to reset yet.)";
            return;
        }
        var state = Game.Instance.Sim.State;
        var sb = new StringBuilder();
        sb.Append(s.Name).Append(" — ").Append(s.Description);
        bool learned = SkillDb.Has(state, s.Id);
        string? why = learned ? null : SkillDb.WhyNot(state, s);
        sb.Append('\n');
        if (learned) sb.Append("Learned.");
        else if (why == null) sb.Append($"Press [{InputPrompts.For("ui_accept")}] to learn it ({(s.Cost == 1 ? "1 point" : $"{s.Cost} points")}).");
        else sb.Append(Capitalize(why)).Append('.');
        _detail.Text = sb.ToString();
        _detail.Modulate = learned ? Good : why == null ? Colors.White : new Color(1, 1, 1, 0.75f);
    }

    // ------------------------------------------------------------------ actions

    private void Learn(string id)
    {
        _resetArmed = false;
        Game.Instance.Sim.Execute(new LearnSkillCommand(id));
        Game.Instance.PumpSimEvents();
    }

    private void Reset()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (!_resetArmed || now > _resetArmedUntil)
        {
            _resetArmed = true;
            _resetArmedUntil = now + 3.0;
            _dirty = true;
            return;
        }
        _resetArmed = false;
        Game.Instance.Sim.Execute(new ResetSkillsCommand());
        Game.Instance.PumpSimEvents();
        _dirty = true;
    }

    private void OnLearned(SkillLearned e)
    {
        if (!IsOpen) return;
        var s = SkillDb.Get(e.SkillId);
        ShowStatus($"{s?.Name ?? e.SkillId} learned!", Good);
        var p = PlayerController.Local;
        if (p != null) FxManager.Instance?.Play(SynthSounds.Cash, p.GlobalPosition, -8f, 1.2f);
        Rumble.Play(0.25f, 0.1f, 0.12f);
        _dirty = true;
    }

    private void OnRefused(SkillRefused e)
    {
        if (!IsOpen) return;
        ShowStatus($"Can't do that: {e.Reason}.", Bad);
        Rumble.Play(0.15f, 0f, 0.08f);
        _dirty = true;
    }

    private void OnReset(SkillsReset e)
    {
        if (!IsOpen) return;
        ShowStatus($"Skills reset. {e.Refunded} point{(e.Refunded == 1 ? "" : "s")} back to spend.", Gold);
        _dirty = true;
    }

    private void OnLevelUp(LevelUp e) { if (IsOpen) _dirty = true; }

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
        _footer.Text = $"[{InputPrompts.For("ui_accept")}] Learn    [{InputPrompts.For("ui_cancel")}] Close";

    // ------------------------------------------------------------------ open / close

    public static void Open()
    {
        var t = Instance;
        if (t == null || t.IsOpen) return;
        t._resetArmed = false;
        t._focused = null;
        t._root.Visible = true;
        t._status.Text = " ";
        Game.Instance.BlockGameplayInput(t);
        Game.Instance.SetMouseCaptured(false);
        t.Rebuild();
        t.CallDeferred(MethodName.FocusBest);
        Hints.Instance?.Complete("skills_opened");
    }

    public void Close()
    {
        if (!IsOpen) return;
        _root.Visible = false;
        ClosedFrame = Engine.GetProcessFrames();
        GetViewport().GuiReleaseFocus();
        Game.Instance.UnblockGameplayInput(this);
    }

    public static void Toggle()
    {
        if (Instance == null) return;
        if (Instance.IsOpen) Instance.Close();
        else Open();
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        if (_resetArmed && Time.GetTicksMsec() / 1000.0 > _resetArmedUntil) { _resetArmed = false; _dirty = true; }
        if (_dirty) { _dirty = false; Rebuild(); }
        UpdateFooter();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsOpen)
        {
            // Opening: works only while you're free to play (not in another menu, the console, or the pause menu).
            if (e.IsActionPressed(Actions.Skills) && !e.IsEcho() && !Game.Instance.GameplayInputBlocked && ClosedFrame != Engine.GetProcessFrames())
            {
                Open();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (e.IsActionPressed("ui_cancel") || e.IsActionPressed(Actions.Pause))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Input(InputEvent e)
    {
        // The skills key closes the tree again. Checked before the GUI, because a focused button keeps key presses.
        // D-pad up is also "skills" on a gamepad, but inside the tree it navigates, so only the key closes.
        if (IsOpen && e is InputEventKey && e.IsActionPressed(Actions.Skills) && !e.IsEcho())
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    // ------------------------------------------------------------------ console

    [ConCommand("skill.open", "Open the skill tree")]
    private static string OpenCmd() { Open(); return Instance?.IsOpen == true ? "Skill tree open." : "No skill tree."; }

    [ConCommand("skill.close", "Close the skill tree")]
    private static string CloseCmd()
    {
        if (Instance?.IsOpen != true) return "The skill tree wasn't open.";
        Instance.Close();
        return "Skill tree closed.";
    }

    [ConCommand("skill.list", "Every skill: learned (x), learnable (>), or why not")]
    private static string ListCmd()
    {
        var state = Game.Instance.Sim.State;
        var sb = new StringBuilder();
        sb.AppendLine(PointsCmd());
        foreach (var s in SkillDb.All)
        {
            bool has = SkillDb.Has(state, s.Id);
            string? why = has ? null : SkillDb.WhyNot(state, s);
            string mark = has ? "x" : why == null ? ">" : " ";
            string effects = string.Join(", ", s.Effects.Select(f => f.Add != 0 ? $"{f.Stat} +{f.Add:0.##}" : $"{f.Stat} x{f.Mult:0.##}"));
            sb.AppendLine($" {mark} {s.Id,-20} {s.Branch,-9} t{s.Tier} {s.Cost}pt  {effects}{(why != null ? $"   ({why})" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    [ConCommand("skill.points", "Skill points earned, spent and free")]
    private static string PointsCmd()
    {
        var state = Game.Instance.Sim.State;
        return $"Level {Progression.Level(state)}: {SkillDb.PointsEarned(state)} points earned, {SkillDb.PointsSpent(state)} spent, {SkillDb.PointsFree(state)} free";
    }

    [ConCommand("skill.learn", "Learn a skill with points: skill.learn <id> (see skill.list)")]
    private static string LearnCmd(string id)
    {
        string? why = null;
        void Refused(SkillRefused e) => why = e.Reason;
        Game.Instance.Events.Subscribe<SkillRefused>(Refused);
        Game.Instance.Sim.Execute(new LearnSkillCommand(id));
        Game.Instance.PumpSimEvents();
        Game.Instance.Events.Unsubscribe<SkillRefused>(Refused);
        return why != null ? $"Can't learn {id}: {why}." : $"Learned {id}. {PointsCmd()}";
    }

    [ConCommand("skill.reset", "Unlearn every skill and get the points back: skill.reset [free] (free = 1 skips the cost)")]
    private static string ResetCmd(bool free = false)
    {
        string? why = null;
        void Refused(SkillRefused e) => why = e.Reason;
        Game.Instance.Events.Subscribe<SkillRefused>(Refused);
        Game.Instance.Sim.Execute(new ResetSkillsCommand(free));
        Game.Instance.PumpSimEvents();
        Game.Instance.Events.Unsubscribe<SkillRefused>(Refused);
        return why != null ? $"Can't reset: {why}." : $"Skills reset. {PointsCmd()}";
    }
}
