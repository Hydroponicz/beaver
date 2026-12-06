using System.Collections.Generic;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Core;
using Godot;

namespace Beaver.Player;

/// <summary>
/// Third-person over-the-shoulder camera with an optional first-person mode.
/// Lives as a top-level node that follows the player's interpolated position every frame,
/// so it stays smooth at any frame rate. Spring arm keeps it out of walls.
/// </summary>
public partial class CameraRig : Node3D
{
    public static readonly CVar<float> MouseSensitivity =
        new CVar<float>("cam.mouse_sens", 0.12f, "Mouse look sensitivity (degrees per pixel)", CVarFlags.Archive).WithRange(0.01f, 2f);
    public static readonly CVar<float> StickSensitivity =
        new CVar<float>("cam.stick_sens", 200f, "Gamepad look speed (degrees per second at full tilt)", CVarFlags.Archive).WithRange(10f, 1000f);
    public static readonly CVar<float> StickCurve =
        new CVar<float>("cam.stick_curve", 2f, "Gamepad look response curve (1 = linear, higher = finer aim near center)", CVarFlags.Archive).WithRange(1f, 4f);
    public static readonly CVar<bool> InvertY =
        new("cam.invert_y", false, "Invert vertical look", CVarFlags.Archive);
    public static readonly CVar<float> Fov =
        new CVar<float>("cam.fov", 70f, "Field of view (degrees)", CVarFlags.Archive).WithRange(40f, 120f);
    public static readonly CVar<float> Distance =
        new CVar<float>("cam.distance", 3.6f, "Third-person camera distance (m)").WithRange(1f, 15f);
    public static readonly CVar<float> Shoulder =
        new CVar<float>("cam.shoulder", 0.55f, "Over-the-shoulder side offset (m)").WithRange(-2f, 2f);
    public static readonly CVar<float> PivotHeight =
        new CVar<float>("cam.height", 1.55f, "Camera pivot height above the player's feet (m)").WithRange(0.5f, 3f);
    public static readonly CVar<float> EyeHeight =
        new CVar<float>("cam.eye_height", 1.65f, "First-person eye height (m)").WithRange(0.5f, 3f);
    public static readonly CVar<float> TransitionSpeed =
        new CVar<float>("cam.transition", 10f, "Speed of switching between first and third person").WithRange(1f, 50f);
    public static readonly CVar<bool> FirstPerson =
        new("cam.first_person", false, "First-person view (V / R3 toggles)", CVarFlags.Archive);

    private static readonly CVar<bool> DragFrame =
        new("cam.drag_frame", true, "Pull the camera back while dragging so every roped log stays in view", CVarFlags.Archive);
    private static readonly CVar<float> DragMax =
        new CVar<float>("cam.drag_max", 7f, "Most the camera pulls back while dragging (m)").WithRange(0f, 60f);
    private static readonly CVar<float> DragTilt =
        new CVar<float>("cam.drag_tilt", 10f, "Extra downward tilt (degrees) at full pull-back, so logs behind you show").WithRange(0f, 45f);
    private static readonly CVar<float> DragRaise =
        new CVar<float>("cam.drag_raise", 0.3f, "Camera pivot rises this much per m of pull-back").WithRange(0f, 2f);
    private static readonly CVar<float> DragSpeed =
        new CVar<float>("cam.drag_speed", 2.5f, "How quickly the camera pulls back and returns").WithRange(0.1f, 20f);
    private static readonly CVar<float> DragMargin =
        new CVar<float>("cam.drag_margin", 0.9f, "Keep framed points within this share of the screen (1 = edge)").WithRange(0.3f, 1f);

    private static readonly CVar<float> CollideReturn =
        new CVar<float>("cam.collide_return", 3f, "How quickly the camera eases back out once a tree is no longer in the way").WithRange(0.2f, 50f);

