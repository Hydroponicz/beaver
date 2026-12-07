using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Trees;
using Godot;

namespace Beaver.Vehicles;

/// <summary>
/// The skidder: a log tractor with a winch on a rear arch (placeholder boxes until a Meshy model).
///
/// Driving is a raycast vehicle on a RigidBody3D, tuned for feel rather than realism: four spring/damper
/// wheels with anti-roll bars, tyre grip inside a friction circle, tyre forces applied near the centre of
/// mass so it leans but rarely rolls, speed-sensitive steering on both axles (like the articulated frame of
/// a real skidder, so it turns tight), a parking brake that holds it on slopes, and a righting assist in the air.
/// Every number is a skidder.* console variable.
///
/// Winch: each hooked log hangs on its own cable from the fairlead on the arch. Cables only pull (they go
/// slack), the pull acts on the skidder too (a heavy load slows you), and reeling in lifts the log's end up
/// to the arch so it drags on its tail with less friction, like the real thing.
/// Physics runs on the machine that simulates the vehicle (the driver's in co-op); the sim holds the pose and hooks.
/// </summary>
public partial class Skidder : RigidBody3D
{
    // ---- driving
    private static readonly CVar<float> MassKg = new CVar<float>("skidder.mass", 11000f, "Skidder mass (kg). Heavier = logs tug it less").WithRange(500f, 50000f);
    private static readonly CVar<float> Engine = new CVar<float>("skidder.engine", 72000f, "Most pulling force at the wheels (N, all four driven): what you get from a standstill and when climbing").WithRange(0f, 500000f);
    private static readonly CVar<float> PowerKw = new CVar<float>("skidder.power", 150f, "Engine power (kW). Pulling force falls off as power / speed, so it pulls hard from a standstill but builds speed slowly").WithRange(1f, 2000f);
    private static readonly CVar<float> ThrottleRise = new CVar<float>("skidder.throttle_rise", 1.4f, "How fast the engine answers the gas (full throttle per second; letting off is instant)").WithRange(0.1f, 50f);
    private static readonly CVar<float> ReverseEngine = new CVar<float>("skidder.reverse_engine", 0.65f, "Reverse force as a share of skidder.engine").WithRange(0f, 2f);
    private static readonly CVar<float> TopSpeed = new CVar<float>("skidder.top_speed", 8.6f, "Top speed limit forward (m/s); it tops out around 25 km/h at 8.6").WithRange(0.5f, 60f);
    private static readonly CVar<float> ReverseSpeed = new CVar<float>("skidder.reverse_speed", 3.8f, "Top speed in reverse (m/s)").WithRange(0.5f, 30f);
    private static readonly CVar<float> PowerCurve = new CVar<float>("skidder.power_curve", 3f, "How long full power lasts as you near top speed (higher = punchier until close to top)").WithRange(0.5f, 10f);
    private static readonly CVar<float> BrakeForce = new CVar<float>("skidder.brake", 90000f, "Brake force (N)").WithRange(0f, 1000000f);
    private static readonly CVar<float> Coast = new CVar<float>("skidder.coast", 0.07f, "Slowing off the gas (engine braking + rolling), as a share of weight").WithRange(0f, 1f);
    private static readonly CVar<float> HoldSpeed = new CVar<float>("skidder.hold_speed", 0.6f, "Below this speed with no gas (or nobody driving), the parking brake sets (m/s)").WithRange(0f, 5f);
    private static readonly CVar<float> HillHoldback = new CVar<float>("skidder.hill_holdback", 1.0f, "Off the gas, how much of the slope's pull the engine holds back (1 = it slows down on any hill; 0 = rolls freely)").WithRange(0f, 2f);
    private static readonly CVar<float> ParkStiffness = new CVar<float>("skidder.park_stiffness", 150f, "Parking brake hold: how hard it pulls back to where it stopped (N per m, per kg). Grip still limits it, so very steep ground slides").WithRange(0f, 5000f);
    private static readonly CVar<float> ParkSlip = new CVar<float>("skidder.park_slip", 0.3f, "How far a parked skidder can be shoved (m) before it slides instead of springing back").WithRange(0.01f, 5f);
    private static readonly CVar<float> Grip = new CVar<float>("skidder.grip", 1.1f, "Tyre grip (friction coefficient). Lower = slides more").WithRange(0.05f, 5f);
    private static readonly CVar<float> SideStiffness = new CVar<float>("skidder.side_stiffness", 0.55f, "How hard tyres resist sliding sideways (share of slide stopped per physics frame)").WithRange(0.01f, 1f);
    private static readonly CVar<float> HandbrakeGrip = new CVar<float>("skidder.handbrake_grip", 0.35f, "Rear sideways grip while the handbrake is on (slides the tail)").WithRange(0f, 1f);
    private static readonly CVar<float> SteerLow = new CVar<float>("skidder.steer", 30f, "Steering angle at low speed (degrees, each axle)").WithRange(1f, 60f);
    private static readonly CVar<float> SteerFast = new CVar<float>("skidder.steer_fast", 11f, "Steering angle at top speed (degrees)").WithRange(1f, 60f);
    private static readonly CVar<float> SteerRate = new CVar<float>("skidder.steer_rate", 2.0f, "How fast the wheel turns toward full lock (lock per second)").WithRange(0.1f, 50f);
    private static readonly CVar<float> SteerReturn = new CVar<float>("skidder.steer_return", 4.5f, "How fast steering centres when you let go").WithRange(0.1f, 50f);
    private static readonly CVar<float> RearSteer = new CVar<float>("skidder.rear_steer", 0.75f, "Rear wheels steer the other way by this share (articulated feel: tighter turns)").WithRange(0f, 1f);
    private static readonly CVar<float> RearSteerFade = new CVar<float>("skidder.rear_steer_fade", 0.6f, "Rear steering fades to a fifth by this share of top speed").WithRange(0.05f, 2f);
    private static readonly CVar<float> Spring = new CVar<float>("skidder.spring", 185000f, "Suspension stiffness per wheel (N/m)").WithRange(1000f, 2000000f);
    private static readonly CVar<float> Damp = new CVar<float>("skidder.damp", 14000f, "Suspension damping, compressing (N per m/s)").WithRange(0f, 500000f);
    private static readonly CVar<float> Rebound = new CVar<float>("skidder.rebound", 20000f, "Suspension damping, extending (N per m/s)").WithRange(0f, 500000f);
    private static readonly CVar<float> Travel = new CVar<float>("skidder.travel", 0.45f, "Suspension travel (m)").WithRange(0.05f, 2f);
    private static readonly CVar<float> AntiRoll = new CVar<float>("skidder.antiroll", 90000f, "Anti-roll bar stiffness (N/m): less body lean in turns").WithRange(0f, 2000000f);
    private static readonly CVar<float> RollCenter = new CVar<float>("skidder.roll_center", 0.75f, "Tyre forces act this far above the ground (m). Higher = less lean and rollover").WithRange(0f, 3f);
    private static readonly CVar<float> GravityMult = new CVar<float>("skidder.gravity", 1.4f, "Gravity multiplier (feels heavier, less floaty over bumps)").WithRange(0.1f, 5f);
    private static readonly CVar<float> ComHeight = new CVar<float>("skidder.com_height", 0.1f, "Centre of mass height above the axles (m). Lower = harder to roll").WithRange(-2f, 3f);
    private static readonly CVar<float> AirRighting = new CVar<float>("skidder.air_righting", 2.5f, "In the air, how strongly it levels itself for the landing").WithRange(0f, 50f);
    private static readonly CVar<float> FlipHold = new CVar<float>("skidder.flip_hold", 1.0f, "Hold the handbrake this long (s) while on its side or roof to set it back on its wheels").WithRange(0f, 10f);
    private static readonly CVar<float> Volume = new CVar<float>("skidder.volume", -6f, "Engine volume (dB)").WithRange(-60f, 12f);

