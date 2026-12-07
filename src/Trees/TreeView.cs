using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// A standing tree (and later its stump). Static collider for targeting, trunk + branches
/// under a "sway" node that wobbles on hits. Built from <see cref="TreeData"/>.
/// (M1: one node per tree. M2 moves untouched trees to MultiMesh and only promotes
/// trees the player interacts with.)
/// </summary>
public partial class TreeView : Node3D
{
    private static readonly CVar<float> SwayStiffness = new CVar<float>("tree.sway_stiffness", 90f, "Hit wobble spring stiffness").WithRange(1f, 1000f);
    private static readonly CVar<float> SwayDamping = new CVar<float>("tree.sway_damping", 7f, "Hit wobble damping").WithRange(0f, 100f);
    private static readonly CVar<float> SwayHit = new CVar<float>("tree.sway_hit", 0.6f, "Wobble per hit (deg/s impulse x100)").WithRange(0f, 20f);

    public int TreeId { get; private set; }
    /// <summary>Young tree or shrub: no physical collider for vehicles/logs/players; bends and gets pushed over instead (BrushPusher).</summary>
    public bool Pushable { get; private set; }
    public bool IsBush { get; private set; }
    public bool Standing { get; private set; }
    /// <summary>Trunk height and base radius (m) while standing.</summary>
    public float TrunkHeight { get; private set; }
    public float BaseRadius { get; private set; }
    /// <summary>Current lean of the tree (local), from wobble or being pushed.</summary>
    public Basis SwayBasis => _sway.Basis;
    public float SwayAngle => _swayAngle;
    private ulong _pushFrame;
    private float _pushAngle;
    private Vector3 _pushAxis = Vector3.Right;
    public StaticBody3D Body { get; private set; } = null!;
    public TrunkSpan Span { get; private set; } = new(0, 1);

    private Node3D _sway = null!;
    private MeshInstance3D _trunk = null!;
    private MeshInstance3D _branches = null!;
    private CollisionShape3D _shape = null!;
    private TreeColors _colors;
    private float _swayAngle, _swayVelocity;
    private Vector3 _swayAxis = Vector3.Right;

    /// <summary>Mesh to show instead of building one, while the tree is untouched (forest proxies).</summary>
    private Mesh? _pristineMesh;
    private float _pristineScale = 1f;

    /// <summary>An untouched forest tree: shares its variant's mesh (scaled) instead of building its own.</summary>
    public float SharedScale => _pristineMesh != null ? _pristineScale : 0f;

    public void InitShared(TreeData tree, Mesh mesh, float scale)
    {
        _pristineMesh = mesh;
        _pristineScale = scale;
        Init(tree);
    }

    public void Init(TreeData tree)
    {
        TreeId = tree.Id;
        Name = $"Tree{tree.Id}";
        Position = new Vector3(tree.X, tree.Y, tree.Z);
        Rotation = new Vector3(0, tree.Yaw, 0);
        var def = tree.SpeciesDef;
        _colors = TreeColors.For(def);
        Pushable = !def.IsCanopy;
        IsBush = def.IsBush;

        _sway = new Node3D { Name = "Sway" };
        AddChild(_sway);
        _trunk = new MeshInstance3D { Name = "Trunk", MaterialOverride = TrunkMeshBuilder.Material };
        _sway.AddChild(_trunk);
        _branches = new MeshInstance3D { Name = "Branches", MaterialOverride = TrunkMeshBuilder.Material };
        _sway.AddChild(_branches);

        Body = new StaticBody3D { Name = "Body", CollisionLayer = IsBush ? 0u : Pushable ? Layers.Brush : Layers.Trees, CollisionMask = 0 };
        _shape = new CollisionShape3D();
        Body.AddChild(_shape);
        AddChild(Body);

        Rebuild(tree);
    }