    private static readonly CVar<float> VehicleDistance =
        new CVar<float>("cam.vehicle_distance", 8.5f, "Chase camera distance behind a vehicle (m)").WithRange(2f, 40f);
    private static readonly CVar<float> VehicleHeight =
        new CVar<float>("cam.vehicle_height", 2.6f, "Chase camera pivot height above the vehicle (m)").WithRange(0f, 10f);
    private static readonly CVar<float> VehicleFollow =
        new CVar<float>("cam.vehicle_follow", 2.2f, "How quickly the chase camera swings back behind the vehicle (0 = never)").WithRange(0f, 20f);
    private static readonly CVar<float> VehicleRecenterDelay =
        new CVar<float>("cam.vehicle_recenter", 1.2f, "Seconds after you last looked around before the chase camera swings back behind").WithRange(0f, 30f);
    private static readonly CVar<float> VehiclePitch =
        new CVar<float>("cam.vehicle_pitch", -14f, "Pitch the chase camera settles to (degrees)").WithRange(-60f, 30f);
    private static readonly CVar<float> VehicleFov =
        new CVar<float>("cam.vehicle_fov", 7f, "Extra field of view at top speed (degrees): a sense of speed").WithRange(0f, 40f);

    public static readonly CVar<float> ShakeStrength =
        new CVar<float>("cam.shake", 1f, "Screen shake strength (0 = off, accessibility)", CVarFlags.Archive).WithRange(0f, 2f);
    private static readonly CVar<float> ShakeMaxAngle =
        new CVar<float>("cam.shake_angle", 3.5f, "Max shake rotation (degrees) at full trauma").WithRange(0f, 20f);
    private static readonly CVar<float> ShakeDecay =
        new CVar<float>("cam.shake_decay", 2.2f, "How fast shake fades (trauma per second)").WithRange(0.1f, 20f);

    /// <summary>The active local camera rig (for shake from anywhere).</summary>
    public static CameraRig? Current { get; private set; }

    private float _trauma;
    private float _fovKick;
    private float _shakeTime;
    private Node3D _mount = null!;
    private Node3D _target = null!;
    private Node3D _pitch = null!;
    private SpringArm3D _arm = null!;
    private float _yaw;
    private float _pitchRad = Mathf.DegToRad(-12f);
    private float _blend; // 0 = third person, 1 = first person
    private Beaver.Vehicles.Skidder? _vehicle;
    private float _sinceLook = 99f;
    private float _speedFov;
    private float _lastVehicleYaw;
    private float _treeClear = float.MaxValue; // smoothed arm length allowed by trees

    public Camera3D Camera { get; private set; } = null!;
    /// <summary>Extra camera height (m), e.g. negative while knocked down.</summary>
    public float HeightOffset { get; set; }
    public float Yaw => _yaw;

    /// <summary>World points to keep in view (the ends of dragged logs). Set every frame by whoever needs it; empty = normal camera.</summary>
    public List<Vector3> FramePoints { get; } = new();
    /// <summary>Current pull-back (m) from framing.</summary>
    public float FrameExtra => _extra;
    private float _extra;
    /// <summary>Face a direction instantly (restoring a save).</summary>
    public void SetYaw(float yaw) => _yaw = Mathf.Wrap(yaw, -Mathf.Pi, Mathf.Pi);
    public bool IsFirstPerson => FirstPerson.Value;

    /// <summary>Camera-relative flat basis for movement.</summary>
    public Basis YawBasis => new(Vector3.Up, _yaw);

    public void Init(Node3D target, Rid excludeFromCollision)
    {
        _target = target;
        TopLevel = true;
        PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off;

        _pitch = new Node3D { Name = "Pitch" };
        AddChild(_pitch);
        _arm = new SpringArm3D { Name = "SpringArm", SpringLength = Distance.Value, Margin = 0.2f };
        _arm.AddExcludedObject(excludeFromCollision);
        _pitch.AddChild(_arm);
        // The spring arm overwrites its child's transform, so the camera sits on a mount
        // and shake rotates the camera relative to it.
        _mount = new Node3D { Name = "Mount" };
        _arm.AddChild(_mount);
        Camera = new Camera3D { Name = "Camera", Fov = Fov.Value, Near = 0.05f, Far = 2000f };
        _mount.AddChild(Camera);

        _yaw = target.GlobalRotation.Y;
        _blend = FirstPerson.Value ? 1f : 0f;
    }

    public override void _Ready()
    {
        Camera.MakeCurrent();
        Current = this;
    }

    public override void _ExitTree()
    {
        if (Current == this) Current = null;
    }