    // ---- winch
    // The cable and the keep-out push are springs tuned by how fast they respond (Hz) rather than N/m: the force
    // scales with the mass being moved, so a 30 kg offcut and a 3 t butt log both get a firm, stable pull.
    private static readonly CVar<float> CableHz = new CVar<float>("winch.frequency", 2.5f, "How taut the cable is: how fast it springs back (Hz). Higher = stiffer; above ~6 it gets jittery").WithRange(0.2f, 8f);
    private static readonly CVar<float> CableDampRatio = new CVar<float>("winch.damping_ratio", 0.9f, "Cable damping (1 = no bounce, lower = springy)").WithRange(0f, 3f);
    private static readonly CVar<float> CableMax = new CVar<float>("winch.max_force", 150000f, "Strongest a cable pulls (N) before the log or skidder has to give").WithRange(100f, 5000000f);
    private static readonly CVar<float> MinCable = new CVar<float>("winch.min", 1.0f, "Shortest cable (m). Reeling also stops when the choked end reaches the back of the arch").WithRange(0.05f, 5f);
    private static readonly CVar<float> KeepOutHz = new CVar<float>("winch.keepout_frequency", 4f, "How firmly hooked logs are pushed out of the skidder's body and wheels (Hz)").WithRange(0.2f, 8f);
    private static readonly CVar<float> SwingDamp = new CVar<float>("winch.swing_damp", 1.2f, "Calms a hooked log's sideways swing relative to the skidder (per second)").WithRange(0f, 20f);
    private static readonly CVar<float> HookedSpinDamp = new CVar<float>("winch.log_spin_damp", 2.0f, "Spin damping of logs on the winch (stops tumbling and bouncing)").WithRange(0f, 20f);
    private static readonly CVar<float> MaxRelSpeed = new CVar<float>("winch.max_log_speed", 12f, "Safety cap: a hooked log never moves faster than this relative to the skidder (m/s)").WithRange(1f, 100f);
    private static readonly CVar<float> SkidFriction = new CVar<float>("winch.skid_friction", 0.45f, "Friction of a log on the winch (lying logs: 0.9)").WithRange(0f, 2f);
    private static readonly CVar<float> ReleaseHold = new CVar<float>("winch.release_hold", 0.6f, "Hold this long (s) to drop every log off the winch").WithRange(0f, 5f);
    private static readonly CVar<float> CableThickness = new CVar<float>("winch.thickness", 0.025f, "Cable radius (visual, m)").WithRange(0.005f, 0.2f);

    /// <summary>Wheel radius (m) and where the wheels hang (local, at full droop).</summary>
    public const float WheelRadius = 0.72f;
    private static readonly Vector3[] Mounts =
    {
        new(-1.2f, 0f, -1.55f), new(1.2f, 0f, -1.55f), // front left, right (front = -Z)
        new(-1.2f, 0f, 1.45f), new(1.2f, 0f, 1.45f),   // rear
    };
    /// <summary>Where the winch cable leaves the arch (local).</summary>
    public static readonly Vector3 Fairlead = new(0f, 2.05f, 2.75f);
    /// <summary>Driver's seat (local): where the player sits and the cab camera looks from.</summary>
    public static readonly Vector3 Seat = new(0f, 1.0f, 0.05f);
    public static readonly Vector3 Eye = new(0f, 2.25f, -0.05f);

    private sealed class Wheel
    {
        public Vector3 Mount;
        public bool Front, Left;
        public float Comp, PrevComp, Spin;
        public bool Grounded;
        public Vector3 Point, Normal;
        public Node3D Pivot = null!;
        public MeshInstance3D Tyre = null!;
    }

    private sealed class Cable
    {
        public int TreeId, PieceStart;
        public TreePiece Log = null!;
        public Vector3 Local;
        public float Length;
        public float Tension;
        public PhysicsMaterial? SavedMaterial;
        public float SavedAngularDamp, SavedLinearDamp;
        /// <summary>The choked end is up against the back of the arch: reeling stops.</summary>
        public bool AtStop;
    }

    // Winch diagnostics (winch.peak): worst log behaviour since the last reset.
    public float PeakRelSpeed, PeakSpin, PeakInside, PeakUnder;
    public void ResetPeaks() => PeakRelSpeed = PeakSpin = PeakInside = PeakUnder = 0f;

    /// <summary>The space the skidder's body and wheels take up, in its own frame: hooked logs are kept out of it.</summary>
    public static readonly Aabb KeepOut = new(new Vector3(-1.45f, -0.75f, -3.1f), new Vector3(2.9f, 3.3f, 5.75f));

    /// <summary>How deep a point (world) is inside the skidder's keep-out box, or 0 (m).</summary>
    public float InsideDepth(Vector3 world, float radius = 0f)
    {
        var l = ToLocal(world);
        var lo = KeepOut.Position - Vector3.One * radius;
        var hi = KeepOut.End + Vector3.One * radius;
        if (l.X <= lo.X || l.X >= hi.X || l.Y <= lo.Y || l.Y >= hi.Y || l.Z <= lo.Z || l.Z >= hi.Z) return 0f;
        return Mathf.Min(Mathf.Min(l.X - lo.X, hi.X - l.X), Mathf.Min(Mathf.Min(l.Y - lo.Y, hi.Y - l.Y), Mathf.Min(l.Z - lo.Z, hi.Z - l.Z)));
    }

    private void TrackPeaks(TreePiece log)
    {
        var com = ToGlobal(CenterOfMass);
        Vector3 rel = log.LinearVelocity - (LinearVelocity + AngularVelocity.Cross(log.GlobalPosition - com));
        PeakRelSpeed = Mathf.Max(PeakRelSpeed, rel.Length());
        PeakSpin = Mathf.Max(PeakSpin, log.AngularVelocity.Length());
        var (a, b) = log.AxisWorld();
        var world = Game.Instance.Sim.World;
        for (int i = 0; i <= 6; i++)
        {
            var p = a.Lerp(b, i / 6f);
            PeakInside = Mathf.Max(PeakInside, InsideDepth(p, log.Radius * 0.5f));
            PeakUnder = Mathf.Max(PeakUnder, world.Height(p.X, p.Z) - p.Y);
        }
    }

