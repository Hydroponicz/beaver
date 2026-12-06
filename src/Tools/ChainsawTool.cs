using System.Linq;
using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>
/// The chainsaw (bought once at the Tool Shed). No swings: hold the tool button and it cuts
/// continuously, sending a thin saw pass to the sim several times a second. Its big job is limbing:
/// hold the button next to a felled log and it rips off every branch within reach, so you just walk
/// along the log. A log that still has branches is never sawn by accident: the trigger only limbs it
/// (hold Aim too to saw through anyway); once it's limbed, the trigger bucks it.
/// Placeholder model and synthesized engine sound.
/// </summary>
public partial class ChainsawTool : Node3D, IChopTool
{
    private static readonly CVar<float> Reach = new CVar<float>("saw.reach", 2.0f, "How far the chainsaw reaches from your chest (m)").WithRange(0.5f, 10f);
    private static readonly CVar<float> Rate = new CVar<float>("saw.rate", 0.2f, "How fast the chain cuts into a trunk (m/s, before wood hardness)", CVarFlags.Cheat).WithRange(0.01f, 10f);
    private static readonly CVar<float> Interval = new CVar<float>("saw.interval", 0.08f, "Seconds between saw passes sent to the sim").WithRange(0.02f, 1f);
    private static readonly CVar<float> LimbRadius = new CVar<float>("saw.limb_radius", 2.4f, "Branches this close to you (m) get stripped while you hold the button").WithRange(0.2f, 6f);
    private static readonly CVar<float> LimbInterval = new CVar<float>("saw.limb_interval", 0.07f, "Seconds between branches cut while limbing").WithRange(0.01f, 2f);
    private static readonly CVar<bool> ProtectUnlimbed = new("saw.protect_unlimbed", true, "A log that still has branches is only limbed, never sawn, unless you hold Aim (RMB / L2) too");
    private static readonly CVar<float> Settle = new CVar<float>("saw.settle", 0.25f, "Hold your aim on one spot this long (s) before the chain bites the trunk, so walking along a log while limbing doesn't score it").WithRange(0f, 2f);
    private static readonly CVar<float> MoveCutting = new CVar<float>("saw.move_cut", 0.6f, "Movement speed while sawing a trunk").WithRange(0f, 1f);
    private static readonly CVar<float> MoveLimbing = new CVar<float>("saw.move_limb", 1f, "Movement speed while limbing").WithRange(0f, 1f);
    private static readonly CVar<float> Shake = new CVar<float>("saw.shake", 0.05f, "Camera shake per saw pass").WithRange(0f, 1f);
    private static readonly CVar<float> RumbleStrength = new CVar<float>("saw.rumble", 0.5f, "Rumble while cutting").WithRange(0f, 1f);
    private static readonly CVar<float> Volume = new CVar<float>("saw.volume", -9f, "Engine volume (dB)", CVarFlags.Archive).WithRange(-60f, 12f);
    private static readonly CVar<bool> Sound = new("saw.sound", true, "Engine sound");
    private static readonly CVar<float> AssistMouse = new CVar<float>("saw.assist_mouse", 0.12f, "Aim assist radius with mouse (m)", CVarFlags.Archive).WithRange(0f, 1f);
    private static readonly CVar<float> AssistPad = new CVar<float>("saw.assist_pad", 0.4f, "Aim assist radius with gamepad (m)", CVarFlags.Archive).WithRange(0f, 1.5f);

    /// <summary>Cut speed multiplier from upgrades (Sharper Chain).</summary>
    public static float SpeedNow => Game.Instance == null ? 1f : (float)UpgradeDb.Stat(Game.Instance.Sim.State, "saw_speed") * Skill("saw_speed");
    private static float Skill(string stat) => Game.Instance == null ? 1f : (float)SkillDb.Mult(Game.Instance.Sim.State, stat);

    public enum Mode { Idle, Revving, Cutting, Limbing }