    /// <summary>Adds screen shake (0-1). Shake intensity is trauma², so small hits stay subtle.</summary>
    public void AddTrauma(float amount) => _trauma = Mathf.Clamp(_trauma + amount, 0f, 1f);

    /// <summary>Momentary FOV change in degrees (negative = punch in).</summary>
    public void KickFov(float degrees) => _fovKick += degrees;

    /// <summary>Shake the local camera from a world-space event, fading with distance.</summary>
    public static void ShakeAt(Vector3 source, float amount, float radius)
    {
        if (Current == null) return;
        float d = Current.GlobalPosition.DistanceTo(source);
        float falloff = 1f - Mathf.Clamp(d / radius, 0f, 1f);
        if (falloff > 0) Current.AddTrauma(amount * falloff * falloff);
    }

    public void ToggleView() => FirstPerson.Value = !FirstPerson.Value;

    /// <summary>Chase a vehicle (null = back to the player). The camera swings behind it when you stop looking around.</summary>
    public void FollowVehicle(Beaver.Vehicles.Skidder? vehicle)
    {
        if (_vehicle != null && IsInstanceValid(_vehicle)) _arm.RemoveExcludedObject(_vehicle.GetRid());
        _vehicle = vehicle;
        if (vehicle == null) return;
        _arm.AddExcludedObject(vehicle.GetRid());
        _lastVehicleYaw = HeadingYaw(vehicle.GlobalBasis);
        _sinceLook = 99f;
    }

