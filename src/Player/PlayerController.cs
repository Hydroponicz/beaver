using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Godot;

namespace Beaver.Player;

/// <summary>
/// Third-person character controller (placeholder capsule until we have a Meshy character).
/// Camera-relative movement, sprint, jump, coyote time, jump buffering, and a noclip fly
/// mode for testing.
/// </summary>
public partial class PlayerController : CharacterBody3D
{
    public static PlayerController? Local { get; private set; }

    private static readonly CVar<float> WalkSpeed = new CVar<float>("player.walk_speed", 4.5f, "Walk speed (m/s)", CVarFlags.Cheat).WithRange(0f, 50f);
    private static readonly CVar<float> SprintSpeed = new CVar<float>("player.sprint_speed", 7.5f, "Sprint speed (m/s)", CVarFlags.Cheat).WithRange(0f, 100f);
    private static readonly CVar<float> JumpVelocity = new CVar<float>("player.jump", 5.2f, "Jump velocity (m/s)", CVarFlags.Cheat).WithRange(0f, 50f);
    private static readonly CVar<float> Acceleration = new CVar<float>("player.accel", 14f, "Ground acceleration").WithRange(0.1f, 100f);
    private static readonly CVar<float> AirControl = new CVar<float>("player.air_control", 0.3f, "Air control (0-1)").WithRange(0f, 1f);
    private static readonly CVar<float> TurnSpeed = new CVar<float>("player.turn_speed", 12f, "How fast the body turns toward movement").WithRange(0.1f, 50f);
    private static readonly CVar<float> GravityScale = new CVar<float>("player.gravity", 1.6f, "Gravity multiplier (higher = snappier jumps)").WithRange(0f, 10f);
    private static readonly CVar<float> CoyoteTime = new CVar<float>("player.coyote", 0.12f, "Grace time to jump after leaving a ledge (s)").WithRange(0f, 1f);
    private static readonly CVar<float> JumpBuffer = new CVar<float>("player.jump_buffer", 0.12f, "Jump pressed slightly early still counts (s)").WithRange(0f, 1f);
    private static readonly CVar<float> PushForce = new CVar<float>("player.push_force", 2000f, "Force (N) the player pushes physics objects with, e.g. logs. 0 = off").WithRange(0f, 100000f);
    private static readonly CVar<float> PushMaxSpeed = new CVar<float>("player.push_max_speed", 1.4f, "Pushed objects won't be shoved faster than this (m/s)").WithRange(0f, 50f);
    private static readonly CVar<float> MaxSlope = new CVar<float>("player.max_slope", 46f, "Steepest slope you can walk up (degrees)").WithRange(5f, 89f);
    private static readonly CVar<float> SnapLength = new CVar<float>("player.floor_snap", 0.5f, "Sticks you to the ground when walking down slopes (m)").WithRange(0f, 2f);
    private static readonly CVar<float> NoclipSpeed = new CVar<float>("player.noclip_speed", 15f, "Noclip fly speed (m/s)").WithRange(1f, 500f);

    private float _gravity;
    private float _coyoteTimer;
    private float _jumpBufferTimer;
    private MeshInstance3D _body = null!;
    private CollisionShape3D _collider = null!;

    public CameraRig Rig { get; private set; } = null!;
    public Beaver.Tools.AxeTool Axe { get; private set; } = null!;
    /// <summary>The chainsaw (always created; usable once bought).</summary>
    public Beaver.Tools.ChainsawTool Saw { get; private set; } = null!;
    /// <summary>The tool in your hands right now: the HUD, timber card and felling guide read its target.</summary>
    public Beaver.Tools.IChopTool Tool => Saw.Equipped ? Saw : Axe;
    public Beaver.Tools.LogDragger Dragger { get; private set; } = null!;
    public Knockdown Knockdown { get; private set; } = null!;

    /// <summary>Set by tools while in use: the body turns to face where the camera looks.</summary>
    public bool FaceCamera { get; set; }

    /// <summary>Movement speed multiplier (tools slow you while swinging).</summary>
    public float SpeedMultiplier { get; set; } = 1f;

    /// <summary>Movement speed multiplier from dragging a heavy log.</summary>
    public float DragSpeedMultiplier { get; set; } = 1f;
    /// <summary>Share of the sprint bonus you keep while dragging (0 = heavy load: sprinting does nothing).</summary>
    public float DragSprintFactor { get; set; } = 1f;
    /// <summary>Set while dragging: horizontal direction from the log toward you. Movement that way is cut by <see cref="LeashFactor"/>.</summary>
    public Vector3 LeashDirection { get; set; }
    public float LeashFactor { get; set; }

