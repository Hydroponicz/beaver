using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Fx;

/// <summary>
/// Pooled visual + audio effects: wood chips, bark flakes, physical chunks, dust, leaves and
/// 3D sounds. Pools are created once; nothing allocates per hit except optional chunks.
/// </summary>
public partial class FxManager : Node3D
{
    public static FxManager? Instance { get; private set; }

    private static readonly CVar<float> ChipAmount = new CVar<float>("fx.chips", 1f, "Wood chip amount multiplier (0 = off)", CVarFlags.Archive).WithRange(0f, 1f);
    private static readonly CVar<float> ChipSpeed = new CVar<float>("fx.chip_speed", 1f, "Wood chip launch speed multiplier").WithRange(0f, 5f);
    private static readonly CVar<int> MaxChunks = new CVar<int>("fx.max_chunks", 16, "Max physical wood chunks alive at once", CVarFlags.Archive).WithRange(0, 200);
    private static readonly CVar<float> ChunkLife = new CVar<float>("fx.chunk_life", 6f, "Seconds a wood chunk stays").WithRange(0.5f, 120f);
    private static readonly CVar<int> MaxBranches = new CVar<int>("fx.max_branches", 12, "Max cut-off branches lying around at once", CVarFlags.Archive).WithRange(0, 200);
    private static readonly CVar<float> BranchLife = new CVar<float>("fx.branch_life", 3f, "Seconds a cut-off branch stays").WithRange(0.5f, 120f);
    private static readonly CVar<float> BranchPop = new CVar<float>("fx.branch_pop", 3.5f, "How hard a cut branch pops off (m/s)").WithRange(0f, 30f);
    private static readonly CVar<float> Volume = new CVar<float>("audio.volume", 0.8f, "Master volume (0-1)", CVarFlags.Archive).WithRange(0f, 1f);
    private static readonly CVar<bool> Mute = new CVar<bool>("audio.mute", false, "Mute all sound (volume is kept)", CVarFlags.Archive);
    private static readonly CVar<float> ChopPitchVariance = new CVar<float>("audio.chop_pitch_var", 0.08f, "Random pitch variation on chop sounds").WithRange(0f, 0.5f);

    private static readonly CVar<float> CrownBurst = new CVar<float>("fx.crown_burst", 1f, "Size of the leaf/twig/dust burst when a crown hits the ground (0 = off)", CVarFlags.Archive).WithRange(0f, 2f);
    private static readonly CVar<float> CrownSpeed = new CVar<float>("fx.crown_speed", 1f, "Launch speed multiplier of the crown burst").WithRange(0f, 5f);

    private static readonly CVar<bool> TraceLeaves = new CVar<bool>("fx.trace_leaves", false, "Log every leaf burst: what caused it and how far from you");

    /// <summary>Logs a leaf burst when fx.trace_leaves is on.</summary>
    public static void Trace(string what, Vector3 at, string cause)
    {
        if (!TraceLeaves.Value) return;
        var p = Beaver.Player.PlayerController.Local;
        float d = p == null ? -1f : p.GlobalPosition.DistanceTo(at);
        Log.Info($"[leaves] {what} {d:0} m away: {cause}");
    }

    private const int CrownPoolSize = 3;
    private const int ChipPoolSize = 12;
    private const int DustPoolSize = 6;
    private const int LeafPoolSize = 4;
    private const int AudioPoolSize = 16;

