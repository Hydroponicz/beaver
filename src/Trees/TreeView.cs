using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// A standing tree (and later its stump). Static collider for targeting, trunk + crown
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
    public StaticBody3D Body { get; private set; } = null!;
    public MeshInstance3D? Crown { get; private set; }
    public TrunkSpan Span { get; private set; } = new(0, 1);

    private Node3D _sway = null!;
    private MeshInstance3D _trunk = null!;
    private CollisionShape3D _shape = null!;
    private TreeColors _colors;
    private float _swayAngle, _swayVelocity;
    private Vector3 _swayAxis = Vector3.Right;

    public void Init(TreeData tree)
    {
        TreeId = tree.Id;
        Name = $"Tree{tree.Id}";
        Position = new Vector3(tree.X, tree.Y, tree.Z);
        Rotation = new Vector3(0, tree.Yaw, 0);
        var def = tree.SpeciesDef;
        _colors = TreeColors.For(def);

        _sway = new Node3D { Name = "Sway" };
        AddChild(_sway);
        _trunk = new MeshInstance3D { Name = "Trunk", MaterialOverride = TrunkMeshBuilder.Material };
        _sway.AddChild(_trunk);

        Body = new StaticBody3D { Name = "Body", CollisionLayer = Layers.Trees, CollisionMask = 0 };
        _shape = new CollisionShape3D();
        Body.AddChild(_shape);
        AddChild(Body);

        if (tree.State == TreeState.Standing)
        {
            Crown = new MeshInstance3D
            {
                Name = "Crown",
                Mesh = CrownBuilder.Build(def.CrownShape, tree.Height, def.CrownStart, tree.BaseRadius, _colors.Crown, tree.Seed),
                MaterialOverride = TrunkMeshBuilder.Material,
            };
            _sway.AddChild(Crown);
        }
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

        bool isStump = tree.State == TreeState.Felled;
        _trunk.Mesh = TrunkMeshBuilder.Build(grid, Span.Start, Span.End, _colors, capBottom: false, capTop: isStump, tree.Seed);

        float height = Span.Length * grid.BandHeight;
        if (height <= 0.001f) { _shape.Disabled = true; return; }
        _shape.Disabled = false;
        _shape.Shape = new CylinderShape3D { Radius = grid.BaseRadius, Height = height };
        _shape.Position = new Vector3(0, height * 0.5f, 0);
        Body.SetMeta(TreeMeta.TreeId, TreeId);
        Body.SetMeta(TreeMeta.PieceStart, Span.Start);
    }

    /// <summary>Removes the crown from this node (it rides along with the falling log).</summary>
    public MeshInstance3D? TakeCrown()
    {
        var crown = Crown;
        Crown = null;
        return crown;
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

    public override void _Process(double delta)
    {
        if (_swayAngle == 0 && _swayVelocity == 0) return;
        float dt = (float)delta;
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
}
