using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>
/// The starting axe. Hold the tool button to keep swinging. Each swing: windup → strike →
/// contact (hit-stop) → recover. The hit is decided at contact, so you can adjust aim during
/// the windup. Placeholder model until we have the Meshy axe and character animations.
/// </summary>
public partial class AxeTool : Node3D, IChopTool
{
    private static readonly CVar<float> Windup = new CVar<float>("axe.windup", 0.16f, "Swing windup time (s)").WithRange(0.01f, 2f);
    private static readonly CVar<float> Strike = new CVar<float>("axe.strike", 0.07f, "Swing strike time (s)").WithRange(0.01f, 1f);
    private static readonly CVar<float> Recover = new CVar<float>("axe.recover", 0.2f, "Recovery after contact (s)").WithRange(0.01f, 2f);
    private static readonly CVar<float> HitStop = new CVar<float>("axe.hitstop", 0.075f, "Freeze on impact (s) — the 'weight' of a hit").WithRange(0f, 0.5f);
    private static readonly CVar<bool> HitStopGlobal = new("axe.hitstop_global", false, "Freeze the whole world on impact instead of just the swing (single-player only)");
    private static readonly CVar<float> Reach = new CVar<float>("axe.reach", 2.3f, "How far the axe reaches from your chest (m)").WithRange(0.5f, 10f);
    private static readonly CVar<float> Power = new CVar<float>("axe.power", 0.5f, "Axe power multiplier (upgrades)", CVarFlags.Cheat).WithRange(0.1f, 50f);
    /// <summary>Chop power with upgrades (axe.power stays as a cheat/tuning multiplier on top).</summary>
    public static float PowerNow => Power.Value * Stat("axe_power");
    /// <summary>Swing speed multiplier from upgrades (divides windup, strike and recovery).</summary>
    public static float SwingSpeed => Mathf.Max(0.1f, Stat("swing_speed"));
    private static float Skill(string stat) => Game.Instance == null ? 1f : (float)Beaver.Sim.SkillDb.Mult(Game.Instance.Sim.State, stat);
    private static float Stat(string id) => Game.Instance == null ? 1f : (float)Beaver.Sim.UpgradeDb.Stat(Game.Instance.Sim.State, id);

    private static readonly CVar<bool> HoldToSwing = new("axe.hold_to_swing", false, "Keep swinging while the button is held (off: one press = one swing)");
    private static readonly CVar<float> SwingBuffer = new CVar<float>("axe.buffer", 0.35f, "A press this long (s) before the swing can start still counts, so quick tapping chains swings").WithRange(0f, 1f);
    private static readonly CVar<float> MoveWhileSwinging = new CVar<float>("axe.move_mult", 0.45f, "Movement speed while swinging").WithRange(0f, 1f);
    private static readonly CVar<float> AssistMouse = new CVar<float>("axe.assist_mouse", 0.08f, "Aim assist radius with mouse (m)", CVarFlags.Archive).WithRange(0f, 1f);
    private static readonly CVar<float> AssistPad = new CVar<float>("axe.assist_pad", 0.35f, "Aim assist radius with gamepad (m)", CVarFlags.Archive).WithRange(0f, 1.5f);
    private static readonly CVar<float> HitShake = new CVar<float>("axe.shake", 0.32f, "Camera shake per hit").WithRange(0f, 1f);
    private static readonly CVar<float> HitFovKick = new CVar<float>("axe.fov_kick", -1.8f, "FOV punch per hit (degrees)").WithRange(-15f, 15f);
    private static readonly CVar<float> RumbleStrength = new CVar<float>("axe.rumble", 0.7f, "Rumble per hit").WithRange(0f, 1f);

    private enum Phase { Idle, Windup, Strike, Stuck, Recover }

    // Poses as (pitch, yaw, roll) in degrees for the pivot. The axe points along -Z.
    private static readonly Vector3 IdlePose = new(-62f, -12f, 0f);
    private static readonly Vector3 RaisedPose = new(18f, -105f, -25f);
    private static readonly Vector3 ContactPose = new(-6f, 12f, 0f);
    private static readonly Vector3 FollowPose = new(-18f, 55f, 10f);

