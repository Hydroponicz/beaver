using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>
/// Drag lying logs with a rope (Interact). The rope is tied wherever you pressed Interact on the
/// log and runs to your hand. It only pulls when taut (it can't push), so the log trails behind
/// you, swings round to follow and can still roll; tied near an end it drags nose-first, tied in
/// the middle it drags broadside. The rope's angle from your hand lifts the tied end a little.
/// Heavier logs slow you down. Presentation-side physics (host-authoritative in co-op);
/// selling goes through SellLogCommand.
/// </summary>
public partial class LogDragger : Node
{
    private static readonly CVar<float> Reach = new CVar<float>("drag.reach", 2.6f, "How far you can tie a rope to a log from (m)").WithRange(0.5f, 10f);
    private static readonly CVar<float> RopeLength = new CVar<float>("drag.rope", 2.0f, "Rope length (m). Grabbing from farther away uses that distance").WithRange(0.3f, 10f);
    private static readonly CVar<float> HandHeight = new CVar<float>("drag.hand_height", 1.0f, "Height of the hand holding the rope (m). Higher lifts the tied end more").WithRange(0f, 2f);
    private static readonly CVar<float> Stiffness = new CVar<float>("drag.stiffness", 3500f, "Rope stretchiness: pull (N) per m of stretch").WithRange(0f, 100000f);
    private static readonly CVar<float> Damping = new CVar<float>("drag.damping", 450f, "Rope damping (N per m/s)").WithRange(0f, 20000f);
    private static readonly CVar<float> MaxForce = new CVar<float>("drag.max_force", 5000f, "Strongest pull (N). Upgrades raise this", CVarFlags.Cheat).WithRange(0f, 1000000f);
    private static readonly CVar<float> Break = new CVar<float>("drag.break", 1.6f, "Let go when the rope is stretched this far past its length (m), e.g. log snagged").WithRange(0.1f, 20f);
    private static readonly CVar<float> HeavyMass = new CVar<float>("drag.heavy", 900f, "Mass (kg) at which you are slowed the most").WithRange(1f, 100000f);
    private static readonly CVar<float> Slowest = new CVar<float>("drag.slowest", 0.45f, "Walk speed multiplier when dragging a heavy log").WithRange(0.05f, 1f);
    private static readonly CVar<float> RopeThickness = new CVar<float>("drag.rope_thickness", 0.035f, "Rope radius (visual, m)").WithRange(0.005f, 0.2f);

    private PlayerController _player = null!;
    private MeshInstance3D _rope = null!;
    private ImmediateMesh _ropeMesh = null!;
    private float _ropeLength;

    /// <summary>The log you'd grab right now (null when dragging or nothing in reach).</summary>
    public TreePiece? Candidate { get; private set; }
    public TreePiece? Dragged { get; private set; }
    public bool IsDragging => Dragged != null;
    /// <summary>Where the rope is tied, in the log's local frame.</summary>
    private Vector3 _grabLocal;