    /// <summary>Roughly chest height: origin for tool reach checks.</summary>
    public Vector3 Chest => GlobalPosition + Vector3.Up * 1.2f;
    public bool Noclip { get; private set; }
    /// <summary>The vehicle you're driving, or null (on foot).</summary>
    public Beaver.Vehicles.Skidder? Vehicle { get; private set; }
    public bool InVehicle => Vehicle != null;
    public Vector3 SpawnPoint { get; set; }

    public override void _Ready()
    {
        Local = this;
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity").AsDouble();
        SpawnPoint = GlobalPosition;
        FloorConstantSpeed = true; // same speed up and down hills
        ApplyFloorSettings();
        MaxSlope.Changed += ApplyFloorSettings;
        SnapLength.Changed += ApplyFloorSettings;

        _collider = new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.35f, Height = 1.8f }, Position = new Vector3(0, 0.9f, 0) };
        AddChild(_collider);

        // Placeholder body: capsule + "nose" so facing direction is visible.
        var mat = new StandardMaterial3D { AlbedoColor = new Color("E0A030") };
        _body = new MeshInstance3D { Mesh = new CapsuleMesh { Radius = 0.35f, Height = 1.8f }, Position = new Vector3(0, 0.9f, 0) };
        _body.MaterialOverride = mat;
        AddChild(_body);
        var nose = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.2f, 0.12f, 0.25f) }, Position = new Vector3(0, 0.65f, -0.35f) };
        nose.MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("2E2E33") };
        _body.AddChild(nose);

        CollisionLayer = Beaver.Core.Layers.Player;
        CollisionMask = Beaver.Core.Layers.World | Beaver.Core.Layers.Trees | Beaver.Core.Layers.Vehicles;
        // Logs never carry you along (no riding a sliding log downhill); you just stand on them.
        PlatformFloorLayers = Beaver.Core.Layers.World;
        PlatformWallLayers = 0;
        PlatformOnLeave = PlatformOnLeaveEnum.DoNothing;

        Axe = new Beaver.Tools.AxeTool { Name = "Axe" };
        AddChild(Axe);
        Saw = new Beaver.Tools.ChainsawTool { Name = "Chainsaw" };
        AddChild(Saw);
        Dragger = new Beaver.Tools.LogDragger { Name = "Dragger" };
        AddChild(Dragger);
        Knockdown = new Knockdown { Name = "Knockdown" };
        Knockdown.Init(this, _body, 0.35f, 1.8f);
        AddChild(Knockdown);

        Rig = new CameraRig { Name = "CameraRig" };
        Rig.Init(this, GetRid());
        AddChild(Rig);
        CameraRig.FirstPerson.Changed += UpdateBodyVisibility;
        UpdateBodyVisibility();
        SetRenderLayer(this, Beaver.Core.RenderLayers.Player);

        Game.Instance.SetMouseCaptured(true);
        Game.Instance.BeforeSave += RecordPose;
        Game.Instance.Events.Subscribe<Beaver.Sim.StateLoaded>(OnStateLoaded);
        Game.Instance.Events.Subscribe<Beaver.Sim.UpgradeChanged>(OnUpgradeChanged);
        RestorePose();
    }

    /// <summary>Write where you stand into the sim, so the save puts you back there.</summary>
    private void RecordPose()
    {
        // In a vehicle: save where you'd step out, so loading doesn't put you inside it.
        var p = Vehicle != null && Beaver.Vehicles.VehicleManager.Instance is { } vm ? vm.ExitPoint(Vehicle) : GlobalPosition;
        Game.Instance.Sim.Execute(new Beaver.Sim.SetPlayerPoseCommand(p.X, p.Y, p.Z, Rig.Yaw));
    }

    private void OnStateLoaded(Beaver.Sim.StateLoaded e)
    {
        CallDeferred(MethodName.RestorePose);
        if (!OwnsChainsaw) Equip(Axe);
    }

    // ------------------------------------------------------------------ vehicles

    /// <summary>Sit in a vehicle: no collider, hidden, ropes let go, the camera follows the vehicle.</summary>
    public void EnterVehicle(Beaver.Vehicles.Skidder vehicle)
    {
        Dragger.Release("got in a vehicle");
        Vehicle = vehicle;
        _collider.Disabled = true;
        Visible = false;
        Velocity = Vector3.Zero;
        FaceCamera = false;
        Rig.FollowVehicle(vehicle);
    }

    /// <summary>Step out at <paramref name="at"/> (feet).</summary>
    public void ExitVehicle(Vector3 at)
    {
        var from = Vehicle;
        Vehicle = null;
        _collider.Disabled = Noclip;
        Visible = true;
        GlobalPosition = at;
        Velocity = Vector3.Zero;
        if (from != null && IsInstanceValid(from))
        {
            var toCab = (from.GlobalPosition - at) with { Y = 0 };
            if (toCab.LengthSquared() > 0.01f) Rotation = new Vector3(0, Mathf.Atan2(toCab.X, toCab.Z) + Mathf.Pi, 0);
        }
        ResetPhysicsInterpolation();
        Rig.FollowVehicle(null);
    }

    // ------------------------------------------------------------------ tools

    public bool OwnsChainsaw => Beaver.Sim.UpgradeDb.Owns(Game.Instance.Sim.State, "chainsaw");

    /// <summary>Put one tool in your hands (the other goes away).</summary>
    public void Equip(Beaver.Tools.IChopTool tool)
    {
        if (tool == Saw && !OwnsChainsaw) tool = Axe;
        Axe.Equipped = tool == Axe;
        Saw.Equipped = tool == Saw;
        FaceCamera = false;
        SpeedMultiplier = 1f;
    }

    /// <summary>Axe ↔ chainsaw (Q / mouse wheel / Triangle-Y). Tells you where to get the saw if you don't have it.</summary>
    public void SwitchTool()
    {
        if (!OwnsChainsaw)
        {
            var price = Beaver.Sim.UpgradeDb.Get("chainsaw")?.CostAt(0) ?? 0;
            Beaver.UI.Hud.Instance?.Flash($"No chainsaw yet: Tool Shed, {Beaver.Core.NumberFormat.Money(price).Replace(".00", "")}", new Color("F2B544"), 2f);
            return;
        }
        Equip(Tool == Axe ? Saw : Axe);
        Beaver.UI.Hud.Instance?.Flash(Tool.ToolName, new Color("F07A1A"), 0.8f);
    }

    private void OnUpgradeChanged(Beaver.Sim.UpgradeChanged e)
    {
        if (e.UpgradeId != "chainsaw") return;
        if (e.Level > e.Previous && e.PlayerId == Beaver.Sim.Simulation.LocalPlayerId)
        {
            Equip(Saw); // a new toy goes straight into your hands
            Beaver.UI.Hints.Instance?.Show("chainsaw");
        }
        else if (!OwnsChainsaw) Equip(Axe);
    }

    /// <summary>Move to the saved position (never under the ground), or stay at the spawn if there is none.</summary>
    private void RestorePose()
    {
        if (!Game.Instance.Sim.State.Players.TryGetValue(Beaver.Sim.Simulation.LocalPlayerId, out var pose)) return;
        float ground = Game.Instance.Sim.World.Height(pose.X, pose.Z);
        GlobalPosition = new Vector3(pose.X, Mathf.Max(pose.Y, ground) + 0.1f, pose.Z);
        Velocity = Vector3.Zero;
        Rig.SetYaw(pose.Yaw);
        ResetPhysicsInterpolation(); // keep SpawnPoint at camp: respawn is the way out if a save left you stuck
    }

    /// <summary>Moves every mesh under <paramref name="node"/> to a render layer (see <see cref="Beaver.Core.RenderLayers.Player"/>).</summary>
    private static void SetRenderLayer(Node node, uint layer)
    {
        if (node is VisualInstance3D v and not Light3D) v.Layers = layer;
        foreach (var child in node.GetChildren()) SetRenderLayer(child, layer);
    }

    private void ApplyFloorSettings()
    {
        FloorMaxAngle = Mathf.DegToRad(MaxSlope.Value);
        FloorSnapLength = SnapLength.Value;
    }

    public override void _ExitTree()
    {
        Game.Instance.BeforeSave -= RecordPose;
        Game.Instance.Events.Unsubscribe<Beaver.Sim.StateLoaded>(OnStateLoaded);
        Game.Instance.Events.Unsubscribe<Beaver.Sim.UpgradeChanged>(OnUpgradeChanged);
        MaxSlope.Changed -= ApplyFloorSettings;
        SnapLength.Changed -= ApplyFloorSettings;
        CameraRig.FirstPerson.Changed -= UpdateBodyVisibility;
        if (Local == this) Local = null;
    }

    private void UpdateBodyVisibility()
    {
        // In first person the body still casts a shadow but isn't drawn (no clipping into the camera).
        var mode = CameraRig.FirstPerson.Value ? GeometryInstance3D.ShadowCastingSetting.ShadowsOnly : GeometryInstance3D.ShadowCastingSetting.On;
        _body.CastShadow = mode;
        foreach (var child in _body.GetChildren())
            if (child is GeometryInstance3D g) g.CastShadow = mode;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Game.Instance.GameplayInputBlocked) return;
        if (e.IsActionPressed(Actions.Pause))
        {
            Beaver.UI.PauseMenu.Open();
            GetViewport().SetInputAsHandled();
        }
        else if (e.IsActionPressed(Actions.SwitchTool) && !Dragger.IsDragging && !Knockdown.IsDown && !InVehicle)
        {
            SwitchTool();
            GetViewport().SetInputAsHandled();
        }
        else if (e is InputEventMouseButton { Pressed: true } && Godot.Input.MouseMode != Godot.Input.MouseModeEnum.Captured)
        {
            Game.Instance.SetMouseCaptured(true);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        using var _ = Profiler.Measure("Player.Physics");
        float dt = (float)delta;
        if (Vehicle != null)
        {
            // Ride along in the seat (keeps the forest's full trees around you, and where you'd be if the vehicle vanished).
            if (IsInstanceValid(Vehicle)) GlobalPosition = Vehicle.SeatGlobal;
            Velocity = Vector3.Zero;
            return;
        }
        bool down = Knockdown.IsDown;
        bool blocked = Game.Instance.GameplayInputBlocked || down;

        Vector2 input = blocked ? Vector2.Zero
            : Godot.Input.GetVector(Actions.MoveLeft, Actions.MoveRight, Actions.MoveForward, Actions.MoveBack);
        Vector3 wish = Rig.YawBasis * new Vector3(input.X, 0, input.Y);
        if (wish.LengthSquared() > 1f) wish = wish.Normalized();

        if (Noclip)
        {
            FlyNoclip(wish, blocked, dt);
            return;
        }

        bool sprinting = !blocked && Godot.Input.IsActionPressed(Actions.Sprint);
        float baseSpeed = WalkSpeed.Value + (sprinting ? (SprintSpeed.Value - WalkSpeed.Value) * DragSprintFactor : 0f);
        float speed = baseSpeed * SpeedMultiplier * DragSpeedMultiplier;

        // Timers for forgiving jumps.
        _coyoteTimer = IsOnFloor() ? CoyoteTime.Value : _coyoteTimer - dt;
        _jumpBufferTimer = !blocked && Godot.Input.IsActionJustPressed(Actions.Jump) ? JumpBuffer.Value : _jumpBufferTimer - dt;

        Vector3 v = Velocity;
        if (!IsOnFloor()) v.Y -= _gravity * GravityScale.Value * dt;

        if (_jumpBufferTimer > 0 && _coyoteTimer > 0)
        {
            v.Y = JumpVelocity.Value;
            _jumpBufferTimer = 0;
            _coyoteTimer = 0;
        }

        // Knocked down: no control. Thrown first, then you slide to a stop on the ground.
        float control = down ? (IsOnFloor() ? 0.35f : 0f) : IsOnFloor() ? 1f : AirControl.Value;
        Vector3 horizontal = new(v.X, 0, v.Z);
        horizontal = horizontal.Lerp(wish * speed, 1f - Mathf.Exp(-Acceleration.Value * control * dt));
        if (LeashDirection != Vector3.Zero)
        {
            float outward = horizontal.Dot(LeashDirection);
            if (outward > 0f) horizontal -= LeashDirection * outward * LeashFactor;
        }
        v.X = horizontal.X;
        v.Z = horizontal.Z;
        Velocity = v;
        MoveAndSlide();
        PushBodies(wish, dt);

        // Body faces movement in third person; faces the camera in first person.
        float targetYaw = Rotation.Y;
        if (down) targetYaw = Rotation.Y;
        else if (Rig.IsFirstPerson || FaceCamera) targetYaw = Rig.Yaw;
        else if (wish.LengthSquared() > 0.01f) targetYaw = Mathf.Atan2(-wish.X, -wish.Z);
        Rotation = new Vector3(0, Mathf.LerpAngle(Rotation.Y, targetYaw, 1f - Mathf.Exp(-TurnSpeed.Value * dt)), 0);

        if (GlobalPosition.Y < -50f) Respawn();
    }

    private void FlyNoclip(Vector3 wish, bool blocked, float dt)
    {
        float vertical = 0;
        if (!blocked)
        {
            if (Godot.Input.IsActionPressed(Actions.Jump)) vertical += 1;
            if (Godot.Input.IsActionPressed(Actions.Sprint)) vertical -= 1;
        }
        Vector3 move = wish + Vector3.Up * vertical;
        GlobalPosition += move * NoclipSpeed.Value * dt;
        Velocity = Vector3.Zero;
    }

    public void SetNoclip(bool on)
    {
        Noclip = on;
        _collider.Disabled = on;
    }

    public void Respawn()
    {
        GlobalPosition = SpawnPoint;
        Velocity = Vector3.Zero;
        ResetPhysicsInterpolation();
    }

    // ------------------------------------------------------------------ console

    private static PlayerController Require() =>
        Local ?? throw new System.InvalidOperationException("No player in the scene.");

    [ConCommand("tool.equip", "Hold a tool: tool.equip axe|chainsaw (the chainsaw must be bought)")]
    private static string EquipCmd(string tool)
    {
        var p = Local;
        if (p == null) return "No player.";
        bool saw = tool.StartsWith("c", System.StringComparison.OrdinalIgnoreCase) || tool.StartsWith("s", System.StringComparison.OrdinalIgnoreCase);
        if (saw && !p.OwnsChainsaw) return "You don't own the chainsaw (give money 1200; upgrade.buy chainsaw).";
        p.Equip(saw ? p.Saw : p.Axe);
        return $"Holding the {p.Tool.ToolName.ToLowerInvariant()}.";
    }

    [ConCommand("tool.switch", "Swap tools, like pressing the switch tool button")]
    private static string SwitchCmd()
    {
        var p = Local;
        if (p == null) return "No player.";
        p.SwitchTool();
        return $"Holding the {p.Tool.ToolName.ToLowerInvariant()}.";
    }

    [ConCommand("noclip", "Toggle fly mode (Space = up, Shift/L3 = down)")]
    private static string NoclipCmd()
    {
        var p = Require();
        p.SetNoclip(!p.Noclip);
        return $"noclip {(p.Noclip ? "ON" : "OFF")}";
    }

    [ConCommand("tp", "Teleport the player: tp <x> <y> <z>")]
    private static void Teleport(float x, float y, float z)
    {
        var p = Require();
        if (p.Vehicle != null) Beaver.Vehicles.VehicleManager.Instance?.GetOut(p, p.Vehicle);
        p.GlobalPosition = new Vector3(x, y, z);
        p.Velocity = Vector3.Zero;
        p.ResetPhysicsInterpolation();
    }

    [ConCommand("pos", "Print the player's position")]
    private static string PositionCmd() => $"{Require().GlobalPosition:F2}";

    [ConCommand("respawn", "Move the player back to spawn")]
    private static void RespawnCmd() => Require().Respawn();

    [ConCommand("view", "Toggle first/third person camera")]
    private static string View()
    {
        Require().Rig.ToggleView();
        return CameraRig.FirstPerson.Value ? "First person" : "Third person";
    }

    /// <summary>
    /// CharacterBody3D doesn't push rigid bodies by itself. Walking into a log applies a steady force
    /// at the contact point, so round logs roll away and heavy ones move slowly. Presentation-side
    /// physics only (logs aren't sim state yet).
    /// </summary>
    /// <summary>True if the last move ended standing on this body.</summary>
    public bool IsStandingOn(GodotObject body)
    {
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            var col = GetSlideCollision(i);
            if (col.GetCollider() == body && col.GetNormal().Y > 0.5f) return true;
        }
        return false;
    }

    private void PushBodies(Vector3 wish, float dt)
    {
        if (PushForce.Value <= 0f || wish.LengthSquared() < 0.01f) return;
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            var col = GetSlideCollision(i);
            if (col.GetCollider() is not RigidBody3D body || body.Freeze) continue;
            Vector3 normal = col.GetNormal();
            if (normal.Y > 0.7f) continue; // standing on it, not pushing it

            Vector3 dir = new Vector3(-normal.X, 0, -normal.Z);
            if (dir.LengthSquared() < 0.0001f) continue;
            dir = dir.Normalized();
            if (dir.Dot(wish.Normalized()) < 0.3f) continue; // only when walking into it
            if (body.LinearVelocity.Dot(dir) > PushMaxSpeed.Value) continue;

            body.Sleeping = false;
            body.ApplyImpulse(dir * PushForce.Value * dt, col.GetPosition() - body.GlobalPosition);
        }
    }
}
