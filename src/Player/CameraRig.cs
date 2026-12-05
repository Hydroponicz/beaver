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

    private Node3D _target = null!;
    private Node3D _pitch = null!;
    private SpringArm3D _arm = null!;
    private float _yaw;
    private float _pitchRad = Mathf.DegToRad(-12f);
    private float _blend; // 0 = third person, 1 = first person

    public Camera3D Camera { get; private set; } = null!;
    public float Yaw => _yaw;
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
        Camera = new Camera3D { Name = "Camera", Fov = Fov.Value, Near = 0.05f, Far = 2000f };
        _arm.AddChild(Camera);

        _yaw = target.GlobalRotation.Y;
        _blend = FirstPerson.Value ? 1f : 0f;
    }

    public override void _Ready() => Camera.MakeCurrent();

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
        GlobalPosition = feet + Vector3.Up * Mathf.Lerp(PivotHeight.Value, EyeHeight.Value, t);
        Rotation = new Vector3(0, _yaw, 0);
        _pitch.Rotation = new Vector3(_pitchRad, 0, 0);
        _arm.SpringLength = Mathf.Lerp(Distance.Value, 0f, t);
        _arm.Position = new Vector3(Mathf.Lerp(Shoulder.Value, 0f, t), 0, 0);
        Camera.Fov = Fov.Value;
    }
}
