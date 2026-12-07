using System;
using System.Collections.Generic;
using System.Linq;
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
    private static readonly CVar<bool> GroundRescue = new CVar<bool>("tree.ground_rescue", true, "Lift logs that slipped under the terrain back on top");
    private static readonly CVar<float> HingeBreakAngle = new CVar<float>("tree.hinge_break", 55f, "Degrees of tilt before the falling tree tears off the stump").WithRange(5f, 89f);
    private static readonly CVar<float> BranchHitbox = new CVar<float>("tree.branch_hitbox", 1.15f, "Branch hitbox size relative to the visible branch (aim forgiveness)").WithRange(0.5f, 3f);
    private static readonly CVar<float> RollDamp = new CVar<float>("log.roll_damp", 0.6f, "Spin damping of a log of log.damp_ref_mass. Heavier logs lose speed slower (drag shrinks relative to mass), so they roll farther and faster").WithRange(0f, 10f);
    private static readonly CVar<float> DampRefMass = new CVar<float>("log.damp_ref_mass", 400f, "Log mass (kg) that gets exactly log.roll_damp; damping scales with sqrt(ref/mass)").WithRange(1f, 100000f);
    private static readonly CVar<float> ImpactThreshold = new CVar<float>("tree.impact_speed", 1.5f, "Minimum velocity change that counts as an impact (m/s)").WithRange(0.1f, 20f);

    public int TreeId { get; private set; }
    public TrunkSpan Span { get; private set; } = new(0, 1);
    public float Radius { get; private set; }
    public float BandHeight { get; private set; }
    public HingeJoint3D? Joint { get; set; }
    public bool Landed { get; set; }
    private double _freeSince = -1; // when it stopped hanging on the stump hinge
    private bool _settledRaised;

    /// <summary>Raised once, after the piece is free of the stump and has come (mostly) to rest.</summary>
    public event Action<TreePiece>? Settled;

    private TreeColors _colors;
    private int _seed;
    private MeshInstance3D _mesh = null!;
    private CollisionShape3D _shape = null!;
    private (int, int) _shapeKey = (-1, -1);
    private Vector3 _balance;
    private MeshInstance3D _branchMesh = null!;
    private readonly Dictionary<int, CollisionShape3D> _branchShapes = new();
    private Area3D _branchArea = null!;
    private Vector3 _previousVelocity;
    private double _jointTime;
    private double _impactCooldown;

    /// <summary>Raised (deferred, main thread) with contact point and impact speed.</summary>
    public event Action<TreePiece, Vector3, float>? Impact;
    /// <summary>What the last <see cref="Impact"/> hit, and how the log was moving just before.</summary>
    public Node? LastImpactCollider { get; private set; }
    public Vector3 LastImpactVelocity { get; private set; }
    private Vector3 _previousVelocityBefore;

    /// <summary>Heavier logs are damped less: drag grows with surface, mass with volume.</summary>
    private void ApplyDamping()
    {
        float k = Mathf.Clamp(Mathf.Sqrt(DampRefMass.Value / Mass), 0.35f, 1.5f);
        AngularDamp = RollDamp.Value * k;
        LinearDamp = 0.05f * k;
    }

    public void Init(TreeData tree, TrunkSpan span, Transform3D frame)
    {
        TreeId = tree.Id;
        Span = span;
        _seed = tree.Seed;
        _colors = TreeColors.For(tree.SpeciesDef);
        Name = $"Log{tree.Id}_{span.Start}";
        CollisionLayer = Layers.Trees;
        CollisionMask = Layers.World | Layers.Trees | Layers.Vehicles;
        ContactMonitor = true;
        ContinuousCd = true; // the terrain is a heightfield with no thickness: fast trunk tips must not tunnel through
        MaxContactsReported = 4;
        AngularDamp = 0.6f;
        LinearDamp = 0.05f;
        PhysicsMaterialOverride = new PhysicsMaterial { Friction = 0.9f, Bounce = 0.05f };
        Transform = frame;

        _mesh = new MeshInstance3D { Name = "Mesh", MaterialOverride = TrunkMeshBuilder.Material };
        AddChild(_mesh);
        _shape = new CollisionShape3D { Name = "Shape" };
        AddChild(_shape);
        _branchMesh = new MeshInstance3D { Name = "Branches", MaterialOverride = TrunkMeshBuilder.Material };
        AddChild(_branchMesh);
        // Branch hitboxes are for aiming only. As physics shapes they acted like stilts and the
        // log balanced on its lower branches with the butt in the air.
        _branchArea = new Area3D { Name = "BranchHitboxes", CollisionLayer = Layers.Trees, CollisionMask = 0, Monitoring = false, Monitorable = false };
        _branchArea.SetMeta(TreeMeta.TreeId, tree.Id);
        AddChild(_branchArea);
        Rebuild(tree);
        RebuildBranches(tree);
    }

    /// <summary>True if this piece still has branches (drawn and with hitboxes).</summary>
    public bool HasBranches => _branchShapes.Count > 0;

    /// <summary>
    /// Rebuilds the branch mesh and syncs one hitbox per uncut branch. Only hitboxes of removed
    /// branches are deleted (changing a body's shapes makes Jolt rebuild its compound shape).
    /// </summary>
    public void RebuildBranches(TreeData tree)
    {
        using var _ = Profiler.Measure("Trees.Branches");
        var branches = tree.BranchesOn(Span).ToList();
        _branchMesh.Mesh = BranchMeshBuilder.Build(tree, branches);

        var keep = branches.Select(b => b.Index).ToHashSet();
        foreach (var index in _branchShapes.Keys.Where(i => !keep.Contains(i)).ToList())
        {
            var shape = _branchShapes[index];
            _branchShapes.Remove(index);
            _branchArea.RemoveChild(shape);
            shape.QueueFree();
        }
        foreach (var b in branches)
        {
            if (_branchShapes.ContainsKey(b.Index)) continue;
            // Hitbox = the shape you see (a pine branch is a wide wedge of foliage, not a stick).
            var shape = new CollisionShape3D
            {
                Name = $"Branch{b.Index}",
                Shape = new ConvexPolygonShape3D { Points = BranchMeshBuilder.HullPoints(tree, b, BranchHitbox.Value) },
            };
            shape.SetMeta(TreeMeta.Branch, b.Index);
            _branchArea.AddChild(shape);
            _branchShapes[b.Index] = shape;
        }
    }

    /// <summary>Branch index for a shape hit by a ray, or -1 if it was the trunk.</summary>
    public static int BranchFromShape(CollisionObject3D body, int shapeIndex)
    {
        if (shapeIndex < 0) return -1;
        uint owner = body.ShapeFindOwner(shapeIndex);
        return body.ShapeOwnerGetOwner(owner) is Node n && n.HasMeta(TreeMeta.Branch) ? n.GetMeta(TreeMeta.Branch).AsInt32() : -1;
    }

    /// <summary>World-space center of this piece's foliage (for leaf bursts), or the trunk middle.</summary>
    public Vector3 FoliageCenterWorld()
    {
        if (_branchMesh.Mesh is { } m) return GlobalTransform * m.GetAabb().GetCenter();
        return GlobalTransform * _balance;
    }

    public void Rebuild(TreeData tree)
    {
        using var _ = Profiler.Measure("Trees.Rebuild");
        var grid = tree.GridOrPristine();
        BandHeight = grid.BandHeight;
        _mesh.Mesh = TrunkMeshBuilder.Build(grid, Span.Start, Span.End, _colors, capBottom: true, capTop: true, _seed);

        float y0 = Span.Start * grid.BandHeight, y1 = Span.End * grid.BandHeight;
        float length = y1 - y0;
        float r0 = grid.OriginalRadiusAtHeight(y0), r1 = grid.OriginalRadiusAtHeight(y1);
        Radius = 0.5f * (r0 + r1);
        // Tapered collider (a 10-sided frustum): the butt sits on the ground properly and the log
        // rolls like a real tapered trunk.
        if (_shapeKey != (Span.Start, Span.End))
        {
            const int sides = 10;
            var pts = new Vector3[sides * 2];
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.Tau / sides;
                var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                pts[i] = dir * r0 * 0.95f + Vector3.Up * y0;
                pts[sides + i] = dir * r1 * 0.95f + Vector3.Up * y1;
            }
            _shape.Shape = new ConvexPolygonShape3D { Points = pts };
            _shape.Position = Vector3.Zero;
            _shapeKey = (Span.Start, Span.End);
        }
        // Frustum volume and balance point (about a third of the way up from the thick end).
        float sum = r0 * r0 + r0 * r1 + r1 * r1;
        Mass = Mathf.Max(5f, Mathf.Pi * length / 3f * sum * tree.SpeciesDef.Density);
        _balance = new Vector3(0, y0 + length * (r0 * r0 + 2 * r0 * r1 + 3 * r1 * r1) / (4f * sum), 0);
        CenterOfMassMode = CenterOfMassModeEnum.Custom;
        CenterOfMass = _balance;
        ApplyDamping();
        SetMeta(TreeMeta.TreeId, TreeId);
        SetMeta(TreeMeta.PieceStart, Span.Start);
        _branchArea?.SetMeta(TreeMeta.PieceStart, Span.Start);
    }

    public void SetSpan(TreeData tree, TrunkSpan span)
    {
        Span = span;
        Name = $"Log{tree.Id}_{span.Start}";
        Rebuild(tree);
        RebuildBranches(tree);
    }

    /// <summary>World-space trunk axis endpoints of this piece.</summary>
    public (Vector3 A, Vector3 B) AxisWorld() =>
        (GlobalTransform * new Vector3(0, Span.Start * BandHeight, 0), GlobalTransform * new Vector3(0, Span.End * BandHeight, 0));

    public override void _PhysicsProcess(double delta)
    {
        _impactCooldown -= delta;
        if (Joint == null && GroundRescue.Value) KeepAboveGround();
        double now = Time.GetTicksMsec() / 1000.0;
        if (Joint == null && _freeSince < 0) _freeSince = now;
        double free = _freeSince < 0 ? 0 : now - _freeSince;
        if (!_settledRaised && free > 0.5
            && (Sleeping || (LinearVelocity.Length() < 0.3f && AngularVelocity.Length() < 0.3f) || free > 3.0))
        {
            _settledRaised = true;
            Settled?.Invoke(this);
        }
        if (Joint == null) return;
        _jointTime += delta;
        float tilt = Mathf.RadToDeg(GlobalBasis.Y.AngleTo(Vector3.Up));
        if (tilt > HingeBreakAngle.Value || _jointTime > 8.0)
        {
            Joint.QueueFree();
            Joint = null;
        }
    }

    /// <summary>
    /// Safety net: a log that slipped under the terrain (fast spinning tip vs. a surface with no
    /// thickness; CCD only covers straight-line motion) is lifted back on top.
    /// </summary>
    private void KeepAboveGround()
    {
        var world = Game.Instance.Sim.World;
        var (a, b) = AxisWorld();
        float worst = 0f;
        foreach (var p in new[] { a, (a + b) * 0.5f, b })
            worst = Mathf.Max(worst, world.Height(p.X, p.Z) - p.Y);
        // Normal contact keeps the axis about a radius above ground. Only act when the whole log is
        // clearly under the surface, so a hard landing never makes a log pop.
        if (worst < Radius + 0.3f) return;
        GlobalPosition += Vector3.Up * (worst + Radius + 0.05f);
        var v = LinearVelocity;
        LinearVelocity = new Vector3(v.X, Mathf.Max(0f, v.Y), v.Z);
        Rescues++;
        Log.Debug($"{Name} was {worst:0.00} m under the ground: lifted back up");
    }

    /// <summary>How many times logs were lifted out of the ground (should stay near 0).</summary>
    public static int Rescues { get; private set; }

    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        Vector3 v = state.LinearVelocity;
        _previousVelocityBefore = _previousVelocity;
        float change = (_previousVelocity - v).Length();
        _previousVelocity = v;
        if (state.GetContactCount() == 0 || _impactCooldown > 0 || change < ImpactThreshold.Value) return;
        _impactCooldown = 0.25;
        Vector3 point = state.GetContactLocalPosition(0);
        LastImpactCollider = state.GetContactColliderObject(0) as Node;
        LastImpactVelocity = _previousVelocityBefore;
        CallDeferred(MethodName.RaiseImpact, point, change);
    }

    private void RaiseImpact(Vector3 point, float speed) => Impact?.Invoke(this, point, speed);
}