    public int VehicleId { get; private set; }
    /// <summary>The local player is at the wheel: read the controls.</summary>
    public bool Driven { get; set; }

    private readonly Wheel[] _wheels = new Wheel[4];
    private readonly List<Cable> _cables = new();
    private float _throttle, _brake, _steerInput, _steer, _steerAngle, _rearSteer;
    private bool _handbrake;
    private float _engineThrottle; // the throttle the engine has caught up to
    private Vector3? _parkAnchor;  // where the parking brake set, or null when it's off
    private float _flipTimer, _releaseTimer = -1f;
    private int _reel; // +1 in, -1 out
    private float _gravity;
    private AudioStreamPlayer3D _engine = null!;
    private MeshInstance3D _cableMesh = null!;
    private ImmediateMesh _cableImm = null!;
    private Godot.Collections.Array<Rid> _rayExclude = new();

    // Scripted controls (console, smoke tests): override the pad for a while.
    private float _scriptLeft, _scriptThrottle, _scriptSteer;

    public float ForwardSpeed => LinearVelocity.Dot(-GlobalBasis.Z);
    public float Throttle => _throttle;
    /// <summary>The parking brake is holding it still.</summary>
    public bool ParkingBrake => _parkAnchor != null;
    /// <summary>How far it has been pushed along the ground since the parking brake set (m).</summary>
    public float ParkShove => _parkAnchor is { } a ? ((GlobalPosition - a) - GlobalBasis.Y * (GlobalPosition - a).Dot(GlobalBasis.Y)).Length() : 0f;
    public int GroundedWheels => _wheels.Count(w => w.Grounded);
    public bool Upright => GlobalBasis.Y.Dot(Vector3.Up) > 0.35f;
    public bool Flipped => !Upright;
    public float FlipProgress => FlipHold.Value <= 0 ? 1f : Mathf.Clamp(_flipTimer / FlipHold.Value, 0f, 1f);
    public int CableCount => _cables.Count;
    public float ReleaseProgress => _releaseTimer < 0 ? 0f : Mathf.Clamp(_releaseTimer / Mathf.Max(0.01f, ReleaseHold.Value), 0f, 1f);
    public IEnumerable<TreePiece> HookedLogs => _cables.Select(c => c.Log);
    public bool IsHooked(TreePiece log) => _cables.Any(c => c.Log == log);
    /// <summary>Total mass on the winch.</summary>
    public float LoadMass => _cables.Sum(c => c.Log.Mass);
    public float MaxTension => _cables.Count == 0 ? 0f : _cables.Max(c => c.Tension);
    /// <summary>Winch stalls: it can't reel in against more than this.</summary>
    public float WinchPull => Game.Instance.Sim.State.Vehicles.Find(v => v.Id == VehicleId) is { } v ? Beaver.Sim.VehicleDb.WinchPull(Game.Instance.Sim.State, v) : 30000f;
    public float WinchLength => Game.Instance.Sim.State.Vehicles.Find(v => v.Id == VehicleId) is { } v ? Beaver.Sim.VehicleDb.WinchLength(Game.Instance.Sim.State, v) : 10f;
    private float WinchSpeed => Beaver.Sim.VehicleDb.Get("skidder")?.WinchSpeed ?? 1.5f;
    public bool Stalled => _reel > 0 && MaxTension >= WinchPull * 0.98f;

    public Vector3 SeatGlobal => ToGlobal(Seat);
    public Vector3 FairleadGlobal => ToGlobal(Fairlead);

    public void Init(Beaver.Sim.Vehicle v)
    {
        VehicleId = v.Id;
        Name = $"Skidder{v.Id}";
        AddToGroup("vehicles");
        GlobalTransform = PoseOf(v);
    }

    public static Transform3D PoseOf(Beaver.Sim.Vehicle v) =>
        new(new Basis(new Quaternion(v.Qx, v.Qy, v.Qz, v.Qw).Normalized()), new Vector3(v.X, v.Y, v.Z));