    /// <summary>Camera yaw that looks the way a vehicle faces.</summary>
    private static float HeadingYaw(Basis b)
    {
        var fwd = -b.Z;
        return new Vector2(fwd.X, fwd.Z).LengthSquared() < 1e-4f ? 0f : Mathf.Atan2(-fwd.X, -fwd.Z);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Game.Instance.GameplayInputBlocked) return;
        if (e is InputEventMouseMotion motion && Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Captured)
        {
            float sens = Mathf.DegToRad(MouseSensitivity.Value);
            AddLook(-motion.Relative.X * sens, -motion.Relative.Y * sens * (InvertY ? -1f : 1f));
            GetViewport().SetInputAsHandled();
        }
        else if (e.IsActionPressed(Actions.ToggleView))
        {
            ToggleView();
            GetViewport().SetInputAsHandled();
        }
    }

    private void AddLook(float yawDelta, float pitchDelta)
    {
        if (yawDelta != 0f || pitchDelta != 0f) _sinceLook = 0f;
        _yaw = Mathf.Wrap(_yaw + yawDelta, -Mathf.Pi, Mathf.Pi);
        float min = Mathf.DegToRad(IsFirstPerson ? -88f : -75f);
        float max = Mathf.DegToRad(IsFirstPerson ? 88f : 60f);
        _pitchRad = Mathf.Clamp(_pitchRad + pitchDelta, min, max);
    }

    public override void _Process(double delta)
    {
        if (_target == null) return;
        // Camera uses real time so it stays responsive in slow motion (timescale).
        float realDelta = (float)(delta / Mathf.Max(Engine.TimeScale, 0.0001));

        if (!Game.Instance.GameplayInputBlocked)
        {
            Vector2 stick = Godot.Input.GetVector(Actions.LookLeft, Actions.LookRight, Actions.LookUp, Actions.LookDown);
            if (stick != Vector2.Zero)
            {
                // Response curve: small deflection = precise aim, full deflection = fast turn.
                float mag = Mathf.Pow(Mathf.Min(stick.Length(), 1f), StickCurve.Value);
                stick = stick.Normalized() * mag;
                float speed = Mathf.DegToRad(StickSensitivity.Value) * realDelta;
                AddLook(-stick.X * speed, -stick.Y * speed * (InvertY ? -1f : 1f));
            }
        }

        float targetBlend = IsFirstPerson ? 1f : 0f;
        _blend = Mathf.MoveToward(_blend, targetBlend, TransitionSpeed.Value * realDelta * 0.5f);
        float t = Mathf.SmoothStep(0f, 1f, _blend);

        Vector3 pivot;
        float speedFov = 0f;
        if (_vehicle != null && !IsInstanceValid(_vehicle)) _vehicle = null;
        if (_vehicle != null)
        {
            var vt = _vehicle.GetGlobalTransformInterpolated();
            pivot = (vt.Origin + Vector3.Up * VehicleHeight.Value).Lerp(vt * Beaver.Vehicles.Skidder.Eye, t);
            // The view turns with the vehicle; in third person it also swings back behind once you stop looking around.
            float heading = HeadingYaw(vt.Basis);
            _yaw = Mathf.Wrap(_yaw + Mathf.AngleDifference(_lastVehicleYaw, heading) * t, -Mathf.Pi, Mathf.Pi);
            _lastVehicleYaw = heading;
            _sinceLook += realDelta;
            float speed = _vehicle.LinearVelocity.Length();
            if (_sinceLook > VehicleRecenterDelay.Value && VehicleFollow.Value > 0f)
            {
                float k = Mathf.Clamp(speed / 3f, 0f, 1f) * (1f - t);
                float follow = 1f - Mathf.Exp(-VehicleFollow.Value * k * realDelta);
                _yaw = Mathf.LerpAngle(_yaw, heading, follow);
                _pitchRad = Mathf.LerpAngle(_pitchRad, Mathf.DegToRad(VehiclePitch.Value), follow * 0.6f);
            }
            speedFov = VehicleFov.Value * Mathf.Clamp(Mathf.Abs(_vehicle.ForwardSpeed) / 10f, 0f, 1f);
        }
        else
        {
            Vector3 feet = _target.GetGlobalTransformInterpolated().Origin;
            pivot = feet + Vector3.Up * (Mathf.Lerp(PivotHeight.Value, EyeHeight.Value, t) + HeightOffset);
        }
        float wantExtra = DragFrame.Value && !IsFirstPerson && FramePoints.Count > 0 ? SolveFrame(pivot) : 0f;
        _extra = Mathf.Lerp(_extra, wantExtra, 1f - Mathf.Exp(-DragSpeed.Value * realDelta));
        if (_extra < 0.01f) _extra = 0f;
        GlobalPosition = pivot + Vector3.Up * (_extra * DragRaise.Value * (1f - t));
        Rotation = new Vector3(0, _yaw, 0);
        _pitch.Rotation = new Vector3(_pitchRad - TiltFor(_extra) * (1f - t), 0, 0);
        _arm.Position = new Vector3(_vehicle != null ? 0f : Mathf.Lerp(Shoulder.Value, 0f, t), 0, 0);
        float want = (_vehicle != null ? VehicleDistance.Value : Distance.Value) + _extra;
        _arm.SpringLength = Mathf.Lerp(Mathf.Min(want, TreeClearance(want, realDelta)), 0f, t);
        // Shake (real time, so slow-mo doesn't freeze it).
        _trauma = Mathf.MoveToward(_trauma, 0f, ShakeDecay.Value * realDelta);
        _shakeTime += realDelta;
        float shake = _trauma * _trauma * ShakeStrength.Value * Mathf.DegToRad(ShakeMaxAngle.Value);
        Camera.Rotation = shake <= 0 ? Vector3.Zero : new Vector3(
            shake * Noise(_shakeTime, 0.0f),
            shake * Noise(_shakeTime, 1.7f),
            shake * Noise(_shakeTime, 3.1f) * 0.6f);

        _fovKick = Mathf.Lerp(_fovKick, 0f, 1f - Mathf.Exp(-14f * realDelta));
        _speedFov = Mathf.Lerp(_speedFov, speedFov, 1f - Mathf.Exp(-3f * realDelta));
        Camera.Fov = Fov.Value + _fovKick + _speedFov;
    }

    /// <summary>
    /// Arm length that keeps the camera out of trees: snaps in at once (so you never look through bark),
    /// eases back out at <c>cam.collide_return</c> so walking past a tree doesn't make the view pump.
    /// </summary>
    private float TreeClearance(float want, float realDelta)
    {
        if (_blend >= 1f) { _treeClear = want; return want; }
        _treeClear = Mathf.Min(_treeClear, want);
        var xf = _arm.GlobalTransform;
        float clear = CameraOcclusion.Clear(xf.Origin, xf.Basis.Z.Normalized(), want);
        if (clear < _treeClear) _treeClear = clear;
        else _treeClear = Mathf.Lerp(_treeClear, clear, 1f - Mathf.Exp(-CollideReturn.Value * realDelta));
        return _treeClear;
    }

    [ConCommand("cam.info", "Third-person camera: wanted arm length, room the trees leave, and actual distance")]
    private static string InfoCmd()
    {
        if (Current is not { } rig || rig._arm == null) return "No camera.";
        var xf = rig._arm.GlobalTransform;
        float want = Distance.Value + rig._extra;
        float clear = CameraOcclusion.Clear(xf.Origin, xf.Basis.Z.Normalized(), want);
        return $"Arm wants {want:0.00} m, trees leave {clear:0.00} m (smoothed {Mathf.Min(rig._treeClear, want):0.00}), " +
               $"camera at {rig.Camera.GlobalPosition.DistanceTo(xf.Origin):0.00} m";
    }

    private static float TiltFor(float extra) =>
        DragMax.Value <= 0 ? 0f : Mathf.DegToRad(DragTilt.Value) * Mathf.Clamp(extra / Mathf.Max(4f, DragMax.Value * 0.5f), 0f, 1f);

    /// <summary>
    /// Smallest extra arm length (0..cam.drag_max) at which every <see cref="FramePoints"/> point is on screen,
    /// using the camera the rig would have at that length (raised pivot, extra tilt).
    /// </summary>
    private float SolveFrame(Vector3 pivot)
    {
        using var _ = Profiler.Measure("Camera.Frame");
        float vHalf = Mathf.DegToRad(Fov.Value) * 0.5f;
        var vp = GetViewport().GetVisibleRect().Size;
        float aspect = vp.Y > 0 ? vp.X / vp.Y : 16f / 9f;
        float tanV = Mathf.Tan(vHalf) * DragMargin.Value, tanH = Mathf.Tan(vHalf) * aspect * DragMargin.Value;
        var yawBasis = new Basis(Vector3.Up, _yaw);
        for (float extra = 0f; ; extra += 0.5f)
        {
            if (extra >= DragMax.Value) return DragMax.Value;
            var basis = yawBasis * new Basis(Vector3.Right, _pitchRad - TiltFor(extra));
            var cam = pivot + Vector3.Up * (extra * DragRaise.Value) + basis * new Vector3(Shoulder.Value, 0, Distance.Value + extra);
            bool all = true;
            foreach (var p in FramePoints)
            {
                var local = basis.Inverse() * (p - cam);
                float depth = -local.Z;
                if (depth < 0.5f || Mathf.Abs(local.X) > depth * tanH || Mathf.Abs(local.Y) > depth * tanV) { all = false; break; }
            }
            if (all) return extra;
        }
    }

    /// <summary>Points the camera's center at a world position (accounts for the shoulder offset).</summary>
    public void LookAtPoint(Vector3 target)
    {
        float t = IsFirstPerson ? 1f : 0f;
        float height = Mathf.Lerp(PivotHeight.Value, EyeHeight.Value, t);
        float dist = Mathf.Lerp(Distance.Value, 0f, t), shoulder = Mathf.Lerp(Shoulder.Value, 0f, t);
        Vector3 pivot = _target.GlobalPosition + Vector3.Up * height;
        for (int i = 0; i < 6; i++)
        {
            var yawBasis = new Basis(Vector3.Up, _yaw);
            var camPos = pivot + yawBasis * (new Vector3(shoulder, 0, 0) + new Basis(Vector3.Right, _pitchRad) * new Vector3(0, 0, dist));
            var d = (target - camPos).Normalized();
            _yaw = Mathf.Atan2(-d.X, -d.Z);
            _pitchRad = Mathf.Asin(Mathf.Clamp(d.Y, -1f, 1f));
        }
    }

    [ConCommand("lookat", "Aim the camera at a world point: lookat <x> <y> <z>")]
    private static string LookAtCmd(float x, float y, float z)
    {
        if (Current == null) return "No camera.";
        Current.LookAtPoint(new Vector3(x, y, z));
        return null!;
    }

    private static float Noise(float t, float seed) =>
        0.6f * Mathf.Sin(t * 37f + seed * 11f) + 0.4f * Mathf.Sin(t * 61f + seed * 23f);
}