    /// <summary>Size of the trunk as drawn (m): height and widest diameter of the mesh, scale included. For checking it matches the data.</summary>
    public (float Height, float Diameter)? DrawnTrunkSize()
    {
        // A shared forest mesh holds trunk and crown together; it's the same builder output, scaled.
        if (_trunk.Mesh == null || _pristineMesh != null) return null;
        var box = _trunk.Mesh.GetAabb();
        float s = _trunk.Scale.X;
        return (box.Size.Y * s, Mathf.Max(box.Size.X, box.Size.Z) * s);
    }

    /// <summary>Switch to another tree's data (a forest proxy becoming a real, claimed tree). Same shape, new id.</summary>
    public void Rebind(TreeData tree)
    {
        TreeId = tree.Id;
        Name = $"Tree{tree.Id}";
        Rebuild(tree);
    }

    /// <summary>Rebuilds mesh and collider from the current data (standing tree or stump).</summary>
    public void Rebuild(TreeData tree)
    {
        using var _ = Profiler.Measure("Trees.Rebuild");
        var grid = tree.GridOrPristine();
        Span = tree.State == TreeState.Standing
            ? new TrunkSpan(0, grid.Bands)
            : tree.Pieces.Find(p => p.IsStump) ?? new TrunkSpan(0, 0, true);

        if (_pristineMesh != null && tree.State == TreeState.Standing && tree.Grid == null)
        {
            _trunk.Mesh = _pristineMesh;
            _trunk.Scale = Vector3.One * _pristineScale;
            _branches.Mesh = null;
        }
        else
        {
            if (_pristineMesh != null) { _pristineMesh = null; _trunk.Scale = Vector3.One; _branches.Mesh = null; }
            BuildMeshes(tree, grid);
        }

        float height = Span.Length * grid.BandHeight;
        Standing = tree.State == TreeState.Standing;
        TrunkHeight = height;
        BaseRadius = grid.BaseRadius;
        if (!Standing) { _swayAngle = _swayVelocity = 0f; _pushFrame = 0; _sway.Basis = Basis.Identity; }
        if (height <= 0.001f) { _shape.Disabled = true; return; }
        _shape.Disabled = false;
        _shape.Shape = new CylinderShape3D { Radius = grid.BaseRadius, Height = height };
        _shape.Position = new Vector3(0, height * 0.5f, 0);
        Body.SetMeta(TreeMeta.TreeId, TreeId);
        Body.SetMeta(TreeMeta.PieceStart, Span.Start);
    }

    private void BuildMeshes(TreeData tree, TrunkGrid grid)
    {
        bool isStump = tree.State == TreeState.Felled;
        // A standing tree's crown is its branches. Once felled they leave with the log.
        if (isStump) _branches.Mesh = null;
        else if (_branches.Mesh == null) _branches.Mesh = BranchMeshBuilder.Build(tree, tree.AllBranches());
        _trunk.Mesh = TrunkMeshBuilder.Build(grid, Span.Start, Span.End, _colors, capBottom: false, capTop: isStump, tree.Seed);
    }

    public Color CrownColor => _colors.Crown;

    /// <summary>Kick the wobble spring so the tree sways about <paramref name="peakDeg"/> degrees toward <paramref name="worldDir"/> (a hard hit).</summary>
    public void WobbleDegrees(Vector3 worldDir, float peakDeg)
    {
        var localDir = GlobalBasis.Inverse() * worldDir;
        localDir.Y = 0;
        if (localDir.LengthSquared() < 1e-4f || peakDeg <= 0f) return;
        var axis = Vector3.Up.Cross(localDir.Normalized());
        // Fold the current sway into the new axis so a second hit adds to the first instead of resetting it.
        float along = _swayAxis.Dot(axis);
        _swayAngle *= along;
        _swayVelocity *= along;
        _swayAxis = axis;
        _swayVelocity += Mathf.DegToRad(peakDeg) * Mathf.Sqrt(SwayStiffness.Value);
    }