    private PlayerController _player = null!;
    private Node3D _model = null!;
    private Node3D _chain = null!;
    private MeshInstance3D _marker = null!;
    private AudioStreamPlayer3D _engine = null!;
    private float _passTimer, _limbTimer, _pitch = 0.8f, _jitter;
    private bool _equipped;
    private bool _testHold, _testPrecise;
    private int _aimTree = -1;
    private float _aimHeight, _aimSteady;

    public string ToolName => "Chainsaw";
    public ChopTarget? Target { get; private set; }
    public Mode Current { get; private set; } = Mode.Idle;
    /// <summary>The branch auto-limbing would cut next (for the prompt), if any.</summary>
    public (int Tree, int Branch, Vector3 At)? NextBranch { get; private set; }

    public bool Equipped
    {
        get => _equipped;
        set
        {
            if (_equipped == value) return;
            _equipped = value;
            Visible = value;
            if (!value)
            {
                Target = null;
                NextBranch = null;
                Current = Mode.Idle;
                _testHold = false;
                if (_marker != null) _marker.Visible = false;
                _engine?.Stop();
            }
            else if (Sound.Value) _engine?.Play();
        }
    }

    public override void _Ready()
    {
        _player = GetParent<PlayerController>();
        Visible = _equipped;
        BuildModel();
        _marker = new MeshInstance3D
        {
            Name = "AimMarker",
            Mesh = new BoxMesh { Size = new Vector3(0.22f, 0.006f, 0.02f) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(1f, 0.55f, 0.15f, 0.9f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                NoDepthTest = true,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            TopLevel = true,
            Visible = false,
        };
        AddChild(_marker);
        _engine = new AudioStreamPlayer3D { Name = "Engine", Stream = SynthSounds.EngineLoop, VolumeDb = Volume.Value, UnitSize = 6f, MaxDistance = 60f };
        _model.AddChild(_engine);
    }

    private void BuildModel()
    {
        _model = new Node3D { Name = "Model", Position = new Vector3(0.32f, 1.0f, -0.28f) };
        AddChild(_model);
        var body = new StandardMaterial3D { AlbedoColor = new Color("F07A1A"), Roughness = 0.7f };
        var dark = new StandardMaterial3D { AlbedoColor = new Color("2B2B2E"), Roughness = 0.8f };
        var bar = new StandardMaterial3D { AlbedoColor = new Color("A9ADB3"), Roughness = 0.35f, Metallic = 0.7f };
        _model.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.16f, 0.2f, 0.32f) }, MaterialOverride = body });
        _model.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.03f, 0.03f, 0.2f) }, Position = new Vector3(0, 0.14f, 0.02f), MaterialOverride = dark }); // top handle
        _model.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.1f, 0.12f) }, Position = new Vector3(0, -0.02f, 0.2f), MaterialOverride = dark }); // rear grip
        _chain = new Node3D { Name = "Bar", Position = new Vector3(0, -0.03f, -0.16f) };
        _model.AddChild(_chain);
        _chain.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.02f, 0.07f, 0.55f) }, Position = new Vector3(0, 0, -0.27f), MaterialOverride = bar });
    }

    public string PromptText()
    {
        string button = $"[{InputPrompts.For(Actions.Primary)}]";
        string both = $"[{InputPrompts.For(Actions.Secondary)}]+{button}";
        if (Target is { IsBranch: true }) return $"{button} Cut branch";
        if (Target is { } t && IsLyingLog(t))
        {
            int left = BranchesLeft(t);
            if (left > 0 && ProtectUnlimbed.Value)
            {
                string branches = left == 1 ? "1 branch left" : $"{left} branches left";
                string strip = NextBranch != null ? $"{button} Strip branches ({branches})" : $"Walk along the log: {branches}";
                return $"{strip}    {both} Saw through";
            }
            return $"{button} Saw through";
        }
        if (Target != null) return $"{button} Saw";
        if (NextBranch != null) return $"{button} Strip branches";
        return "";
    }

    private static bool IsLyingLog(ChopTarget t) => TreeManager.Instance?.Data(t.TreeId) is { State: TreeState.Felled };

    /// <summary>Uncut branches on the log piece you're aiming at (0 for standing trees and stumps).</summary>
    private static int BranchesLeft(ChopTarget t)
    {
        var tree = TreeManager.Instance?.Data(t.TreeId);
        if (tree == null || tree.State != TreeState.Felled) return 0;
        var piece = tree.Pieces.Find(p => p.Start == t.PieceStart);
        if (piece == null || piece.IsStump) return 0;
        return tree.BranchesOn(piece).Count();
    }

    public override void _Process(double delta)
    {
        if (!_equipped) return;
        using var _ = Profiler.Measure("Tools.Chainsaw");
        float dt = (float)delta;
        bool blocked = Game.Instance.GameplayInputBlocked;
        bool canUse = !blocked && !_player.InVehicle && !_player.Dragger.IsDragging && !_player.Knockdown.IsDown;
        bool held = canUse && (_testHold || Godot.Input.IsActionPressed(Actions.Primary)
                    && (Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Captured || InputDevices.Instance.Kind == InputDeviceKind.Gamepad));

        UpdateTarget(blocked);
        NextBranch = canUse ? FindBranch() : null;

        // Limbing never touches the trunk: a log that still has branches only gets limbed. Hold Aim as
        // well to saw through it anyway. Once it's limbed, the trigger saws through it (bucking).
        bool precise = _testPrecise || Godot.Input.IsActionPressed(Actions.Secondary);
        bool trunkLocked = Target is { IsBranch: false } aim && ProtectUnlimbed.Value && !precise && BranchesLeft(aim) > 0;
        _marker.Visible = _marker.Visible && !trunkLocked;

        Mode mode = Mode.Idle;
        if (held)
        {
            if (Target is { IsBranch: true }) mode = Mode.Limbing;
            else if (Target == null || trunkLocked) mode = NextBranch != null ? Mode.Limbing : Mode.Revving;
            else mode = Mode.Cutting;
        }
        Current = mode;

        _player.FaceCamera = mode is Mode.Cutting or Mode.Limbing;
        _player.SpeedMultiplier = mode switch { Mode.Cutting => MoveCutting.Value, Mode.Limbing => MoveLimbing.Value, _ => 1f };

        TrackAim(dt);
        if (mode == Mode.Cutting && _aimSteady < Settle.Value) mode = Current = Mode.Revving;
        if (mode == Mode.Cutting) Cut(dt); else _passTimer = 0;
        if (mode == Mode.Limbing) Limb(dt); else _limbTimer = 0;

        Animate(dt, mode);
    }

    private void UpdateTarget(bool blocked)
    {
        var cam = _player.Rig.Camera;
        float assist = (InputDevices.Instance.Kind == InputDeviceKind.Gamepad ? AssistPad.Value : AssistMouse.Value) * Skill("aim_assist");
        Target = blocked ? null : ChopTargeting.Find(cam, _player.Chest, Reach.Value, assist, _player.GetRid());
        if (Target is { IsBranch: false } t)
        {
            _marker.Visible = true;
            // A thin line across the trunk where the chain will bite.
            var frame = t.Frame;
            var axis = frame.Basis.Y.Normalized();
            var side = axis.Cross(t.Normal).Normalized();
            _marker.GlobalTransform = new Transform3D(new Basis(side, t.Normal, side.Cross(t.Normal)), t.Point + t.Normal * 0.01f);
        }
        else _marker.Visible = false;
    }

    /// <summary>How long the aim has stayed on the same spot of the same trunk.</summary>
    private void TrackAim(float dt)
    {
        if (Target is { IsBranch: false } t && t.TreeId == _aimTree && Mathf.Abs(t.Height - _aimHeight) < 0.3f) _aimSteady += dt;
        else
        {
            _aimSteady = 0;
            _aimTree = Target is { IsBranch: false } n ? n.TreeId : -1;
            _aimHeight = Target?.Height ?? 0;
        }
    }

    /// <summary>One thin saw pass every saw.interval while held on a trunk.</summary>
    private void Cut(float dt)
    {
        _passTimer -= dt;
        if (_passTimer > 0 || Target is not { } t) return;
        float interval = Interval.Value;
        // Slow frames: fold the passes we owe into one command, so the saw cuts at the same speed at any
        // frame rate (capped, so a long hitch doesn't saw through in one go).
        int passes = Mathf.Clamp(Mathf.CeilToInt(-_passTimer / interval + 0.0001f), 1, 4);
        _passTimer += passes * interval;
        if (_passTimer < 0) _passTimer = 0;
        float power = passes * Rate.Value * interval / Mathf.Max(0.0001f, ChopRules.Bite.Value) * SpeedNow;
        Game.Instance.Sim.Execute(new ChopCommand(t.TreeId, t.Height, t.Angle, power, Saw: true));
        Game.Instance.PumpSimEvents();
        CameraRig.Current?.AddTrauma(Shake.Value);
        Rumble.Play(0.3f * RumbleStrength.Value, 0.15f * RumbleStrength.Value, interval * 1.5f);
    }

    private void Limb(float dt)
    {
        _limbTimer -= dt;
        if (_limbTimer > 0) return;
        _limbTimer = LimbInterval.Value / Mathf.Max(0.1f, Skill("saw_limb_speed"));
        (int Tree, int Branch, Vector3 At)? cut = Target is { IsBranch: true } t ? (t.TreeId, t.Branch, t.Point) : NextBranch;
        if (cut is not { } c) return;
        Game.Instance.Sim.Execute(new LimbCommand(c.Tree, c.Branch));
        Game.Instance.PumpSimEvents();
        CameraRig.Current?.AddTrauma(Shake.Value * 2f);
        Rumble.Play(0.25f * RumbleStrength.Value, 0.35f * RumbleStrength.Value, 0.08f);
    }

    /// <summary>
    /// The nearest uncut branch on a lying log within saw.limb_radius of you, in front of you.
    /// Measured to where the branch leaves the trunk (that's where the chain cuts).
    /// </summary>
    private (int Tree, int Branch, Vector3 At)? FindBranch()
    {
        var trees = TreeManager.Instance;
        if (trees == null) return null;
        var me = _player.GlobalPosition + Vector3.Up * 0.6f;
        var forward = -_player.Rig.Camera.GlobalBasis.Z;
        forward.Y = 0;
        forward = forward.LengthSquared() > 1e-4f ? forward.Normalized() : Vector3.Forward;
        float radius = LimbRadius.Value * Skill("saw_limb_reach"), best = float.MaxValue;
        (int, int, Vector3)? found = null;
        foreach (var piece in trees.Pieces)
        {
            if (!IsInstanceValid(piece) || piece.Joint != null || !piece.HasBranches) continue;
            // Cheap reject: the whole log is far away.
            float half = (piece.Span.End - piece.Span.Start) * piece.BandHeight * 0.5f + radius + 4f;
            if (piece.GlobalPosition.DistanceSquaredTo(me) > half * half * 4f) continue;
            var tree = trees.Data(piece.TreeId);
            if (tree == null || tree.State != TreeState.Felled) continue;
            var xf = piece.GlobalTransform;
            foreach (var b in tree.BranchesOn(piece.Span))
            {
                var at = xf * BranchMeshBuilder.BasePoint(tree, b);
                var to = at - me;
                float d = to.Length();
                if (d > radius) continue;
                var flat = new Vector3(to.X, 0, to.Z);
                // In front or beside you, not behind (so walking along a log strips ahead of you).
                if (flat.LengthSquared() > 0.09f && flat.Normalized().Dot(forward) < -0.2f) continue;
                if (d < best) { best = d; found = (tree.Id, b.Index, at); }
            }
        }
        return found;
    }

    private void Animate(float dt, Mode mode)
    {
        float targetPitch = mode switch { Mode.Cutting => 1.05f, Mode.Limbing => 1.2f, Mode.Revving => 1.3f, _ => 0.8f };
        _pitch = Mathf.Lerp(_pitch, targetPitch, 1f - Mathf.Exp(-(targetPitch > _pitch ? 10f : 4f) * dt));
        _jitter = mode == Mode.Cutting ? (float)GD.RandRange(-0.04, 0.04) : 0f; // bogging down in the wood
        _engine.PitchScale = Mathf.Max(0.1f, _pitch + _jitter);
        _engine.VolumeDb = Volume.Value + (mode == Mode.Idle ? -4f : 0f);
        if (Sound.Value && !_engine.Playing) _engine.Play();
        if (!Sound.Value && _engine.Playing) _engine.Stop();

        // Raise the saw toward the cut while working; a little vibration always (the engine is running).
        float lift = mode is Mode.Cutting or Mode.Limbing ? 1f : 0f;
        var rest = new Vector3(0.32f, 1.0f, -0.28f);
        var work = new Vector3(0.22f, 1.05f, -0.5f);
        var shake = new Vector3((float)GD.RandRange(-1, 1), (float)GD.RandRange(-1, 1), 0) * (mode == Mode.Idle ? 0.003f : 0.008f);
        _model.Position = _model.Position.Lerp(rest.Lerp(work, lift), 1f - Mathf.Exp(-12f * dt)) + shake;
        float tilt = mode == Mode.Cutting ? -0.35f : mode == Mode.Limbing ? -0.2f : 0.15f;
        _model.Rotation = new Vector3(Mathf.Lerp(_model.Rotation.X, tilt, 1f - Mathf.Exp(-10f * dt)), 0, 0);
    }

    // ------------------------------------------------------------------ console

    [ConCommand("saw.hold", "Hold the chainsaw trigger without input (testing): saw.hold [1|0]")]
    private static string HoldCmd(bool on = true)
    {
        var saw = PlayerController.Local?.Saw;
        if (saw == null) return "No player.";
        if (!saw.Equipped) return "The chainsaw isn't in your hands (tool.equip chainsaw).";
        saw._testHold = on;
        return on ? "Holding the trigger." : "Released.";
    }

    [ConCommand("saw.aim", "Hold Aim without input (testing: lets the saw cut logs that still have branches): saw.aim [1|0]")]
    private static string AimCmd(bool on = true)
    {
        var saw = PlayerController.Local?.Saw;
        if (saw == null) return "No player.";
        saw._testPrecise = on;
        return on ? "Holding Aim." : "Released Aim.";
    }

    [ConCommand("saw.status", "What the chainsaw is doing and aiming at")]
    private static string StatusCmd()
    {
        var saw = PlayerController.Local?.Saw;
        if (saw == null) return "No player.";
        string target = saw.Target is { } t ? $"tree #{t.TreeId} {(t.IsBranch ? $"branch {t.Branch}" : $"h={t.Height:0.00}m, {BranchesLeft(t)} branches left on that log")}" : "none";
        string branch = saw.NextBranch is { } b ? $"tree #{b.Tree} branch {b.Branch} at {b.At:F1}" : "none in reach";
        float power = Rate.Value * Interval.Value / ChopRules.Bite.Value * SpeedNow;
        return $"equipped={saw.Equipped} mode={saw.Current} target={target}\nnext branch: {branch}\n" +
               $"cut speed {Rate.Value * SpeedNow:0.00} m/s ({power:0.00} axe-bites per {Interval.Value:0.00}s pass), chain x{SpeedNow:0.##}";
    }
}
