using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Godot;

namespace Beaver;

/// <summary>
/// Performance/state overlay (F3). Shows FPS, frame times, draw calls, memory, simulation
/// state and every profiler scope, so we spot performance problems the moment they appear.
/// </summary>
public partial class DebugOverlay : CanvasLayer
{
    public static readonly CVar<bool> Enabled =
        new("debug.overlay", false, "Show the performance overlay (F3)", CVarFlags.Archive);
    private static readonly CVar<float> RefreshInterval =
        new CVar<float>("debug.overlay_rate", 0.25f, "Overlay refresh interval (s)").WithRange(0.05f, 2f);

    private Label _label = null!;
    private PanelContainer _panel = null!;
    private double _timer;
    private readonly StringBuilder _sb = new();

    public override void _Ready()
    {
        Layer = 127;
        ProcessMode = ProcessModeEnum.Always;

        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0, 0, 0, 0.55f),
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6,
        });
        // Top-left: the top-right corner belongs to the game HUD (money).
        _panel.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        _panel.Position = new Vector2(12, 12);
        AddChild(_panel);

        _label = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _label.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "Consolas", "DejaVu Sans Mono", "Menlo", "monospace" } });
        _label.AddThemeFontSizeOverride("font_size", 13);
        _panel.AddChild(_label);

        Enabled.Changed += () => _panel.Visible = Enabled.Value;
        _panel.Visible = Enabled.Value;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e.IsActionPressed(Actions.OverlayToggle))
        {
            Enabled.Value = !Enabled.Value;
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (!Enabled.Value) return;
        _timer += delta / Mathf.Max(Engine.TimeScale, 0.0001);
        if (_timer < RefreshInterval.Value) return;
        _timer = 0;

        var game = Game.Instance;
        var sim = game.Sim;
        _sb.Clear();
        double fps = Engine.GetFramesPerSecond();
        _sb.Append($"FPS {fps,4:0}   frame {1000.0 / Mathf.Max(fps, 1):0.0}ms\n");
        _sb.Append($"game code {Profiler.TotalTopLevelAvgMs,6:0.000}ms  (budget {1000.0 / Mathf.Max(fps, 1):0.0}ms)\n");
        _sb.Append($"engine process {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000,5:0.0}ms  physics {Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000,5:0.0}ms (incl. engine waits)\n");
        _sb.Append($"draws {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame),5:0}  objects {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame),5:0}  tris {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame) / 1000.0,7:0.0}k\n");
        _sb.Append($"nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount),5:0}  vram {Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0,6:0}MB  managed {System.GC.GetTotalMemory(false) / 1048576.0:0.0}MB\n");
        _sb.Append($"sim tick {sim.State.Tick} @ {sim.TickRate}/s{(sim.Paused ? " PAUSED" : "")}  timescale {Engine.TimeScale}\n");
        _sb.Append($"money ${NumberFormat.Format(sim.State.Money)}");
        foreach (var (id, amount) in sim.State.Resources.OrderBy(r => r.Key)) _sb.Append($"  {id} {NumberFormat.Format(amount)}");
        _sb.Append('\n');
        var devices = InputDevices.Instance;
        _sb.Append($"input {(devices.Kind == InputDeviceKind.Gamepad ? $"Gamepad ({devices.Family})" : "Keyboard/Mouse")}\n");

        if (Profiler.Entries.Count > 0)
        {
            _sb.Append("── profiler (avg / peak ms) ──\n");
            foreach (var e in Profiler.Entries.OrderByDescending(e => e.AvgMs).Take(12))
                _sb.Append($"{e.Name,-22} {e.AvgMs,7:0.000} {e.PeakMs,7:0.000}\n");
        }
        _label.Text = _sb.ToString().TrimEnd();
    }
}