    /// <summary>Kick the wobble spring. <paramref name="worldDir"/> = direction the hit pushes the tree.</summary>
    public void Wobble(Vector3 worldDir, float strength)
    {
        var localDir = GlobalBasis.Inverse() * worldDir;
        localDir.Y = 0;
        if (localDir.LengthSquared() < 1e-4f) return;
        _swayAxis = Vector3.Up.Cross(localDir.Normalized());
        _swayVelocity += SwayHit.Value * 0.01f * strength;
    }

    /// <summary>
    /// Hold the tree bent over by <paramref name="angle"/> (rad), leaning toward <paramref name="worldDir"/>, for this
    /// physics frame. Call every physics frame while something presses on it; released, it springs back.
    /// </summary>
    public void Push(Vector3 worldDir, float angle)
    {
        var localDir = GlobalBasis.Inverse() * worldDir;
        localDir.Y = 0;
        if (localDir.LengthSquared() < 1e-6f) return;
        ulong frame = Engine.GetPhysicsFrames();
        var axis = Vector3.Up.Cross(localDir.Normalized());
        // Several pushers in one frame: the deepest wins.
        if (_pushFrame == frame && angle <= _pushAngle) return;
        _pushFrame = frame;
        _pushAngle = angle;
        _pushAxis = axis;
    }

    /// <summary>Lean the tree over right now (no easing), toward <paramref name="worldDir"/>, if it isn't leaning that far already.</summary>
    public void LeanAtLeast(Vector3 worldDir, float angle)
    {
        if (Mathf.Abs(_swayAngle) >= angle) return;
        var localDir = GlobalBasis.Inverse() * worldDir;
        localDir.Y = 0;
        if (localDir.LengthSquared() < 1e-6f) return;
        _swayAxis = Vector3.Up.Cross(localDir.Normalized());
        _swayAngle = angle;
        _swayVelocity = 0f;
        _sway.Basis = new Basis(_swayAxis, _swayAngle);
    }

    /// <summary>Hand over the drawn tree (trunk + crown) to someone else, e.g. a run-over shrub's tumbling debris. The view draws nothing after.</summary>
    public Node3D DetachVisual()
    {
        var visual = _sway;
        visual.Basis = Basis.Identity;
        _sway = new Node3D { Name = "Sway" };
        AddChild(_sway);
        _trunk = new MeshInstance3D();
        _branches = new MeshInstance3D();
        _sway.AddChild(_trunk);
        _sway.AddChild(_branches);
        _swayAngle = _swayVelocity = 0f;
        _pushFrame = 0;
        return visual;
    }

    public bool Pushed => _pushFrame != 0 && Engine.GetPhysicsFrames() - _pushFrame <= 1;

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (Pushed)
        {
            // Held bent. Follow the push quickly (not instantly, so it doesn't snap) and remember how fast
            // it moved, so letting go carries on into the spring-back whip.
            var current = _swayAxis * _swayAngle;
            var target = _pushAxis * _pushAngle;
            var next = current.Lerp(target, 1f - Mathf.Exp(-dt * 25f));
            float angle = next.Length();
            _swayVelocity = dt > 0 ? (angle - _swayAngle) / dt : 0f;
            if (angle > 1e-4f) _swayAxis = next / angle;
            _swayAngle = angle;
            _sway.Basis = new Basis(_swayAxis, _swayAngle);
            return;
        }
        if (_swayAngle == 0 && _swayVelocity == 0) return;
        float accel = -SwayStiffness.Value * _swayAngle - SwayDamping.Value * _swayVelocity;
        _swayVelocity += accel * dt;
        _swayAngle += _swayVelocity * dt;
        if (Mathf.Abs(_swayAngle) < 0.00005f && Mathf.Abs(_swayVelocity) < 0.0005f) { _swayAngle = 0; _swayVelocity = 0; }
        _sway.Basis = new Basis(_swayAxis, _swayAngle);
    }
}

public static class TreeMeta
{
    public static readonly StringName TreeId = "tree_id";
    public static readonly StringName PieceStart = "piece_start";
    public static readonly StringName Branch = "branch";
}