    private PlayerController _player = null!;
    private Node3D _pivot = null!;
    private MeshInstance3D _marker = null!;
    private Phase _phase = Phase.Idle;
    private float _timer;
    private Quaternion _from, _to;
    private bool _hitThisSwing;
    private double _globalHitstopUntil;
    private double _pressedAt = -1;
    private bool _recoverRaised;

    public ChopTarget? Target { get; private set; }
    public string ToolName => "Axe";

    private bool _equipped = true;
    /// <summary>False while another tool (the chainsaw) is out: hidden, no target, no swinging.</summary>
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
                if (_marker != null) _marker.Visible = false;
                if (_phase != Phase.Idle && _pivot != null) Begin(Phase.Idle, Pose(IdlePose));
                if (_pivot != null) _pivot.Quaternion = Pose(IdlePose);
                _phase = Phase.Idle;
            }
        }
    }

    public string PromptText()
    {
        if (Target is not { } t) return "";
        return $"[{InputPrompts.For(Actions.Primary)}] {(t.IsBranch ? "Limb" : "Chop")}";
    }

    public override void _Ready()
    {
        _player = GetParent<PlayerController>();
        _pivot = new Node3D { Name = "Pivot", Position = new Vector3(0.3f, 1.3f, -0.05f) };
        AddChild(_pivot);
        BuildModel();
        _pivot.Quaternion = Pose(IdlePose);

        _marker = new MeshInstance3D
        {
            Name = "AimMarker",
            Mesh = new CylinderMesh { TopRadius = 0.035f, BottomRadius = 0.035f, Height = 0.006f, RadialSegments = 12 },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(1f, 0.85f, 0.3f, 0.9f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                NoDepthTest = true,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            TopLevel = true,
            Visible = false,
        };
        AddChild(_marker);
    }

    private void BuildModel()
    {
        var handle = new StandardMaterial3D { AlbedoColor = new Color("A87B4F"), Roughness = 1f };
        var head = new StandardMaterial3D { AlbedoColor = new Color("3A3A40"), Roughness = 0.6f, Metallic = 0.4f };
        var edge = new StandardMaterial3D { AlbedoColor = new Color("C9CCD1"), Roughness = 0.3f, Metallic = 0.8f };
        _pivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.04f, 0.04f, 0.8f) }, Position = new Vector3(0, 0, -0.38f), MaterialOverride = handle });
        _pivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.16f, 0.11f, 0.05f) }, Position = new Vector3(-0.05f, 0, -0.74f), MaterialOverride = head });
        _pivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.03f, 0.15f, 0.052f) }, Position = new Vector3(-0.14f, 0, -0.74f), MaterialOverride = edge });
    }

    private static Quaternion Pose(Vector3 degrees) =>
        Basis.FromEuler(new Vector3(Mathf.DegToRad(degrees.X), Mathf.DegToRad(degrees.Y), Mathf.DegToRad(degrees.Z))).GetRotationQuaternion();

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (!_equipped) return;
        bool blocked = Game.Instance.GameplayInputBlocked;
        bool canSwing = !blocked && !_player.InVehicle && !_player.Dragger.IsDragging && !_player.Knockdown.IsDown
                        && (Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Captured || InputDevices.Instance.Kind == InputDeviceKind.Gamepad);
        // One press = one swing. A press during the current swing is remembered briefly (input buffer),
        // so tapping in rhythm chains swings without waiting for the axe to come back to rest.
        double now = Time.GetTicksMsec() / 1000.0;
        if (canSwing && Godot.Input.IsActionJustPressed(Actions.Primary)) _pressedAt = now;
        if (!canSwing) _pressedAt = -1;
        bool wantSwing = canSwing && (HoldToSwing.Value && Godot.Input.IsActionPressed(Actions.Primary)
                                      || _pressedAt >= 0 && now - _pressedAt <= SwingBuffer.Value);

        UpdateTarget();

        if (_globalHitstopUntil > 0 && Time.GetTicksMsec() / 1000.0 >= _globalHitstopUntil)
        {
            Engine.TimeScale = 1.0;
            _globalHitstopUntil = 0;
        }

        switch (_phase)
        {
            case Phase.Idle:
                _player.FaceCamera = false;
                _player.SpeedMultiplier = 1f;
                if (wantSwing) { _pressedAt = -1; Begin(Phase.Windup, Pose(RaisedPose)); }
                break;

            case Phase.Windup:
                if (Advance(dt, Windup.Value / SwingSpeed, EaseOut)) Begin(Phase.Strike, Pose(ContactPose));
                break;

            case Phase.Strike:
                if (Advance(dt, Strike.Value / SwingSpeed, EaseIn)) Contact();
                break;

            case Phase.Stuck:
                // Hit-stop: the blade sits in the wood for a moment. Uses real time.
                _timer += (float)(delta / Mathf.Max(Engine.TimeScale, 0.0001));
                if (_timer >= HitStop.Value)
                {
                    _recoverRaised = wantSwing;
                    Begin(Phase.Recover, Pose(wantSwing ? RaisedPose : IdlePose));
                }
                break;

            case Phase.Recover:
                float recover = (_hitThisSwing ? Recover.Value : Recover.Value * 1.4f) / SwingSpeed;
                if (Advance(dt, recover, EaseInOut))
                {
                    if (wantSwing && _recoverRaised) { _pressedAt = -1; Begin(Phase.Strike, Pose(ContactPose)); } // chained swing: already raised
                    else if (wantSwing) { _pressedAt = -1; Begin(Phase.Windup, Pose(RaisedPose)); }   // pressed late: raise it first
                    else Begin(Phase.Idle, Pose(IdlePose));
                }
                break;
        }
    }

    private void UpdateTarget()
    {
        var cam = _player.Rig.Camera;
        float assist = (InputDevices.Instance.Kind == InputDeviceKind.Gamepad ? AssistPad.Value : AssistMouse.Value) * Skill("aim_assist");
        Target = Game.Instance.GameplayInputBlocked || _player.InVehicle ? null : ChopTargeting.Find(cam, _player.Chest, Reach.Value, assist, _player.GetRid());
        if (Target is { } t)
        {
            _marker.Visible = true;
            var up = t.Normal;
            var x = up.Cross(Vector3.Up).LengthSquared() > 1e-4f ? up.Cross(Vector3.Up).Normalized() : Vector3.Right;
            _marker.GlobalTransform = new Transform3D(new Basis(x, up, x.Cross(up)), t.Point + t.Normal * 0.01f);
        }
        else _marker.Visible = false;
    }

    private void Begin(Phase phase, Quaternion to)
    {
        _phase = phase;
        _timer = 0;
        _from = _pivot.Quaternion;
        _to = to;
        if (phase == Phase.Windup || phase == Phase.Strike)
        {
            _player.FaceCamera = true;
            _player.SpeedMultiplier = MoveWhileSwinging.Value;
        }
        if (phase == Phase.Windup) _hitThisSwing = false;
    }

    private bool Advance(float dt, float duration, System.Func<float, float> ease)
    {
        _timer += dt;
        float t = Mathf.Clamp(_timer / duration, 0f, 1f);
        _pivot.Quaternion = _from.Slerp(_to, ease(t));
        return t >= 1f;
    }

    private void Contact()
    {
        var target = Target;
        if (target is { } t)
        {
            _hitThisSwing = true;
            ISimCommand cmd = t.IsBranch ? new LimbCommand(t.TreeId, t.Branch) : new ChopCommand(t.TreeId, t.Height, t.Angle, PowerNow);
            Game.Instance.Sim.Execute(cmd, Simulation.LocalPlayerId);
            Game.Instance.PumpSimEvents(); // visuals/sound react this frame
            LocalFeedback(t);
            Begin(Phase.Stuck, _pivot.Quaternion);
        }
        else
        {
            FxManager.Instance?.Whoosh(_pivot.GlobalPosition);
            _recoverRaised = false;
            Begin(Phase.Recover, Pose(FollowPose));
        }
    }

    /// <summary>Feedback only the swinging player feels (others see chips/wobble via events).</summary>
    private void LocalFeedback(ChopTarget t)
    {
        if (t.IsBranch)
        {
            // Lighter, snappier than a trunk hit: limbing is about rhythm.
            CameraRig.Current?.AddTrauma(HitShake.Value * 0.6f);
            CameraRig.Current?.KickFov(HitFovKick.Value * 0.6f);
            Rumble.Play(0.25f * RumbleStrength.Value, 0.3f * RumbleStrength.Value, 0.08f);
            return;
        }
        var lastHit = LastLocalHit;
        float quality = lastHit?.Quality == HitQuality.Normal ? 1f : 1.4f;
        CameraRig.Current?.AddTrauma(HitShake.Value * quality);
        CameraRig.Current?.KickFov(HitFovKick.Value * quality);
        Rumble.Play(0.35f * RumbleStrength.Value * quality, 0.55f * RumbleStrength.Value * quality, 0.11f);

        if (lastHit?.Quality == HitQuality.Clean) UI.Hud.Instance?.Callout("Clean!", new Color("8FDC6A"), 0.6f);
        else if (lastHit?.Quality == HitQuality.BackCut) UI.Hud.Instance?.Callout("Back cut!", new Color("6FC3FF"), 0.8f);

        if (HitStopGlobal.Value && HitStop.Value > 0)
        {
            Engine.TimeScale = 0.05;
            _globalHitstopUntil = Time.GetTicksMsec() / 1000.0 + HitStop.Value;
        }
    }

    /// <summary>The most recent TreeHit by the local player (set via the event bus).</summary>
    public static TreeHit? LastLocalHit { get; private set; }

    public override void _EnterTree() => Game.Instance.Events.Subscribe<TreeHit>(OnTreeHit);
    public override void _ExitTree() => Game.Instance.Events.Unsubscribe<TreeHit>(OnTreeHit);

    private static void OnTreeHit(TreeHit hit)
    {
        if (hit.PlayerId == Simulation.LocalPlayerId) LastLocalHit = hit;
    }

    private static float EaseOut(float t) => 1f - (1f - t) * (1f - t);
    private static float EaseIn(float t) => t * t * t;
    private static float EaseInOut(float t) => t < 0.5f ? 2f * t * t : 1f - Mathf.Pow(-2f * t + 2f, 2f) / 2f;

    // ------------------------------------------------------------------ console

    [ConCommand("axe.debug", "Show what the axe is aiming at and why")]
    private static string DebugCmd()
    {
        var p = PlayerController.Local;
        if (p == null) return "No player.";
        var cam = p.Rig.Camera;
        var from = cam.GlobalPosition;
        var dir = -cam.GlobalBasis.Z;
        var query = PhysicsRayQueryParameters3D.Create(from, from + dir * 20f, uint.MaxValue, new Godot.Collections.Array<Rid> { p.GetRid() });
        var hit = cam.GetWorld3D().DirectSpaceState.IntersectRay(query);
        string ray = hit.Count == 0 ? "ray hits nothing within 20m"
            : $"ray hits {hit["collider"].AsGodotObject()} at {hit["position"].AsVector3():F2} (dist from chest {hit["position"].AsVector3().DistanceTo(p.Chest):0.00}m, reach {Reach.Value}m)";
        var t = p.Axe.Target;
        return $"camera {from:F2} dir {dir:F2}\nplayer {p.GlobalPosition:F2}\n{ray}\ntarget: {(t is { } tt ? $"tree #{tt.TreeId} piece {tt.PieceStart} {(tt.IsBranch ? $"branch {tt.Branch}" : $"h={tt.Height:0.00} angle={Mathf.RadToDeg(tt.Angle):0}°")}" : "none")}";
    }

    [ConCommand("axe.swing", "Swing once (for testing without input)")]
    private static string SwingCmd()
    {
        var axe = PlayerController.Local?.Axe;
        if (axe == null) return "No player.";
        if (axe._phase != Phase.Idle) return "Already swinging.";
        axe.Begin(Phase.Windup, Pose(RaisedPose));
        return axe.Target is { } t ? $"Swinging at tree #{t.TreeId} ({(t.IsBranch ? $"branch {t.Branch}" : $"h={t.Height:0.00}m")})" : "Swinging at nothing.";
    }
}
