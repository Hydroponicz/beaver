using System;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// A physical trunk piece: the falling tree, then logs after bucking. Its origin is the
/// tree's base frame (so tree-local hit coordinates work unchanged); the collider sits
/// over the piece's band range.
/// </summary>
public partial class TreePiece : RigidBody3D
{
    private static readonly CVar<float> HingeBreakAngle = new CVar<float>("tree.hinge_break", 55f, "Degrees of tilt before the falling tree tears off the stump").WithRange(5f, 89f);
    private static readonly CVar<float> ImpactThreshold = new CVar<float>("tree.impact_speed", 1.5f, "Minimum velocity change that counts as an impact (m/s)").WithRange(0.1f, 20f);

    public int TreeId { get; private set; }
    public TrunkSpan Span { get; private set; } = new(0, 1);
    public float Radius { get; private set; }
    public float BandHeight { get; private set; }
    public HingeJoint3D? Joint { get; set; }
    public MeshInstance3D? Crown { get; private set; }
    public bool Landed { get; set; }

    private TreeColors _colors;
    private int _seed;
    private MeshInstance3D _mesh = null!;
    private CollisionShape3D _shape = null!;
    private Vector3 _previousVelocity;
    private double _jointTime;
    private double _impactCooldown;

    /// <summary>Raised (deferred, main thread) with contact point and impact speed.</summary>
    public event Action<TreePiece, Vector3, float>? Impact;

    public void Init(TreeData tree, TrunkSpan span, Transform3D frame)
    {
        TreeId = tree.Id;
        Span = span;
        _seed = tree.Seed;
        _colors = TreeColors.For(tree.SpeciesDef);
        Name = $"Log{tree.Id}_{span.Start}";
        CollisionLayer = Layers.Trees;
        CollisionMask = Layers.World | Layers.Trees;
        ContactMonitor = true;
        MaxContactsReported = 4;
        AngularDamp = 0.6f;
        LinearDamp = 0.05f;
        PhysicsMaterialOverride = new PhysicsMaterial { Friction = 0.9f, Bounce = 0.05f };
        Transform = frame;

        _mesh = new MeshInstance3D { Name = "Mesh", MaterialOverride = TrunkMeshBuilder.Material };
        AddChild(_mesh);
        _shape = new CollisionShape3D { Name = "Shape" };
        AddChild(_shape);
        Rebuild(tree);
    }

    public void Rebuild(TreeData tree)
    {
        using var _ = Profiler.Measure("Trees.Rebuild");
        var grid = tree.GridOrPristine();
        BandHeight = grid.BandHeight;
        _mesh.Mesh = TrunkMeshBuilder.Build(grid, Span.Start, Span.End, _colors, capBottom: true, capTop: true, _seed);

        float y0 = Span.Start * grid.BandHeight, y1 = Span.End * grid.BandHeight;
        float length = y1 - y0;
        Radius = 0.5f * (grid.OriginalRadiusAtHeight(y0) + grid.OriginalRadiusAtHeight(y1));
        _shape.Shape = new CylinderShape3D { Radius = Radius * 0.95f, Height = length };
        _shape.Position = new Vector3(0, y0 + length * 0.5f, 0);
        Mass = Mathf.Max(5f, Mathf.Pi * Radius * Radius * length * tree.SpeciesDef.Density);
        SetMeta(TreeMeta.TreeId, TreeId);
        SetMeta(TreeMeta.PieceStart, Span.Start);
    }

    public void SetSpan(TreeData tree, TrunkSpan span)
    {
        Span = span;
        Name = $"Log{tree.Id}_{span.Start}";
        Rebuild(tree);
    }

    public void AttachCrown(MeshInstance3D? crown)
    {
        if (crown == null) return;
        crown.Reparent(this, keepGlobalTransform: true);
        Crown = crown;
    }

    public MeshInstance3D? TakeCrown()
    {
        var c = Crown;
        Crown = null;
        return c;
    }

    /// <summary>World-space trunk axis endpoints of this piece.</summary>
    public (Vector3 A, Vector3 B) AxisWorld() =>
        (GlobalTransform * new Vector3(0, Span.Start * BandHeight, 0), GlobalTransform * new Vector3(0, Span.End * BandHeight, 0));

    public override void _PhysicsProcess(double delta)
    {
        _impactCooldown -= delta;
        if (Joint == null) return;
        _jointTime += delta;
        float tilt = Mathf.RadToDeg(GlobalBasis.Y.AngleTo(Vector3.Up));
        if (tilt > HingeBreakAngle.Value || _jointTime > 8.0)
        {
            Joint.QueueFree();
            Joint = null;
        }
    }

    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        Vector3 v = state.LinearVelocity;
        float change = (_previousVelocity - v).Length();
        _previousVelocity = v;
        if (state.GetContactCount() == 0 || _impactCooldown > 0 || change < ImpactThreshold.Value) return;
        _impactCooldown = 0.25;
        Vector3 point = state.GetContactLocalPosition(0);
        CallDeferred(MethodName.RaiseImpact, point, change);
    }

    private void RaiseImpact(Vector3 point, float speed) => Impact?.Invoke(this, point, speed);
}
