using System.Globalization;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim;
using Godot;

namespace Beaver.UI;

/// <summary>
/// Under the money (top right): your level with an XP bar, and the active challenges with progress.
/// Shows notices when a challenge is done or you level up. Display only, no input.
/// </summary>
public partial class ChallengeTracker : Control
{
    private static readonly CVar<bool> Enabled = new("ui.challenges", true, "Challenge list and level under the money", CVarFlags.Archive);

    private const float Width = 300f, Top = 66f, Right = 24f;
    private static readonly Color Xp = new("7FC4F0");

    private VBoxContainer _box = null!;
    private Label _level = null!;
    private ProgressBar _xpBar = null!;
    private VBoxContainer _rows = null!;
    private double _refresh;
    private string _shownKey = "";

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        _box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(Width, 0) };
        _box.AddThemeConstantOverride("separation", 4);
        AddChild(_box);

        _level = UiStyle.Label("", 17, Xp);
        _level.HorizontalAlignment = HorizontalAlignment.Right;
        _box.AddChild(_level);
        _xpBar = Bar(Xp, 5);
        _box.AddChild(_xpBar);
        _box.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore });
        _rows = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _rows.AddThemeConstantOverride("separation", 6);
        _box.AddChild(_rows);

        var events = Game.Instance.Events;
        events.Subscribe<ChallengeCompleted>(OnCompleted);
        events.Subscribe<LevelUp>(OnLevelUp);
    }

    public override void _ExitTree()
    {
        Game.Instance.Events.Unsubscribe<ChallengeCompleted>(OnCompleted);
        Game.Instance.Events.Unsubscribe<LevelUp>(OnLevelUp);
    }

    private static ProgressBar Bar(Color fill, float height)
    {
        var bar = new ProgressBar { ShowPercentage = false, MinValue = 0, MaxValue = 1, CustomMinimumSize = new Vector2(Width, height), MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.45f), CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = fill, CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        return bar;
    }

    public override void _Process(double delta)
    {
        Visible = Enabled.Value;
        if (!Visible) return;
        _refresh -= delta;
        if (_refresh > 0) return;
        _refresh = 0.2;
        using var _ = Profiler.Measure("UI.Challenges");
        var vp = GetViewportRect().Size;
        _box.Position = new Vector2(vp.X - Width - Right, Top);
        Refresh();
    }

    private void Refresh()
    {
        var state = Game.Instance.Sim.State;
        var (level, into, needed) = ChallengeDb.LevelFor(state.Xp);
        _level.Text = $"Level {level}   {into:0}/{needed:0} XP";
        _xpBar.Value = needed > 0 ? into / needed : 0;

        var active = Progression.Active(state);
        string key = string.Join(",", active.Select(c => c.Id));
        if (key != _shownKey)
        {
            _shownKey = key;
            foreach (var child in _rows.GetChildren()) child.QueueFree();
            foreach (var c in active)
            {
                var row = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Name = c.Id };
                row.AddThemeConstantOverride("separation", 2);
                var line = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                var text = UiStyle.Label(c.Text, 16, Colors.White);
                text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                text.ClipText = true;
                line.AddChild(text);
                line.AddChild(UiStyle.Label("", 16, UiStyle.Gold));
                row.AddChild(line);
                row.AddChild(Bar(UiStyle.Good, 4));
                _rows.AddChild(row);
            }
        }
        for (int i = 0; i < active.Count && i < _rows.GetChildCount(); i++)
        {
            var c = active[i];
            var row = _rows.GetChild<VBoxContainer>(i);
            double p = Progression.ProgressOf(state, c);
            row.GetChild(0).GetChild<Label>(1).Text = $"{Count(p, c)}/{Count(c.Target, c)}";
            row.GetChild<ProgressBar>(1).Value = c.Target > 0 ? p / c.Target : 0;
        }
    }

    private static string Count(double v, ChallengeDef c) =>
        c.Stat == Stats.MoneyEarned ? NumberFormat.Money(v).Replace(".00", "") : v.ToString("0", CultureInfo.InvariantCulture);

    private void OnCompleted(ChallengeCompleted e)
    {
        var def = ChallengeDb.Get(e.ChallengeId);
        if (def == null) return;
        string reward = $"+{e.Xp:0} XP" + (e.Money > 0 ? $"   +{NumberFormat.Money(e.Money)}" : "");
        Toasts.Show("Challenge complete!", $"{def.Text}\n{reward}", UiStyle.Good);
        Beaver.Input.Rumble.Play(0.2f, 0.1f, 0.12f);
        _refresh = 0;
    }

    private void OnLevelUp(LevelUp e)
    {
        Toasts.Show($"Level {e.Level}!", "You're getting the hang of this.", Xp);
        _refresh = 0;
    }

    // ------------------------------------------------------------------ console

    [ConCommand("challenge.list", "Active challenges, progress, and what's done")]
    private static string List()
    {
        var state = Game.Instance.Sim.State;
        var sb = new StringBuilder();
        var (level, into, needed) = ChallengeDb.LevelFor(state.Xp);
        sb.AppendLine($"Level {level} ({into:0}/{needed:0} XP, {state.Xp:0} total)");
        foreach (var c in ChallengeDb.All)
        {
            bool done = state.Challenges.TryGetValue(c.Id, out var p) && p.Done;
            bool active = Progression.Active(state).Contains(c);
            string mark = done ? "x" : active ? ">" : " ";
            sb.AppendLine($" {mark} {c.Id,-13} {c.Text,-38} {(active ? $"{Progression.ProgressOf(state, c):0}/{c.Target:0}" : "")}  +{c.Xp:0} XP +{NumberFormat.Money(c.Money)}");
        }
        return sb.ToString().TrimEnd();
    }

    [ConCommand("challenge.complete", "Complete a challenge now with its rewards: challenge.complete [id] (default: first active)")]
    private static string Complete(string id = "")
    {
        Game.Instance.Sim.Execute(new CompleteChallengeCommand(id.Length == 0 ? null : id));
        Game.Instance.PumpSimEvents();
        return "Done.";
    }

    [ConCommand("challenge.stats", "Lifetime team stats the challenges count")]
    private static string StatsCmd()
    {
        var s = Game.Instance.Sim.State.Stats;
        return s.Count == 0 ? "No stats yet." : string.Join("\n", s.OrderBy(k => k.Key).Select(k => $"  {k.Key,-16} {k.Value:0.##}"));
    }

    [ConCommand("xp.give", "Give XP: xp.give <amount>")]
    private static string GiveXp(double amount)
    {
        Game.Instance.Sim.Execute(new GiveXpCommand(amount));
        Game.Instance.PumpSimEvents();
        var (level, into, needed) = ChallengeDb.LevelFor(Game.Instance.Sim.State.Xp);
        return $"Level {level} ({into:0}/{needed:0} XP)";
    }
}
