using Beaver.Debugging;
using Beaver.Input;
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

    public Camera3D Camera { get; private set; } = null!;
    /// <summary>Extra camera height (m), e.g. negative while knocked down.</summary>
    public float HeightOffset { get; set; }
    public float Yaw => _yaw;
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

        Vector3 feet = _target.GetGlobalTransformInterpolated().Origin;
        GlobalPosition = feet + Vector3.Up * (Mathf.Lerp(PivotHeight.Value, EyeHeight.Value, t) + HeightOffset);
        Rotation = new Vector3(0, _yaw, 0);
        _pitch.Rotation = new Vector3(_pitchRad, 0, 0);
        _arm.SpringLength = Mathf.Lerp(Distance.Value, 0f, t);
        _arm.Position = new Vector3(Mathf.Lerp(Shoulder.Value, 0f, t), 0, 0);
        // Shake (real time, so slow-mo doesn't freeze it).
        _trauma = Mathf.MoveToward(_trauma, 0f, ShakeDecay.Value * realDelta);
        _shakeTime += realDelta;
        float shake = _trauma * _trauma * ShakeStrength.Value * Mathf.DegToRad(ShakeMaxAngle.Value);
        Camera.Rotation = shake <= 0 ? Vector3.Zero : new Vector3(
            shake * Noise(_shakeTime, 0.0f),
            shake * Noise(_shakeTime, 1.7f),
            shake * Noise(_shakeTime, 3.1f) * 0.6f);

        _fovKick = Mathf.Lerp(_fovKick, 0f, 1f - Mathf.Exp(-14f * realDelta));
        Camera.Fov = Fov.Value + _fovKick;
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