    public override void _Ready()
    {
        _player = GetParent<PlayerController>();
        if (TreeManager.Instance != null) TreeManager.Instance.PieceRemoved += OnPieceRemoved;
        _ropeMesh = new ImmediateMesh();
        // A Node3D under a plain Node is positioned in world space, which is what the rope wants.
        _rope = new MeshInstance3D
        {
            Name = "Rope",
            Mesh = _ropeMesh,
            Visible = false,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("C9A36B"), Roughness = 1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled },
        };
        AddChild(_rope);
    }

    public override void _ExitTree()
    {
        if (TreeManager.Instance != null) TreeManager.Instance.PieceRemoved -= OnPieceRemoved;
        Release("exit");
    }

    private void OnPieceRemoved(TreePiece piece)
    {
        if (piece == Dragged) Release("log removed");
        if (piece == Candidate) Candidate = null;
    }

    /// <summary>The hand holding the rope (right side of the body, about waist height).</summary>
    private Vector3 Hand => _player.GlobalPosition + _player.GlobalBasis * new Vector3(0.32f, HandHeight.Value, -0.1f);

    public override void _Process(double delta)
    {
        bool blocked = Game.Instance.GameplayInputBlocked;
        if (IsDragging)
        {
            Candidate = null;
            if (!blocked && (Godot.Input.IsActionJustPressed(Actions.Interact) || Godot.Input.IsActionJustPressed(Actions.Primary))) Release();
            else DrawRope();
            return;
        }
        Candidate = blocked || _player.Noclip ? null : FindCandidate(out _grabLocal);
        if (Candidate != null && Godot.Input.IsActionJustPressed(Actions.Interact)) Grab(Candidate, _grabLocal);
    }

    private TreePiece? FindCandidate(out Vector3 grabLocal)
    {
        grabLocal = default;
        var cam = _player.Rig.Camera;
        Vector3 from = cam.GlobalPosition, dir = -cam.GlobalBasis.Z;
        float length = from.DistanceTo(_player.Chest) + Reach.Value + 1f;
        var query = PhysicsRayQueryParameters3D.Create(from, from + dir * length, Layers.Trees, new Godot.Collections.Array<Rid> { _player.GetRid() });
        query.CollideWithAreas = true; // aiming at a branch still means "this log"
        var hit = cam.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return null;
        var node = hit["collider"].AsGodotObject() as Node;
        var piece = node as TreePiece ?? node?.GetParent() as TreePiece;
        var point = hit["position"].AsVector3();
        if (piece == null || piece.Joint != null || point.DistanceTo(_player.Chest) > Reach.Value) return null;

        // Tie the rope right where you aimed. On a branch, tie it to the trunk at that height instead.
        var local = piece.ToLocal(point);
        float start = piece.Span.Start * piece.BandHeight, end = piece.Span.End * piece.BandHeight;
        local.Y = Mathf.Clamp(local.Y, start + 0.05f, end - 0.05f);
        var radial = new Vector2(local.X, local.Z);
        float r = piece.Radius;
        if (radial.Length() > r) radial = radial.Normalized() * r;
        grabLocal = new Vector3(radial.X, local.Y, radial.Y);
        return piece;
    }

    public void Grab(TreePiece piece, Vector3 grabLocal)
    {
        Dragged = piece;
        _grabLocal = grabLocal;
        _ropeLength = Mathf.Max(RopeLength.Value, Hand.DistanceTo(piece.ToGlobal(grabLocal)));
        piece.Sleeping = false;
        _rope.Visible = true;
        DrawRope();
        Beaver.UI.Hints.Instance?.Complete("dragged");
        Beaver.UI.Hints.Instance?.Show("sell");
        Log.Debug($"Rope tied to log {piece.Name} ({piece.Mass:0} kg), rope {_ropeLength:0.0} m");
    }

    public void Release(string reason = "let go")
    {
        if (Dragged != null) Log.Debug($"Released log ({reason})");
        Dragged = null;
        if (IsInstanceValid(_rope)) _rope.Visible = false;
        if (IsInstanceValid(_player)) _player.DragSpeedMultiplier = 1f;
    }

    public override void _PhysicsProcess(double delta)
    {
        var log = Dragged;
        if (log == null) return;
        if (!IsInstanceValid(log) || log.Joint != null || _player.Noclip) { Release("log gone"); return; }

        Vector3 grab = log.ToGlobal(_grabLocal);
        Vector3 hand = Hand;
        Vector3 toHand = hand - grab;
        float dist = toHand.Length();
        float stretch = dist - _ropeLength;
        if (stretch > Break.Value) { Release($"rope stretched {stretch:0.0} m past its length"); return; }

        float heavy = Mathf.Clamp(log.Mass / HeavyMass.Value, 0f, 1f);
        _player.DragSpeedMultiplier = Mathf.Lerp(1f, Slowest.Value, heavy);
        if (stretch <= 0f || dist < 1e-4f) return; // slack rope pulls nothing

        Vector3 dir = toHand / dist;
        Vector3 com = log.ToGlobal(log.CenterOfMass);
        Vector3 grabVel = log.LinearVelocity + log.AngularVelocity.Cross(grab - com);
        float separating = (_player.Velocity - grabVel).Dot(dir); // > 0: hand moving away from the tie point
        float pull = Mathf.Clamp(stretch * Stiffness.Value + separating * Damping.Value, 0f, MaxForce.Value); // a rope can't push
        log.Sleeping = false;
        log.ApplyForce(dir * pull, grab - log.GlobalPosition);
    }

    /// <summary>Rope from hand to tie point: a thin tube that sags when slack and pulls straight when taut.</summary>
    private void DrawRope()
    {
        var log = Dragged;
        _ropeMesh.ClearSurfaces();
        if (log == null || !IsInstanceValid(log)) return;
        Vector3 a = Hand, b = log.ToGlobal(_grabLocal);
        float d = a.DistanceTo(b);
        float sag = d < _ropeLength ? 0.5f * Mathf.Sqrt(_ropeLength * _ropeLength - d * d) : 0f;
        const int segments = 14, sides = 5;
        float radius = RopeThickness.Value;
        var points = new Vector3[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float t = (float)i / segments;
            points[i] = a.Lerp(b, t) + Vector3.Down * (sag * 4f * t * (1f - t));
        }
        _ropeMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i < segments; i++)
        {
            Vector3 p0 = points[i], p1 = points[i + 1];
            Vector3 axis = (p1 - p0).Normalized();
            Vector3 side = axis.Cross(Mathf.Abs(axis.Y) > 0.9f ? Vector3.Right : Vector3.Up).Normalized();
            Vector3 up = side.Cross(axis);
            for (int k = 0; k < sides; k++)
            {
                float a0 = Mathf.Tau * k / sides, a1 = Mathf.Tau * (k + 1) / sides;
                Vector3 n0 = side * Mathf.Cos(a0) + up * Mathf.Sin(a0), n1 = side * Mathf.Cos(a1) + up * Mathf.Sin(a1);
                Vector3 v00 = p0 + n0 * radius, v01 = p0 + n1 * radius, v10 = p1 + n0 * radius, v11 = p1 + n1 * radius;
                _ropeMesh.SurfaceSetNormal(n0); _ropeMesh.SurfaceAddVertex(v00);
                _ropeMesh.SurfaceSetNormal(n0); _ropeMesh.SurfaceAddVertex(v10);
                _ropeMesh.SurfaceSetNormal(n1); _ropeMesh.SurfaceAddVertex(v11);
                _ropeMesh.SurfaceSetNormal(n0); _ropeMesh.SurfaceAddVertex(v00);
                _ropeMesh.SurfaceSetNormal(n1); _ropeMesh.SurfaceAddVertex(v11);
                _ropeMesh.SurfaceSetNormal(n1); _ropeMesh.SurfaceAddVertex(v01);
            }
        }
        _ropeMesh.SurfaceEnd();
    }

    [ConCommand("drag.release", "Let go of the dragged log")]
    private static string ReleaseCmd()
    {
        var d = PlayerController.Local?.Dragger;
        if (d?.Dragged == null) return "Not dragging.";
        d.Release();
        return "Released.";
    }

    [ConCommand("drag.status", "What you're dragging / could grab")]
    private static string Status()
    {
        var d = PlayerController.Local?.Dragger;
        if (d == null) return "No player.";
        if (d.Dragged is { } log)
        {
            float rope = d.Hand.DistanceTo(log.ToGlobal(d._grabLocal));
            var com = log.ToGlobal(log.CenterOfMass);
            return $"Dragging {log.Name}: {log.Mass:0} kg, center {com.X:0.0}, {com.Y:0.00}, {com.Z:0.0}, speed {log.LinearVelocity.Length():0.0} m/s, rope {rope:0.0}/{d._ropeLength:0.0} m, walk x{PlayerController.Local!.DragSpeedMultiplier:0.00}, touching: {string.Join(", ", System.Linq.Enumerable.Select(log.GetCollidingBodies(), b => b.Name))}";
        }
        return d.Candidate is { } c ? $"Could grab {c.Name} ({c.Mass:0} kg)" : "Nothing in reach.";
    }

    [ConCommand("drag.grab", "Walk to the nearest lying log and grab it (testing): drag.grab [near|butt|top]")]
    private static string GrabNearest(string which = "near")
    {
        var p = PlayerController.Local;
        if (p == null || TreeManager.Instance == null) return "No player.";
        TreePiece? best = null;
        float bestD = float.MaxValue;
        foreach (var piece in TreeManager.Instance.Pieces)
        {
            if (!IsInstanceValid(piece) || piece.Joint != null) continue;
            float d = piece.GlobalPosition.DistanceTo(p.GlobalPosition);
            if (d < bestD) { bestD = d; best = piece; }
        }
        if (best == null) return "No logs.";
        var (a, b) = best.AxisWorld();
        bool nearA = which switch { "butt" => true, "top" => false, _ => a.DistanceTo(p.GlobalPosition) < b.DistanceTo(p.GlobalPosition) };
        float start = best.Span.Start * best.BandHeight, end = best.Span.End * best.BandHeight;
        // Step up to that end (just past it) so the rope starts slack, and tie it near the end.
        Vector3 endPos = nearA ? a : b, other = nearA ? b : a;
        Vector3 outward = new Vector3(endPos.X - other.X, 0, endPos.Z - other.Z).Normalized();
        p.GlobalPosition = new Vector3(endPos.X, p.GlobalPosition.Y, endPos.Z) + outward * 1.2f;
        p.Dragger.Grab(best, new Vector3(best.Radius, nearA ? start + 0.25f : end - 0.25f, 0));
        return $"Grabbed {best.Name} by the {(nearA ? "butt" : "top")} end, at {endPos.X:0.0}, {endPos.Z:0.0}";
    }
}