    private readonly List<GpuParticles3D> _chips = new();
    private readonly List<GpuParticles3D> _bark = new();
    private readonly List<GpuParticles3D> _dust = new();
    private readonly List<GpuParticles3D> _leaves = new();
    private readonly List<AudioStreamPlayer3D> _audio = new();
    private readonly Queue<RigidBody3D> _chunks = new();
    private readonly Queue<RigidBody3D> _branches = new();
    private readonly Queue<RigidBody3D> _plants = new();
    private static readonly CVar<int> MaxPlants = new CVar<int>("fx.max_bushes", 10, "Max run-over shrubs tumbling around at once").WithRange(0, 200);
    private static readonly CVar<float> PlantLife = new CVar<float>("fx.bush_life", 2.5f, "Seconds a run-over shrub tumbles before it shrinks away").WithRange(0.2f, 60f);
    private static readonly CVar<float> PlantPop = new CVar<float>("fx.bush_pop", 2.5f, "Upward speed (m/s) a run-over shrub is thrown with").WithRange(0f, 30f);
    private static readonly CVar<float> PlantCarry = new CVar<float>("fx.bush_carry", 0.8f, "Share of the vehicle's speed a run-over shrub is thrown with").WithRange(0f, 3f);
    private readonly List<(GpuParticles3D Leaves, GpuParticles3D Twigs, GpuParticles3D Ring)> _crown = new();
    private int _chipIndex, _dustIndex, _leafIndex, _audioIndex, _crownIndex;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public override void _Ready()
    {
        var chipMesh = new BoxMesh { Size = new Vector3(0.07f, 0.016f, 0.045f), Material = VertexColored() };
        var barkMesh = new BoxMesh { Size = new Vector3(0.05f, 0.012f, 0.04f), Material = VertexColored() };
        var dustMesh = new QuadMesh { Size = Vector2.One, Material = DustMaterial() };

        for (int i = 0; i < ChipPoolSize; i++)
        {
            _chips.Add(MakeEmitter(chipMesh, 26, 6f, velocity: (2.5f, 6.5f), spread: 38f, gravity: 9.8f, collide: true));
            _bark.Add(MakeEmitter(barkMesh, 10, 5f, velocity: (1.5f, 4f), spread: 55f, gravity: 9.8f, collide: true));
        }
        for (int i = 0; i < DustPoolSize; i++)
        {
            var dust = MakeEmitter(dustMesh, 28, 2.2f, velocity: (0.4f, 1.8f), spread: 180f, gravity: -0.3f, collide: false);
            var pm = (ParticleProcessMaterial)dust.ProcessMaterial;
            pm.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box;
            pm.DampingMin = 1.5f; pm.DampingMax = 3f;
            pm.ScaleMin = 0.8f; pm.ScaleMax = 2.2f;
            pm.AngularVelocityMin = 0; pm.AngularVelocityMax = 0;
            var ramp = new Gradient();
            ramp.SetColor(0, new Color(1, 1, 1, 0.55f));
            ramp.SetColor(1, new Color(1, 1, 1, 0f));
            pm.ColorRamp = new GradientTexture1D { Gradient = ramp };
            var curve = new Curve();
            curve.AddPoint(new Vector2(0, 0.4f));
            curve.AddPoint(new Vector2(1, 1f));
            pm.ScaleCurve = new CurveTexture { Curve = curve };
            _dust.Add(dust);
        }
        // Limbing: a branch comes off and its leaves burst out of the foliage, then settle fast.
        var limbLeafMesh = new QuadMesh { Size = new Vector2(0.17f, 0.11f), Material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled } };
        for (int i = 0; i < LeafPoolSize; i++)
        {
            var leaves = MakeEmitter(limbLeafMesh, 110, 3.5f, velocity: (3f, 8f), spread: 80f, gravity: 7f, collide: true);
            var pm = (ParticleProcessMaterial)leaves.ProcessMaterial;
            pm.Direction = Vector3.Up;
            pm.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere;
            pm.DampingMin = 2.5f; pm.DampingMax = 5f;
            pm.HueVariationMin = -0.05f; pm.HueVariationMax = 0.05f;
            leaves.Explosiveness = 1f;
            _leaves.Add(leaves);
        }
        // Crown impact: leaves blasted up and out (air drag slows them, then they settle), heavier twigs
        // on real ballistic arcs, and a dust shockwave that rolls out along the ground.
        var twigMesh = new BoxMesh { Size = new Vector3(0.3f, 0.035f, 0.035f), Material = VertexColored() };
        // Unshaded: tumbling leaves show their shaded undersides half the time and read as black specks.
        var bigLeafMesh = new QuadMesh { Size = new Vector2(0.2f, 0.13f), Material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled } };
        for (int i = 0; i < CrownPoolSize; i++)
        {
            var leaves = MakeEmitter(bigLeafMesh, 320, 4.5f, velocity: (3f, 11f), spread: 75f, gravity: 7f, collide: true);
            var lpm = (ParticleProcessMaterial)leaves.ProcessMaterial;
            lpm.Direction = Vector3.Up;
            lpm.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere;
            lpm.DampingMin = 2.5f; lpm.DampingMax = 5f; // flat leaves catch the air
            lpm.HueVariationMin = -0.05f; lpm.HueVariationMax = 0.05f;
            leaves.Explosiveness = 1f;
            leaves.VisibilityAabb = new Aabb(new Vector3(-25, -10, -25), new Vector3(50, 30, 50));

            var twigs = MakeEmitter(twigMesh, 70, 4f, velocity: (4f, 10f), spread: 60f, gravity: 9.8f, collide: true);
            var tpm = (ParticleProcessMaterial)twigs.ProcessMaterial;
            tpm.Direction = Vector3.Up;
            tpm.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere;
            tpm.DampingMin = 0.2f; tpm.DampingMax = 0.6f;
            twigs.Explosiveness = 1f;
            twigs.VisibilityAabb = leaves.VisibilityAabb;

            var ring = MakeEmitter(dustMesh, 90, 3f, velocity: (5f, 9f), spread: 180f, gravity: -0.4f, collide: false);
            var rpm = (ParticleProcessMaterial)ring.ProcessMaterial;
            rpm.Direction = Vector3.Right;
            rpm.Flatness = 1f; // stays in the ground plane: a shockwave, not a puff
            rpm.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box;
            rpm.DampingMin = 4f; rpm.DampingMax = 6f;
            rpm.ScaleMin = 2f; rpm.ScaleMax = 4.5f;
            rpm.AngularVelocityMin = 0; rpm.AngularVelocityMax = 0;
            var ramp = new Gradient();
            ramp.SetColor(0, new Color(1, 1, 1, 0.8f));
            ramp.SetColor(1, new Color(1, 1, 1, 0f));
            rpm.ColorRamp = new GradientTexture1D { Gradient = ramp };
            var curve = new Curve();
            curve.AddPoint(new Vector2(0, 0.3f));
            curve.AddPoint(new Vector2(1, 1f));
            rpm.ScaleCurve = new CurveTexture { Curve = curve };
            ring.Explosiveness = 1f;
            ring.VisibilityAabb = leaves.VisibilityAabb;
            _crown.Add((leaves, twigs, ring));
        }

        for (int i = 0; i < AudioPoolSize; i++)
        {
            var player = new AudioStreamPlayer3D { UnitSize = 6f, MaxDistance = 90f, AttenuationFilterCutoffHz = 9000f };
            AddChild(player);
            _audio.Add(player);
        }

        ApplyVolume();
        Volume.Changed += ApplyVolume;
        Mute.Changed += ApplyVolume;
        if (Mute.Value) Log.Warn("Sound is muted (audio.mute 1). Type 'mute' to turn it back on.");
    }

    private static void ApplyVolume()
    {
        AudioServer.SetBusMute(0, Mute.Value || Volume.Value <= 0f);
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(Mathf.Max(Volume.Value, 0.0001f)));
    }

    private static StandardMaterial3D VertexColored() => new() { VertexColorUseAsAlbedo = true, Roughness = 1f };

    private static StandardMaterial3D DustMaterial() => new()
    {
        VertexColorUseAsAlbedo = true,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoTexture = SoftCircle(),
    };

    private static ImageTexture SoftCircle()
    {
        const int size = 32;
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = new Vector2(x - size / 2f + 0.5f, y - size / 2f + 0.5f).Length() / (size / 2f);
                img.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp(1f - d, 0, 1) * Mathf.Clamp(1f - d, 0, 1)));
            }
        return ImageTexture.CreateFromImage(img);
    }

    private GpuParticles3D MakeEmitter(Mesh mesh, int amount, float lifetime, (float min, float max) velocity, float spread, float gravity, bool collide)
    {
        var pm = new ParticleProcessMaterial
        {
            Direction = new Vector3(0, 0, -1),
            Spread = spread,
            InitialVelocityMin = velocity.min,
            InitialVelocityMax = velocity.max,
            Gravity = new Vector3(0, -gravity, 0),
            AngularVelocityMin = -900f,
            AngularVelocityMax = 900f,
            ScaleMin = 0.6f,
            ScaleMax = 1.5f,
            DampingMin = 0.3f,
            DampingMax = 1.2f,
        };
        if (collide)
        {
            pm.CollisionMode = ParticleProcessMaterial.CollisionModeEnum.Rigid;
            pm.CollisionFriction = 0.9f;
            pm.CollisionBounce = 0.15f;
        }
        var p = new GpuParticles3D
        {
            Amount = amount,
            Lifetime = lifetime,
            OneShot = true,
            Explosiveness = 0.95f,
            Emitting = false,
            ProcessMaterial = pm,
            DrawPass1 = mesh,
            LocalCoords = false,
            CollisionBaseSize = 0.02f,
            VisibilityAabb = new Aabb(new Vector3(-10, -10, -10), new Vector3(20, 20, 20)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(p);
        return p;
    }

    private static void Fire(GpuParticles3D p, Vector3 position, Vector3 direction, float ratio)
    {
        p.GlobalPosition = position;
        if (direction.LengthSquared() > 1e-4f)
        {
            var up = Mathf.Abs(direction.Normalized().Dot(Vector3.Up)) > 0.95f ? Vector3.Forward : Vector3.Up;
            p.LookAt(position + direction, up);
        }
        p.AmountRatio = Mathf.Clamp(ratio, 0.01f, 1f);
        p.Restart();
    }

    // ------------------------------------------------------------------ public effects

    /// <summary>Wood chips + bark flakes flying out of a hit along the surface normal.</summary>
    public void Chips(Vector3 point, Vector3 normal, Color wood, Color bark, float strength)
    {
        if (ChipAmount.Value <= 0) return;
        using var _ = Profiler.Measure("Fx.Chips");
        var dir = (normal + Vector3.Up * 0.45f).Normalized();
        var chips = _chips[_chipIndex];
        var flakes = _bark[_chipIndex];
        _chipIndex = (_chipIndex + 1) % ChipPoolSize;

        var pm = (ParticleProcessMaterial)chips.ProcessMaterial;
        pm.Color = wood;
        pm.InitialVelocityMin = 2.5f * ChipSpeed.Value * strength;
        pm.InitialVelocityMax = 6.5f * ChipSpeed.Value * strength;
        Fire(chips, point + normal * 0.03f, dir, ChipAmount.Value * Mathf.Min(1f, 0.55f + 0.35f * strength));
        ((ParticleProcessMaterial)flakes.ProcessMaterial).Color = bark;
        Fire(flakes, point + normal * 0.03f, dir, ChipAmount.Value * 0.8f);
    }

    /// <summary>A real physics chunk of wood (for clean/back-cut hits). Capped and short-lived.</summary>
    public void Chunk(Vector3 point, Vector3 normal, Color wood)
    {
        if (MaxChunks.Value <= 0) return;
        while (_chunks.Count >= MaxChunks.Value)
        {
            var old = _chunks.Dequeue();
            if (IsInstanceValid(old)) old.QueueFree();
        }
        var size = new Vector3(0.12f, 0.035f, 0.07f) * (float)GD.RandRange(0.8, 1.3);
        var body = new RigidBody3D
        {
            Mass = 0.15f,
            CollisionLayer = Layers.Debris,
            CollisionMask = Layers.World | Layers.Trees,
            PhysicsMaterialOverride = new PhysicsMaterial { Friction = 0.9f, Bounce = 0.2f },
        };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        var mat = new StandardMaterial3D { AlbedoColor = wood, Roughness = 1f };
        body.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = mat });
        AddChild(body);
        body.GlobalPosition = point + normal * 0.08f;
        body.Rotation = new Vector3((float)GD.RandRange(-3, 3), (float)GD.RandRange(-3, 3), (float)GD.RandRange(-3, 3));
        body.LinearVelocity = (normal + Vector3.Up * 0.6f).Normalized() * (float)GD.RandRange(2.5, 4.5) + new Vector3((float)GD.RandRange(-0.6, 0.6), 0, (float)GD.RandRange(-0.6, 0.6));
        body.AngularVelocity = new Vector3((float)GD.RandRange(-15, 15), (float)GD.RandRange(-15, 15), (float)GD.RandRange(-15, 15));
        _chunks.Enqueue(body);

        var tween = body.CreateTween();
        tween.TweenInterval(ChunkLife.Value);
        tween.TweenProperty(body, "scale", Vector3.One * 0.01f, 0.4f);
        tween.TweenCallback(Callable.From(body.QueueFree));
    }

    /// <summary>
    /// A cut branch pops off and tumbles away, then shrinks out. <paramref name="frame"/> = world
    /// transform of the branch base (mesh is built around it), <paramref name="dirWorld"/> = growth direction.
    /// </summary>
    public void BranchDebris(Mesh mesh, Transform3D frame, Vector3 dirWorld, float length, Vector3 inheritVelocity)
    {
        if (MaxBranches.Value <= 0) return;
        while (_branches.Count >= MaxBranches.Value)
        {
            var old = _branches.Dequeue();
            if (IsInstanceValid(old)) old.QueueFree();
        }
        var body = new RigidBody3D
        {
            Name = "BranchDebris",
            Mass = 6f,
            CollisionLayer = Layers.Debris,
            CollisionMask = Layers.World | Layers.Trees,
            PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1f, Bounce = 0.1f },
            AngularDamp = 1.5f,
        };
        var localDir = (frame.Basis.Inverse() * dirWorld).Normalized();
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Radius = 0.12f, Height = Mathf.Max(0.3f, length) },
            Transform = new Transform3D(Beaver.Trees.BranchMeshBuilder.AlongY(localDir), localDir * length * 0.5f),
        });
        body.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = Beaver.Trees.TrunkMeshBuilder.Material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        AddChild(body);
        body.GlobalTransform = frame;
        body.LinearVelocity = inheritVelocity + (dirWorld + Vector3.Up * 0.8f).Normalized() * BranchPop.Value;
        body.AngularVelocity = new Vector3((float)GD.RandRange(-4, 4), (float)GD.RandRange(-4, 4), (float)GD.RandRange(-4, 4));
        _branches.Enqueue(body);

        var tween = body.CreateTween();
        tween.TweenInterval(BranchLife.Value);
        tween.TweenProperty(body, "scale", Vector3.One * 0.01f, 0.5f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Back);
        tween.TweenCallback(Callable.From(body.QueueFree));
    }

    /// <summary>
    /// A run-over shrub ragdolls: its whole visual tumbles away as a light physics body (like a cut branch),
    /// then shrinks out. <paramref name="visual"/> is taken over (reparented). <paramref name="frame"/> = its base,
    /// <paramref name="height"/> = how tall it is, <paramref name="by"/> = what ran it over (thrown along, can bat it again).
    /// </summary>
    public void PlantDebris(Node3D visual, Transform3D frame, float height, Vector3 pushDir, PhysicsBody3D? by)
    {
        if (MaxPlants.Value <= 0) { visual.QueueFree(); return; }
        while (_plants.Count >= MaxPlants.Value)
        {
            var old = _plants.Dequeue();
            if (IsInstanceValid(old)) old.QueueFree();
        }
        float mid = Mathf.Max(0.3f, height * 0.4f);
        var body = new RigidBody3D
        {
            Name = "BushDebris",
            Mass = 15f,
            CollisionLayer = Layers.Debris,
            CollisionMask = Layers.World | Layers.Trees | Layers.Vehicles,
            PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1f, Bounce = 0.15f },
            AngularDamp = 1.2f,
            LinearDamp = 0.3f,
            CenterOfMassMode = RigidBody3D.CenterOfMassModeEnum.Custom,
            CenterOfMass = new Vector3(0, mid, 0),
        };
        body.AddChild(new CollisionShape3D
        {
            Shape = new SphereShape3D { Radius = Mathf.Clamp(height * 0.25f, 0.2f, 0.45f) },
            Position = new Vector3(0, mid, 0),
        });
        AddChild(body);
        body.GlobalTransform = frame;
        visual.Reparent(body, true);

        Vector3 carry = by is RigidBody3D rb ? rb.LinearVelocity * PlantCarry.Value : Vector3.Zero;
        Vector3 side = new((float)GD.RandRange(-1, 1), 0, (float)GD.RandRange(-1, 1));
        body.LinearVelocity = carry + pushDir * 1.5f + side + Vector3.Up * PlantPop.Value;
        // Tip over the way it was pushed, plus a random tumble.
        Vector3 tip = Vector3.Up.Cross(pushDir).Normalized() * 5f;
        body.AngularVelocity = tip + new Vector3((float)GD.RandRange(-3, 3), (float)GD.RandRange(-3, 3), (float)GD.RandRange(-3, 3));
        if (by != null)
        {
            // Don't spawn inside the vehicle and get shot out; it can bat the shrub again a moment later.
            body.AddCollisionExceptionWith(by);
            GetTree().CreateTimer(0.35, false, true).Timeout += () =>
            {
                if (IsInstanceValid(body) && IsInstanceValid(by)) body.RemoveCollisionExceptionWith(by);
            };
        }
        _plants.Enqueue(body);

        var tween = body.CreateTween();
        tween.TweenInterval(PlantLife.Value);
        tween.TweenProperty(body, "scale", Vector3.One * 0.01f, 0.5f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Back);
        Vector3 start = body.GlobalPosition;
        Log.Debug($"Bush debris thrown at {body.LinearVelocity.Length():0.0} m/s");
        tween.TweenCallback(Callable.From(() =>
        {
            Log.Debug($"Bush debris gone: travelled {start.DistanceTo(body.GlobalPosition):0.0} m, ended {body.LinearVelocity.Length():0.0} m/s");
            body.QueueFree();
        }));
    }

    /// <summary>Dust cloud. <paramref name="halfLength"/> spreads it along a felled log.</summary>
    public void Dust(Vector3 point, float halfLength, float strength)
    {
        var dust = _dust[_dustIndex];
        _dustIndex = (_dustIndex + 1) % DustPoolSize;
        var pm = (ParticleProcessMaterial)dust.ProcessMaterial;
        pm.EmissionBoxExtents = new Vector3(Mathf.Max(0.3f, halfLength), 0.1f, Mathf.Max(0.3f, halfLength));
        pm.Color = new Color("B8A584");
        Fire(dust, point + Vector3.Up * 0.2f, Vector3.Up, Mathf.Clamp(0.35f + strength * 0.65f, 0.1f, 1f));
    }

    /// <summary>
    /// A falling crown smashes into the ground. <paramref name="center"/> = crown centre, <paramref name="ground"/> =
    /// ground height under it, <paramref name="strength"/> ≈ impact speed / 8 (0.15–1.5), scaled by crown size.
    /// </summary>
    public void CrownImpact(Vector3 center, float ground, float radius, float strength, Color leaf, Color bark)
    {
        float size = CrownBurst.Value;
        if (size <= 0) return;
        using var _ = Profiler.Measure("Fx.Crown");
        var (leaves, twigs, ring) = _crown[_crownIndex];
        _crownIndex = (_crownIndex + 1) % CrownPoolSize;
        float s = Mathf.Clamp(strength, 0.2f, 1.5f);
        float speed = CrownSpeed.Value * (0.55f + 0.45f * s);
        float amount = size * Mathf.Clamp(0.35f + radius / 4f, 0.35f, 1f) * Mathf.Clamp(0.5f + 0.5f * s, 0.5f, 1f);
        radius = Mathf.Max(0.6f, radius);
        // Burst from the lower half of the crown, where it meets the ground.
        var origin = new Vector3(center.X, Mathf.Max(ground + 0.3f, Mathf.Min(center.Y, ground + radius * 0.6f)), center.Z);

        var lpm = (ParticleProcessMaterial)leaves.ProcessMaterial;
        lpm.EmissionSphereRadius = radius * 0.8f;
        lpm.Color = leaf.Darkened(0.05f);
        lpm.InitialVelocityMin = 3f * speed; lpm.InitialVelocityMax = 11f * speed;
        Fire(leaves, origin, Vector3.Zero, amount);

        var tpm = (ParticleProcessMaterial)twigs.ProcessMaterial;
        tpm.EmissionSphereRadius = radius * 0.6f;
        tpm.Color = bark.Darkened(0.1f);
        tpm.InitialVelocityMin = 4f * speed; tpm.InitialVelocityMax = 10f * speed;
        Fire(twigs, origin, Vector3.Zero, amount);

        var rpm = (ParticleProcessMaterial)ring.ProcessMaterial;
        rpm.EmissionBoxExtents = new Vector3(radius * 0.7f, 0.05f, radius * 0.7f);
        rpm.Color = new Color("B8A584");
        rpm.InitialVelocityMin = 5f * speed; rpm.InitialVelocityMax = 9f * speed;
        Fire(ring, new Vector3(center.X, ground + 0.25f, center.Z), Vector3.Zero, amount);
    }

    /// <summary>Leafy burst out of a branch's foliage (limbing). Uses fx.crown_speed too.</summary>
    /// <summary>Leaf burst. <paramref name="speed"/> scales how hard they fly (low = leaves shaken loose, drifting down); <paramref name="amount"/> 0..1.</summary>
    public void Leaves(Vector3 center, float radius, Color color, float speed = 1f, float amount = 1f)
    {
        var leaves = _leaves[_leafIndex];
        _leafIndex = (_leafIndex + 1) % LeafPoolSize;
        var pm = (ParticleProcessMaterial)leaves.ProcessMaterial;
        pm.EmissionSphereRadius = Mathf.Max(0.3f, radius * 0.6f);
        pm.Color = color.Darkened(0.05f);
        pm.InitialVelocityMin = 3f * CrownSpeed.Value * speed;
        pm.InitialVelocityMax = 8f * CrownSpeed.Value * speed;
        Fire(leaves, center, Vector3.Zero, amount);
    }

    // ------------------------------------------------------------------ audio

    public void Play(AudioStream stream, Vector3 position, float volumeDb = 0f, float pitch = 1f)
    {
        var player = _audio[_audioIndex];
        _audioIndex = (_audioIndex + 1) % AudioPoolSize;
        player.Stream = stream;
        player.GlobalPosition = position;
        player.VolumeDb = volumeDb;
        player.PitchScale = pitch;
        player.Play();
    }

    private static float RandomPitch(float center) =>
        center * (1f + (float)GD.RandRange(-ChopPitchVariance.Value, ChopPitchVariance.Value));

    public void ChopSound(Vector3 position, HitQuality quality)
    {
        float pitch = quality switch { HitQuality.Clean => 1.08f, HitQuality.BackCut => 0.94f, _ => 1f };
        Play(SynthSounds.Chop, position, quality == HitQuality.Normal ? -2f : 0f, RandomPitch(pitch));
    }

    public void Whoosh(Vector3 position) => Play(SynthSounds.Whoosh, position, -8f, RandomPitch(1f));
    public void BranchSnap(Vector3 position)
    {
        Play(SynthSounds.Crack, position, -5f, RandomPitch(1.7f));
        Play(SynthSounds.Chop, position, -6f, RandomPitch(1.3f));
    }

    /// <summary>Sale feedback: ka-ching plus a "+$" label that floats up and fades.</summary>
    public void MoneyPopup(Vector3 position, double amount, bool bonus)
    {
        Play(SynthSounds.Cash, position, -4f, RandomPitch(1f));
        var label = new Label3D
        {
            Text = "+" + Beaver.Core.NumberFormat.Money(amount),
            FontSize = 96,
            PixelSize = 0.012f,
            OutlineSize = 18,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            Modulate = bonus ? new Color("9BE36B") : new Color("F2D16B"),
            Position = position + Vector3.Up * 0.6f,
        };
        AddChild(label);
        var tween = label.CreateTween();
        tween.SetParallel();
        tween.TweenProperty(label, "position", label.Position + Vector3.Up * 1.6f, 1.6f).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tween.TweenProperty(label, "modulate:a", 0f, 0.6f).SetDelay(1.0f);
        tween.Chain().TweenCallback(Callable.From(label.QueueFree));
    }

    public void Crack(Vector3 position) => Play(SynthSounds.Crack, position, -1f, RandomPitch(1f));

    public void FellSounds(Vector3 position)
    {
        Play(SynthSounds.Crack, position, 0f, 0.8f);
        Play(SynthSounds.Creak, position, -3f, RandomPitch(1f));
    }

    public void Thud(Vector3 position, float strength) =>
        Play(SynthSounds.Thud, position, Mathf.LinearToDb(Mathf.Clamp(strength, 0.1f, 1.5f)), RandomPitch(1f - 0.1f * strength));

    [ConCommand("fx.test", "Play chop effects in front of the player")]
    private static string Test()
    {
        var p = Beaver.Player.PlayerController.Local;
        if (p == null || Instance == null) return "No player/fx.";
        var pos = p.GlobalPosition + (-p.Rig.YawBasis.Z) * 1.5f + Vector3.Up;
        Instance.Chips(pos, -(-p.Rig.YawBasis.Z), new Color("EBC98F"), new Color("5A4030"), 1.3f);
        Instance.Chunk(pos, Vector3.Up, new Color("EBC98F"));
        Instance.ChopSound(pos, HitQuality.Clean);
        return "fx!";
    }

    [ConCommand("fx.crown_test", "Play a crown-hits-the-ground burst in front of the player: fx.crown_test [distance] [crown radius] [strength 0.15-1.5]")]
    private static string CrownTest(float distance = 8f, float radius = 2.2f, float strength = 1f)
    {
        var p = Beaver.Player.PlayerController.Local;
        if (p == null || Instance == null) return "No player/fx.";
        var pos = p.GlobalPosition + (-p.Rig.YawBasis.Z) * distance;
        float ground = Game.Instance.Sim.World.Height(pos.X, pos.Z);
        Instance.CrownImpact(pos with { Y = ground + radius }, ground, radius, strength, new Color("4F7A3A"), new Color("5A4030"));
        Instance.Thud(pos, strength);
        return "crash!";
    }
}