    public override void _Ready()
    {
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity").AsDouble();
        CollisionLayer = Layers.Vehicles;
        CollisionMask = Layers.World | Layers.Trees | Layers.Vehicles; // not the player: a character is an immovable wall to it. Walking into its path knocks you down instead (Knockdown)
        CenterOfMassMode = CenterOfMassModeEnum.Custom;
        ApplyTuning();
        MassKg.Changed += ApplyTuning;
        ComHeight.Changed += ApplyTuning;
        GravityMult.Changed += ApplyTuning;
        ContinuousCd = true;
        CanSleep = true;
        AngularDamp = 0.6f;
        LinearDamp = 0.02f;
        PhysicsMaterialOverride = new PhysicsMaterial { Friction = 0.15f, Bounce = 0f }; // slippery body: glances off trunks instead of sticking to them

        BuildBody();
        _rayExclude.Add(GetRid());

        _engine = new AudioStreamPlayer3D
        {
            Name = "Engine", Stream = Beaver.Fx.SynthSounds.EngineLoop, VolumeDb = Volume.Value, UnitSize = 8f, MaxDistance = 90f,
            Position = new Vector3(0, 1.3f, -1.6f), PitchScale = 0.45f,
        };
        AddChild(_engine);

        _cableImm = new ImmediateMesh();
        // Under a plain Node so it's drawn in world space.
        var holder = new Node { Name = "CableHolder" };
        AddChild(holder);
        _cableMesh = new MeshInstance3D
        {
            Name = "Cable", Mesh = _cableImm,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("3A3A3D"), Metallic = 0.6f, Roughness = 0.5f, CullMode = BaseMaterial3D.CullModeEnum.Disabled },
        };
        holder.AddChild(_cableMesh);
        if (TreeManager.Instance != null) TreeManager.Instance.PieceRemoved += OnPieceRemoved;
    }

    public override void _ExitTree()
    {
        MassKg.Changed -= ApplyTuning;
        ComHeight.Changed -= ApplyTuning;
        GravityMult.Changed -= ApplyTuning;
        if (TreeManager.Instance != null) TreeManager.Instance.PieceRemoved -= OnPieceRemoved;
        foreach (var c in _cables.ToList()) DropCable(c);
    }

    private void ApplyTuning()
    {
        Mass = MassKg.Value;
        CenterOfMass = new Vector3(0, ComHeight.Value, 0);
        GravityScale = GravityMult.Value;
    }

    // ------------------------------------------------------------------ placeholder model

    private void BuildBody()
    {
        var paint = new StandardMaterial3D { AlbedoColor = new Color("C8452B"), Roughness = 0.7f };
        var frame = new StandardMaterial3D { AlbedoColor = new Color("2E3033"), Roughness = 0.8f, Metallic = 0.3f };
        var glass = new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.78f, 0.84f, 0.45f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.1f };
        var steel = new StandardMaterial3D { AlbedoColor = new Color("8A8D91"), Roughness = 0.4f, Metallic = 0.7f };

        // Collision: chassis, hood, cab, blade. Wheels are rays.
        AddBox("Chassis", new Vector3(2.0f, 0.75f, 5.1f), new Vector3(0, 0.35f, 0.05f), frame, collide: true);
        AddBox("Hood", new Vector3(1.55f, 0.75f, 1.9f), new Vector3(0, 1.1f, -1.45f), paint, collide: true);
        AddBox("CabBase", new Vector3(1.7f, 0.5f, 1.7f), new Vector3(0, 0.97f, 0.15f), paint, collide: false);
        AddBox("Cab", new Vector3(1.6f, 1.35f, 1.6f), new Vector3(0, 1.85f, 0.15f), null, collide: true, visible: false);
        AddBox("Roof", new Vector3(1.8f, 0.1f, 1.8f), new Vector3(0, 2.55f, 0.15f), paint, collide: false);
        foreach (var (x, z) in new[] { (-0.75f, -0.6f), (0.75f, -0.6f), (-0.75f, 0.9f), (0.75f, 0.9f) })
            AddBox("Post", new Vector3(0.1f, 1.35f, 0.1f), new Vector3(x, 1.85f, z), frame, collide: false);
        AddBox("Glass", new Vector3(1.5f, 1.25f, 1.5f), new Vector3(0, 1.85f, 0.15f), glass, collide: false, shadows: false);
        AddBox("Exhaust", new Vector3(0.12f, 0.9f, 0.12f), new Vector3(0.55f, 1.85f, -1.9f), frame, collide: false);
        AddBox("Grille", new Vector3(1.4f, 0.55f, 0.06f), new Vector3(0, 1.05f, -2.42f), frame, collide: false);
        // Blade (pushes logs and dirt), on two arms.
        AddBox("Blade", new Vector3(2.8f, 0.75f, 0.16f), new Vector3(0, 0.15f, -2.95f), steel, collide: true);
        foreach (float x in new[] { -0.7f, 0.7f })
            AddBox("BladeArm", new Vector3(0.14f, 0.14f, 0.7f), new Vector3(x, 0.3f, -2.55f), frame, collide: false);
        // Rear arch with the winch drum and fairlead.
        foreach (float x in new[] { -0.85f, 0.85f })
            AddBox("ArchPost", new Vector3(0.16f, 1.7f, 0.16f), new Vector3(x, 1.4f, 2.45f), paint, collide: false);
        AddBox("ArchTop", new Vector3(1.86f, 0.22f, 0.3f), new Vector3(0, 2.25f, 2.5f), paint, collide: false);
        var drum = new MeshInstance3D { Name = "Drum", Mesh = new CylinderMesh { TopRadius = 0.22f, BottomRadius = 0.22f, Height = 1.2f }, Position = new Vector3(0, 0.95f, 2.2f), RotationDegrees = new Vector3(0, 0, 90), MaterialOverride = frame };
        AddChild(drum);
        var lead = new MeshInstance3D { Name = "Fairlead", Mesh = new TorusMesh { InnerRadius = 0.08f, OuterRadius = 0.16f }, Position = Fairlead + new Vector3(0, 0.05f, -0.1f), RotationDegrees = new Vector3(90, 0, 0), MaterialOverride = steel };
        AddChild(lead);

        var tyre = new StandardMaterial3D { AlbedoColor = new Color("1E1E20"), Roughness = 1f };
        var hub = new StandardMaterial3D { AlbedoColor = new Color("D9A441"), Roughness = 0.6f };
        for (int i = 0; i < 4; i++)
        {
            var w = new Wheel { Mount = Mounts[i], Front = i < 2, Left = i % 2 == 0 };
            w.Pivot = new Node3D { Name = $"Wheel{i}", Position = w.Mount + Vector3.Down * Travel.Value };
            AddChild(w.Pivot);
            w.Tyre = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = WheelRadius, BottomRadius = WheelRadius, Height = 0.62f, RadialSegments = 14 }, MaterialOverride = tyre };
            w.Pivot.AddChild(w.Tyre);
            // Lugs and a hub so you can see the wheel turn.
            for (int k = 0; k < 7; k++)
            {
                float a = Mathf.Tau * k / 7f;
                w.Tyre.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.64f, 0.14f) },
                    Position = new Vector3(Mathf.Cos(a) * WheelRadius, 0, Mathf.Sin(a) * WheelRadius),
                    Rotation = new Vector3(0, -a, 0),
                    MaterialOverride = tyre,
                });
            }
            w.Tyre.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.32f, BottomRadius = 0.32f, Height = 0.64f, RadialSegments = 8 }, MaterialOverride = hub });
            _wheels[i] = w;
        }
    }

    private void AddBox(string name, Vector3 size, Vector3 pos, Material? mat, bool collide, bool visible = true, bool shadows = true)
    {
        if (visible)
            AddChild(new MeshInstance3D
            {
                Name = name, Mesh = new BoxMesh { Size = size }, Position = pos, MaterialOverride = mat,
                CastShadow = shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
            });
        if (collide) AddChild(new CollisionShape3D { Name = name + "Shape", Shape = new BoxShape3D { Size = size }, Position = pos });
    }

    // ------------------------------------------------------------------ input

    /// <summary>Drive by script for a while (console/tests): throttle -1..1 (negative = reverse), steer -1..1 (right +).</summary>
    public void Script(float throttle, float steer, float seconds)
    {
        _scriptThrottle = throttle;
        _scriptSteer = steer;
        _scriptLeft = seconds;
        Sleeping = false;
    }

    private void ReadInput(float dt)
    {
        _reel = 0;
        if (_scriptLeft > 0)
        {
            _scriptLeft -= dt;
            _throttle = Mathf.Max(0f, _scriptThrottle);
            _brake = Mathf.Max(0f, -_scriptThrottle);
            _steerInput = _scriptSteer;
            _handbrake = false;
            _nobody = false;
            return;
        }
        bool live = Driven && !Game.Instance.GameplayInputBlocked;
        if (!Driven) { _throttle = 0f; _brake = 0f; _steerInput = 0f; _handbrake = false; _nobody = true; return; }
        _nobody = false;
        _throttle = live ? Godot.Input.GetActionStrength(Actions.Throttle) : 0f;
        _brake = live ? Godot.Input.GetActionStrength(Actions.Brake) : 0f;
        _steerInput = live ? Godot.Input.GetAxis(Actions.SteerLeft, Actions.SteerRight) : 0f;
        _handbrake = live && Godot.Input.IsActionPressed(Actions.Handbrake);
        if (live && Godot.Input.IsActionPressed(Actions.WinchIn)) _reel = 1;
        else if (live && Godot.Input.IsActionPressed(Actions.WinchOut)) _reel = -1;

        if (live && _cables.Count > 0 && Godot.Input.IsActionPressed(Actions.WinchRelease))
        {
            _releaseTimer = _releaseTimer < 0 ? dt : _releaseTimer + dt;
            if (_releaseTimer >= ReleaseHold.Value)
            {
                _releaseTimer = -1f;
                Game.Instance.Sim.Execute(new Beaver.Sim.UnhookLogCommand(VehicleId));
                Game.Instance.PumpSimEvents();
            }
        }
        else _releaseTimer = -1f;
    }

    /// <summary>Reel in (+1) or out (-1) from a script (console), until the next frame's input.</summary>
    public void ScriptReel(int dir) => _scriptReel = dir;
    private int _scriptReel;
    private bool _nobody; // nobody at the wheel: brakes on

    // ------------------------------------------------------------------ physics

    public override void _PhysicsProcess(double delta)
    {
        using var _ = Profiler.Measure("Vehicles.Physics");
        float dt = (float)delta;
        ReadInput(dt);
        if (_scriptReel != 0) _reel = _scriptReel;
        bool wantsToMove = _throttle > 0.01f || _brake > 0.01f || Mathf.Abs(_steerInput) > 0.01f || _reel != 0 || _cables.Count > 0;
        if (wantsToMove) Sleeping = false;
        if (Sleeping) { UpdateEngineSound(dt); return; }

        var basis = GlobalBasis;
        Vector3 up = basis.Y, fwd = -basis.Z;
        Vector3 com = ToGlobal(CenterOfMass);
        float fwdSpeed = LinearVelocity.Dot(fwd);

        // Steering: ramps toward the stick, centres faster, and narrows with speed.
        float rate = Mathf.Abs(_steerInput) < Mathf.Abs(_steer) || Mathf.Sign(_steerInput) != Mathf.Sign(_steer) ? SteerReturn.Value : SteerRate.Value;
        _steer = Mathf.MoveToward(_steer, _steerInput, rate * dt);
        float maxAngle = Mathf.Lerp(SteerLow.Value, SteerFast.Value, Mathf.Clamp(Mathf.Abs(fwdSpeed) / TopSpeed.Value, 0f, 1f));
        _steerAngle = -_steer * Mathf.DegToRad(maxAngle);
        // Rear steering is for tight turns at crawling speed; at speed it fades out so the skidder stays calm.
        _rearSteer = RearSteer.Value * (1f - Mathf.Clamp(Mathf.Abs(fwdSpeed) / (TopSpeed.Value * RearSteerFade.Value), 0f, 1f) * 0.8f);

        // Gas forward, brake then reverse with the brake (and the reverse of that).
        float drive = 0f, brake = 0f;
        if (_throttle > 0.01f) { if (fwdSpeed < -0.6f) brake = _throttle; else drive = _throttle; }
        if (_brake > 0.01f) { if (fwdSpeed > 0.6f) brake = Mathf.Max(brake, _brake); else if (drive == 0f) drive = -_brake; }
        if (_nobody) brake = 1f; // jumped out while rolling: it stops itself
        // The engine takes a moment to answer the gas (a big diesel, not a go-kart); letting off is instant.
        float want = Mathf.Abs(drive);
        _engineThrottle = want > _engineThrottle ? Mathf.MoveToward(_engineThrottle, want, ThrottleRise.Value * dt) : want;
        // Pulling force: the full force at crawling speed (climbing, hill starts), then power / speed, so it gathers speed slowly.
        float speedNow = Mathf.Abs(fwdSpeed);
        float pull = Mathf.Min(Engine.Value, PowerKw.Value * 1000f / Mathf.Max(0.1f, speedNow));
        float engineForce = 0f;
        if (drive > 0f)
            engineForce = pull * _engineThrottle * Mathf.Clamp(1f - Mathf.Pow(Mathf.Max(0f, fwdSpeed) / TopSpeed.Value, PowerCurve.Value), 0f, 1f);
        else if (drive < 0f)
            engineForce = -pull * ReverseEngine.Value * _engineThrottle * Mathf.Clamp(1f - Mathf.Pow(Mathf.Max(0f, -fwdSpeed) / ReverseSpeed.Value, PowerCurve.Value), 0f, 1f);

        // Pass 1: suspension rays.
        var space = GetWorld3D().DirectSpaceState;
        float len = Travel.Value + WheelRadius;
        int grounded = 0;
        foreach (var w in _wheels)
        {
            Vector3 mount = ToGlobal(w.Mount);
            var query = PhysicsRayQueryParameters3D.Create(mount, mount - up * len, Layers.World | Layers.Trees, _rayExclude);
            var hit = space.IntersectRay(query);
            w.PrevComp = w.Comp;
            if (hit.Count > 0)
            {
                w.Point = hit["position"].AsVector3();
                w.Normal = hit["normal"].AsVector3();
                w.Comp = len - mount.DistanceTo(w.Point);
                w.Grounded = true;
                grounded++;
            }
            else { w.Comp = 0f; w.Grounded = false; }
        }

        // Pass 2: suspension + tyre forces.
        float share = Mass / 4f;
        float weightShare = Mass * _gravity * GravityMult.Value / 4f;
        // Parking brake: sets when stopped with no gas (also with the handbrake held, and always with nobody driving),
        // and holds the skidder where it stopped, so it doesn't creep down slopes. Shoved too far, it slides.
        // Hill start: on gas up a slope, it stays held until the engine pulls harder than the slope does (no rolling back).
        float slopePull = Mass * _gravity * GravityMult.Value * -fwd.Y; // + = the slope pulls it forward
        bool hillHold = drive != 0f && Mathf.Sign(engineForce) == -Mathf.Sign(slopePull) && Mathf.Abs(engineForce) < Mathf.Abs(slopePull) * 0.95f;
        bool holding = (drive == 0f || hillHold) && LinearVelocity.Length() < HoldSpeed.Value && grounded > 0;
        if (!holding) _parkAnchor = null;
        else
        {
            _parkAnchor ??= GlobalPosition;
            var shove = GlobalPosition - _parkAnchor.Value;
            shove -= up * shove.Dot(up);
            if (shove.Length() > ParkSlip.Value) _parkAnchor = GlobalPosition - shove.Normalized() * ParkSlip.Value;
        }
        Vector3 parkOffset = _parkAnchor is { } anchor ? GlobalPosition - anchor : Vector3.Zero;
        parkOffset -= up * parkOffset.Dot(up); // along the ground only: the suspension settling isn't a shove
        for (int i = 0; i < 4; i++)
        {
            var w = _wheels[i];
            if (!w.Grounded) continue;
            float compVel = (w.Comp - w.PrevComp) / dt;
            float spring = Spring.Value * w.Comp + (compVel > 0 ? Damp.Value : Rebound.Value) * compVel;
            if (w.Comp > Travel.Value) spring += Spring.Value * 6f * (w.Comp - Travel.Value); // bump stop
            // Anti-roll: the bar pushes the more compressed side up and the other side down.
            var other = _wheels[i ^ 1];
            if (other.Grounded) spring += (w.Comp - other.Comp) * AntiRoll.Value;
            spring = Mathf.Max(0f, spring);
            if (Driven && compVel > 2.2f) Bump(compVel);

            float angle = w.Front ? _steerAngle : -_steerAngle * _rearSteer;
            Vector3 heading = fwd.Rotated(up, angle);
            Vector3 n = w.Normal;
            Vector3 f = (heading - n * heading.Dot(n)).Normalized();
            Vector3 side = n.Cross(f).Normalized();
            Vector3 pointVel = LinearVelocity + AngularVelocity.Cross(w.Point - com);
            float vLat = pointVel.Dot(side), vLong = pointVel.Dot(f);

            float lat = -vLat * share / dt * SideStiffness.Value;
            float lon;
            bool rearLocked = _handbrake && !w.Front;
            if (holding)
            {
                // Parked: pull back toward where it stopped (spring) and kill any creep (damper), both ways.
                float k = ParkStiffness.Value * share;
                lon = -parkOffset.Dot(f) * k - vLong * share / dt * 0.5f;
                lat += -parkOffset.Dot(side) * k;
            }
            else if (rearLocked)
            {
                lat *= HandbrakeGrip.Value;
                lon = -vLong * share / dt * 0.35f;                               // locked rear wheels
            }
            else
            {
                lon = engineForce / Mathf.Max(1, grounded);
                if (brake > 0f) lon -= Mathf.Sign(vLong) * Mathf.Min(BrakeForce.Value * brake / 4f, Mathf.Abs(vLong) * share / dt);
                if (drive == 0f)
                {
                    // Off the gas: rolling resistance plus engine braking that holds it back on slopes (hydrostatic
                    // drive, like a real skidder), so it slows to a stop on a hill instead of running away.
                    float downhill = Mathf.Max(0f, weightShare * -f.Y * Mathf.Sign(vLong)) * HillHoldback.Value;
                    lon -= Mathf.Sign(vLong) * Mathf.Min(Coast.Value * weightShare + downhill, Mathf.Abs(vLong) * share / dt * 0.5f + downhill);
                }
            }
            // Friction circle: grip is limited by how hard the tyre is pressed down.
            float limit = Grip.Value * Mathf.Max(spring, 0f);
            var tyre = new Vector2(lat, lon);
            if (tyre.Length() > limit && tyre.Length() > 0) tyre = tyre.Normalized() * limit;

            Vector3 at = w.Point + up * RollCenter.Value;
            ApplyForce(up * spring, w.Point - GlobalPosition);
            ApplyForce(side * tyre.X + f * tyre.Y, at - GlobalPosition);
            w.Spin += vLong / WheelRadius * dt;
        }

        // In the air: level out for the landing.
        if (grounded == 0 && AirRighting.Value > 0f)
        {
            var axis = up.Cross(Vector3.Up);
            ApplyTorque(axis * AirRighting.Value * Mass * 4f - AngularVelocity * Mass * 0.5f);
        }

        // On its side or roof: hold the handbrake to set it back on its wheels.
        if (!Upright && LinearVelocity.Length() < 2f)
        {
            _flipTimer = _handbrake ? _flipTimer + dt : 0f;
            if (_flipTimer >= FlipHold.Value && FlipHold.Value >= 0f) { Unflip(); _flipTimer = 0f; }
        }
        else _flipTimer = 0f;

        WinchPhysics(dt);
        UpdateWheelVisuals();
        UpdateEngineSound(dt);
    }

    private ulong _lastBumpMs;
    private void Bump(float compVel)
    {
        ulong now = Time.GetTicksMsec();
        if (now - _lastBumpMs < 250) return;
        _lastBumpMs = now;
        float k = Mathf.Clamp((compVel - 2.2f) / 5f, 0.1f, 1f);
        Rumble.Play(0.3f * k, 0.6f * k, 0.18f);
        Beaver.Player.CameraRig.Current?.AddTrauma(0.25f * k);
    }

    /// <summary>Back on its wheels, facing the way it was heading, a little above the ground.</summary>
    public void Unflip()
    {
        var fwd = -GlobalBasis.Z;
        fwd.Y = 0;
        if (fwd.LengthSquared() < 1e-3f) fwd = GlobalBasis.Y with { Y = 0 };
        if (fwd.LengthSquared() < 1e-3f) fwd = Vector3.Forward;
        float yaw = Mathf.Atan2(-fwd.X, -fwd.Z);
        var p = GlobalPosition;
        float ground = Game.Instance.Sim.World.Height(p.X, p.Z);
        Teleport(new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(p.X, Mathf.Max(p.Y, ground) + 1.6f, p.Z)));
    }

    public void Teleport(Transform3D t)
    {
        GlobalTransform = t;
        _parkAnchor = null;
        LinearVelocity = Vector3.Zero;
        AngularVelocity = Vector3.Zero;
        foreach (var w in _wheels) { w.Comp = 0; w.PrevComp = 0; }
        ResetPhysicsInterpolation();
        Sleeping = false;
    }

    private void UpdateWheelVisuals()
    {
        foreach (var w in _wheels)
        {
            float drop = w.Grounded ? Travel.Value - w.Comp : Travel.Value;
            w.Pivot.Position = w.Mount + Vector3.Down * Mathf.Max(drop, -0.1f);
            float angle = w.Front ? _steerAngle : -_steerAngle * _rearSteer;
            // Cylinder axis is Y: lay it on its side (axle along X), then spin about the axle.
            w.Pivot.Basis = new Basis(Vector3.Up, angle);
            w.Tyre.Basis = new Basis(Vector3.Right, -w.Spin) * new Basis(Vector3.Back, Mathf.Pi / 2f);
        }
    }

    private void UpdateEngineSound(float dt)
    {
        bool on = Driven || _scriptLeft > 0;
        if (on && !_engine.Playing) _engine.Play();
        else if (!on && _engine.Playing) _engine.Stop();
        if (!on) return;
        float speed01 = Mathf.Clamp(Mathf.Abs(ForwardSpeed) / TopSpeed.Value, 0f, 1f);
        float load = Mathf.Max(_throttle, _brake) + (_reel > 0 ? 0.5f : 0f);
        float pitch = 0.42f + speed01 * 0.55f + load * 0.18f;
        _engine.PitchScale = Mathf.Lerp(_engine.PitchScale, pitch, 1f - Mathf.Exp(-6f * dt));
        _engine.VolumeDb = Volume.Value - 6f + load * 6f;
    }

    // ------------------------------------------------------------------ winch

    /// <summary>Match the cables to the sim's hooks (new hooks get a cable just longer than the distance; gone ones drop).</summary>
    public void SyncCables(Beaver.Sim.Vehicle v)
    {
        foreach (var c in _cables.ToList())
            if (!IsInstanceValid(c.Log) || !v.Hooks.Any(h => h.TreeId == c.TreeId && h.PieceStart == c.PieceStart)) DropCable(c);
        foreach (var h in v.Hooks)
        {
            if (_cables.Any(c => c.TreeId == h.TreeId && c.PieceStart == h.PieceStart)) continue;
            var log = TreeManager.Instance?.PieceOf(h.TreeId, h.PieceStart);
            if (log == null || !IsInstanceValid(log)) continue; // not built yet; tried again next frame
            var local = new Vector3(h.X, h.Y, h.Z);
            var c = new Cable
            {
                TreeId = h.TreeId, PieceStart = h.PieceStart, Log = log, Local = local,
                Length = Mathf.Min(FairleadGlobal.DistanceTo(log.ToGlobal(local)) + 0.4f, WinchLength),
                SavedMaterial = log.PhysicsMaterialOverride,
                SavedAngularDamp = log.AngularDamp, SavedLinearDamp = log.LinearDamp,
            };
            log.AngularDamp = Mathf.Max(log.AngularDamp, HookedSpinDamp.Value);
            log.PhysicsMaterialOverride = new PhysicsMaterial { Friction = SkidFriction.Value, Bounce = c.SavedMaterial?.Bounce ?? 0.05f };
            log.AddCollisionExceptionWith(this); // the load rides up against the arch without fighting the chassis
            if (TreeManager.Instance?.View(log.TreeId) is { } stump) log.AddCollisionExceptionWith(stump.Body);
            log.Sleeping = false;
            _rayExclude.Add(log.GetRid());
            _cables.Add(c);
        }
        _cableMesh.Visible = _cables.Count > 0;
        if (_cables.Count == 0) _cableImm.ClearSurfaces();
    }

    /// <summary>True if every hook in the sim has its cable (a log may not have been built yet after loading).</summary>
    public bool CablesMatch(Beaver.Sim.Vehicle v) => v.Hooks.Count == _cables.Count;

    private void DropCable(Cable c)
    {
        _cables.Remove(c);
        if (IsInstanceValid(c.Log))
        {
            if (c.SavedMaterial != null) c.Log.PhysicsMaterialOverride = c.SavedMaterial;
            c.Log.AngularDamp = c.SavedAngularDamp;
            c.Log.LinearDamp = c.SavedLinearDamp;
            c.Log.RemoveCollisionExceptionWith(this);
            _rayExclude.Remove(c.Log.GetRid());
        }
    }

    private void OnPieceRemoved(TreePiece piece)
    {
        var c = _cables.Find(x => x.Log == piece);
        if (c != null) DropCable(c);
    }

    private void WinchPhysics(float dt)
    {
        if (_cables.Count == 0) return;
        Vector3 com = ToGlobal(CenterOfMass);
        Vector3 lead = FairleadGlobal;
        Vector3 leadVel = VelocityAt(lead);
        float pull = WinchPull, maxLen = WinchLength;
        float wCable = Mathf.Tau * CableHz.Value, wKeep = Mathf.Tau * KeepOutHz.Value;
        foreach (var c in _cables.ToList())
        {
            if (!IsInstanceValid(c.Log)) { DropCable(c); continue; }
            var log = c.Log;
            log.Sleeping = false;
            TrackPeaks(log);
            Vector3 grab = log.ToGlobal(c.Local);
            Vector3 toLead = lead - grab;
            float dist = toLead.Length();
            Vector3 dir = dist > 1e-4f ? toLead / dist : Vector3.Up;
            Vector3 grabVel = LogVelocityAt(log, grab);

            // Cable: pulls only, a mass-scaled spring-damper along the line (stable for any log mass).
            float stretch = dist - c.Length;
            c.Tension = 0f;
            if (stretch > 0f)
            {
                float mEff = PairMass(log, grab, lead, dir);
                float separating = (leadVel - grabVel).Dot(dir);
                c.Tension = Mathf.Clamp(mEff * (wCable * wCable * stretch + 2f * CableDampRatio.Value * wCable * separating), 0f, CableMax.Value);
                log.ApplyForce(dir * c.Tension, grab - log.GlobalPosition);
                ApplyForce(-dir * c.Tension, lead - GlobalPosition);

                // Calm the sideways swing of the choked end relative to the arch (pendulum in turns, bouncing).
                Vector3 relSide = grabVel - leadVel;
                relSide -= dir * relSide.Dot(dir);
                if (SwingDamp.Value > 0f && relSide.LengthSquared() > 1e-4f)
                {
                    float mSide = PairMass(log, grab, lead, relSide.Normalized());
                    Vector3 f = -relSide * mSide * Mathf.Min(SwingDamp.Value, 0.5f / dt);
                    log.ApplyForce(f, grab - log.GlobalPosition);
                    ApplyForce(-f, lead - GlobalPosition);
                }
            }

            // Keep the log out of the skidder's body and wheels (hooked logs don't collide with it, so the load can
            // ride up to the arch without fighting the chassis; this keeps them from passing through it instead).
            c.AtStop = KeepOut_(log, c, wKeep, dt);

            // Safety cap: a hooked log never gets flung (whatever went wrong, it can't fly off).
            Vector3 rel = log.LinearVelocity - VelocityAt(log.GlobalPosition);
            if (rel.Length() > MaxRelSpeed.Value)
                log.LinearVelocity = VelocityAt(log.GlobalPosition) + rel.Normalized() * MaxRelSpeed.Value;

            // Reeling: shorten while the winch can beat the pull and the end isn't up against the arch; pay out freely.
            if (_reel > 0 && c.Tension < pull && !c.AtStop) c.Length = Mathf.Max(MinCable.Value, Mathf.Min(c.Length, dist + 0.3f) - WinchSpeed * dt);
            else if (_reel > 0 && c.AtStop) c.Length = Mathf.Max(c.Length, Mathf.Min(dist, maxLen)); // hold, don't keep winding against the stop
            else if (_reel < 0) c.Length = Mathf.Min(maxLen, c.Length + WinchSpeed * 1.5f * dt);
        }
    }

    /// <summary>Velocity of a point fixed to the skidder.</summary>
    private Vector3 VelocityAt(Vector3 world) => LinearVelocity + AngularVelocity.Cross(world - ToGlobal(CenterOfMass));

    private static Vector3 LogVelocityAt(TreePiece log, Vector3 world) =>
        log.LinearVelocity + log.AngularVelocity.Cross(world - log.ToGlobal(log.CenterOfMass));

    /// <summary>Inverse mass felt when pushing a body at a point along a direction (mass plus the turning it allows).</summary>
    private static float InvMassAt(RigidBody3D body, Vector3 point, Vector3 dir)
    {
        Vector3 r = point - body.ToGlobal(body.CenterOfMass);
        Vector3 rn = r.Cross(dir);
        return 1f / body.Mass + rn.Dot(body.GetInverseInertiaTensor() * rn);
    }

    /// <summary>Effective mass of the log-skidder pair along a direction at the two points.</summary>
    private float PairMass(TreePiece log, Vector3 logPoint, Vector3 ownPoint, Vector3 dir) =>
        1f / Mathf.Max(1e-6f, InvMassAt(log, logPoint, dir) + InvMassAt(this, ownPoint, dir));

    /// <summary>
    /// Pushes a hooked log's axis out of <see cref="KeepOut"/> (backwards, sideways or up; never forward or down into
    /// the ground). Returns true when the choked end is up against it (the winch is fully in).
    /// </summary>
    private bool KeepOut_(TreePiece log, Cable c, float w, float dt)
    {
        var (a, b) = log.AxisWorld();
        float len = a.DistanceTo(b);
        // Cheap reject: the whole log is far from the skidder.
        Vector3 mid = (a + b) * 0.5f;
        if (mid.DistanceTo(GlobalPosition) > len * 0.5f + 4.5f + log.Radius) return false;

        float pad = log.Radius;
        Vector3 grab = log.ToGlobal(c.Local);
        bool atStop = InsideDepth(grab, pad + 0.05f) > 0f; // the choked end is touching: fully reeled in
        int samples = Mathf.Clamp(Mathf.CeilToInt(len / 0.5f), 2, 40);
        var basis = GlobalBasis;
        var lo = KeepOut.Position - Vector3.One * pad;
        var hi = KeepOut.End + Vector3.One * pad;
        _inside.Clear();
        for (int i = 0; i <= samples; i++)
        {
            Vector3 p = a.Lerp(b, i / (float)samples);
            var l = ToLocal(p);
            if (l.X > lo.X && l.X < hi.X && l.Y > lo.Y && l.Y < hi.Y && l.Z > lo.Z && l.Z < hi.Z) _inside.Add((p, l));
        }
        // The push is shared by the points inside, so a log lying along the body isn't pushed many times over.
        foreach (var (p, l) in _inside)
        {
            // Way out: the shallowest of rear, left, right and top.
            float dz = hi.Z - l.Z, dxp = hi.X - l.X, dxn = l.X - lo.X, dy = hi.Y - l.Y;
            float depth = dz; Vector3 outLocal = Vector3.Back;
            if (dxp < depth) { depth = dxp; outLocal = Vector3.Right; }
            if (dxn < depth) { depth = dxn; outLocal = Vector3.Left; }
            if (dy < depth) { depth = dy; outLocal = Vector3.Up; }
            Vector3 n = (basis * outLocal).Normalized();
            float mEff = PairMass(log, p, p, n) / _inside.Count;
            float approaching = -(LogVelocityAt(log, p) - VelocityAt(p)).Dot(n);
            float push = mEff * (w * w * depth + 2f * w * Mathf.Max(0f, approaching));
            push = Mathf.Min(push, CableMax.Value);
            log.ApplyForce(n * push, p - log.GlobalPosition);
            ApplyForce(-n * push, p - GlobalPosition);
        }
        return atStop;
    }
    private readonly List<(Vector3 World, Vector3 Local)> _inside = new();

    public override void _Process(double delta)
    {
        if (_cables.Count > 0) DrawCables();
    }

    private void DrawCables()
    {
        _cableImm.ClearSurfaces();
        _cableImm.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        Vector3 a = GetGlobalTransformInterpolated() * Fairlead;
        foreach (var c in _cables)
            if (IsInstanceValid(c.Log)) Tube(a, c.Log.GetGlobalTransformInterpolated() * c.Local, c.Length);
        _cableImm.SurfaceEnd();
    }

    private void Tube(Vector3 a, Vector3 b, float length)
    {
        float d = a.DistanceTo(b);
        float sag = d < length ? 0.5f * Mathf.Sqrt(length * length - d * d) : 0f;
        const int segments = 12, sides = 4;
        float r = CableThickness.Value;
        var pts = new Vector3[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float t = (float)i / segments;
            pts[i] = a.Lerp(b, t) + Vector3.Down * (sag * 4f * t * (1f - t));
        }
        for (int i = 0; i < segments; i++)
        {
            Vector3 p0 = pts[i], p1 = pts[i + 1];
            Vector3 axis = (p1 - p0).Normalized();
            Vector3 s = axis.Cross(Mathf.Abs(axis.Y) > 0.9f ? Vector3.Right : Vector3.Up).Normalized();
            Vector3 u = s.Cross(axis);
            for (int k = 0; k < sides; k++)
            {
                float a0 = Mathf.Tau * k / sides, a1 = Mathf.Tau * (k + 1) / sides;
                Vector3 n0 = s * Mathf.Cos(a0) + u * Mathf.Sin(a0), n1 = s * Mathf.Cos(a1) + u * Mathf.Sin(a1);
                _cableImm.SurfaceSetNormal(n0); _cableImm.SurfaceAddVertex(p0 + n0 * r);
                _cableImm.SurfaceSetNormal(n0); _cableImm.SurfaceAddVertex(p1 + n0 * r);
                _cableImm.SurfaceSetNormal(n1); _cableImm.SurfaceAddVertex(p1 + n1 * r);
                _cableImm.SurfaceSetNormal(n0); _cableImm.SurfaceAddVertex(p0 + n0 * r);
                _cableImm.SurfaceSetNormal(n1); _cableImm.SurfaceAddVertex(p1 + n1 * r);
                _cableImm.SurfaceSetNormal(n1); _cableImm.SurfaceAddVertex(p0 + n1 * r);
            }
        }
    }

    private static float EndHeight(Cable c)
    {
        var p = c.Log.ToGlobal(c.Local);
        return p.Y - Game.Instance.Sim.World.Height(p.X, p.Z);
    }

    /// <summary>One line for vehicle.info.</summary>
    public string Describe()
    {
        var comps = string.Join(" ", _wheels.Select(w => w.Grounded ? $"{w.Comp:0.00}" : "air"));
        var load = _cables.Count == 0 ? "no logs" : $"{_cables.Count} log(s), {LoadMass:0} kg, cables {string.Join("/", _cables.Select(c => $"{c.Length:0.0}m@{c.Tension / 1000f:0}kN end {EndHeight(c):0.0}m up{(c.AtStop ? " (fully in)" : "")}"))}{(Stalled ? " STALLED" : "")}";
        return $"#{VehicleId} at {GlobalPosition:F1}, {ForwardSpeed * 3.6f:0.0} km/h, steer {_steerAngle * 57.3f:0}°, wheels {comps}, {(Upright ? "upright" : "FLIPPED")}{(ParkingBrake ? $", PARKED (held {ParkShove * 100:0} cm off)" : "")}, {(Sleeping ? "asleep" : "awake")}, {load}";
    }
}
