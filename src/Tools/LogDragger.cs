using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>
/// Drag lying logs by one end (Interact). The grabbed end is lifted a little and pulled on a
/// springy "rope": it only pulls when you walk away from it, so the log trails behind you and
/// can still roll and swing. Heavier logs slow you down.
/// Presentation-side physics (host-authoritative in co-op); selling goes through SellLogCommand.
/// </summary>
public partial class LogDragger : Node
{
    private static readonly CVar<float> Reach = new CVar<float>("drag.reach", 2.6f, "How far you can grab a log from (m)").WithRange(0.5f, 10f);
    private static readonly CVar<float> Hold = new CVar<float>("drag.hold", 1.4f, "Rope length: how far behind you the grabbed end trails (m)").WithRange(0.3f, 6f);
    private static readonly CVar<float> Lift = new CVar<float>("drag.lift", 0.55f, "Height the grabbed end is lifted to (m)").WithRange(0f, 2f);
    private static readonly CVar<float> Stiffness = new CVar<float>("drag.stiffness", 3500f, "Rope spring strength (N per m of stretch)").WithRange(0f, 100000f);
    private static readonly CVar<float> Damping = new CVar<float>("drag.damping", 450f, "Rope damping (N per m/s)").WithRange(0f, 20000f);
    private static readonly CVar<float> MaxForce = new CVar<float>("drag.max_force", 5000f, "Strongest pull (N). Upgrades raise this", CVarFlags.Cheat).WithRange(0f, 1000000f);
    private static readonly CVar<float> Break = new CVar<float>("drag.break", 3.2f, "Let go when the grabbed end is this far away (m)").WithRange(0.5f, 20f);
    private static readonly CVar<float> HeavyMass = new CVar<float>("drag.heavy", 900f, "Mass (kg) at which you are slowed the most").WithRange(1f, 100000f);
    private static readonly CVar<float> Slowest = new CVar<float>("drag.slowest", 0.45f, "Walk speed multiplier when dragging a heavy log").WithRange(0.05f, 1f);
    private static readonly CVar<float> EndInset = new CVar<float>("drag.end_inset", 0.25f, "Grab this far in from the log end (m)").WithRange(0f, 2f);

    private PlayerController _player = null!;

    /// <summary>The log you'd grab right now (null when dragging or nothing in reach).</summary>
    public TreePiece? Candidate { get; private set; }
    public TreePiece? Dragged { get; private set; }
    public bool IsDragging => Dragged != null;
    /// <summary>Grab point in the log's local frame (on its axis, near one end).</summary>
    private Vector3 _grabLocal;

    public override void _Ready()
    {
        _player = GetParent<PlayerController>();
        if (TreeManager.Instance != null) TreeManager.Instance.PieceRemoved += OnPieceRemoved;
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

    public override void _Process(double delta)
    {
        bool blocked = Game.Instance.GameplayInputBlocked;
        if (IsDragging)
        {
            Candidate = null;
            if (!blocked && (Godot.Input.IsActionJustPressed(Actions.Interact) || Godot.Input.IsActionJustPressed(Actions.Primary))) Release();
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

        // Snap the grab to the nearer end, on the axis: dragging by the end makes the log trail nicely.
        var local = piece.ToLocal(point);
        float start = piece.Span.Start * piece.BandHeight, end = piece.Span.End * piece.BandHeight;
        float inset = Mathf.Min(EndInset.Value, (end - start) * 0.25f);
        float y = local.Y - start < end - local.Y ? start + inset : end - inset;
        grabLocal = new Vector3(0, y, 0);
        return piece;
    }

    public void Grab(TreePiece piece, Vector3 grabLocal)
    {
        Dragged = piece;
        _grabLocal = grabLocal;
        piece.Sleeping = false;
        Beaver.UI.Hints.Instance?.Complete("dragged");
        Beaver.UI.Hints.Instance?.Show("sell");
        Log.Debug($"Dragging log {piece.Name} ({piece.Mass:0} kg)");
    }

    public void Release(string reason = "let go")
    {
        if (Dragged != null) Log.Debug($"Released log ({reason})");
        Dragged = null;
        if (IsInstanceValid(_player)) _player.DragSpeedMultiplier = 1f;
    }

    public override void _PhysicsProcess(double delta)
    {
        var log = Dragged;
        if (log == null) return;
        if (!IsInstanceValid(log) || log.Joint != null || _player.Noclip) { Release("log gone"); return; }

        Vector3 grab = log.ToGlobal(_grabLocal);
        Vector3 anchor = _player.GlobalPosition;
        Vector3 flat = new Vector3(grab.X - anchor.X, 0, grab.Z - anchor.Z);
        float dist = flat.Length();
        if (dist > Break.Value || Mathf.Abs(grab.Y - anchor.Y) > Break.Value) { Release($"rope stretched to {dist:0.0} m"); return; }

        // Rope: horizontal pull only when stretched past the rope length; vertical lift always.
        Vector3 target = grab;
        if (dist > Hold.Value) target = anchor + flat / dist * Hold.Value + Vector3.Up * (grab.Y - anchor.Y);
        target.Y = anchor.Y + Lift.Value;

        Vector3 com = log.ToGlobal(log.CenterOfMass);
        Vector3 grabVel = log.LinearVelocity + log.AngularVelocity.Cross(grab - com);
        Vector3 relVel = grabVel - _player.Velocity;
        if (dist <= Hold.Value) relVel = new Vector3(0, relVel.Y, 0); // slack rope: no horizontal damping
        Vector3 force = (target - grab) * Stiffness.Value - relVel * Damping.Value;
        force = force.LimitLength(MaxForce.Value);
        log.Sleeping = false;
        log.ApplyForce(force, grab - log.GlobalPosition);

        float heavy = Mathf.Clamp(log.Mass / HeavyMass.Value, 0f, 1f);
        _player.DragSpeedMultiplier = Mathf.Lerp(1f, Slowest.Value, heavy);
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
            var com = log.ToGlobal(log.CenterOfMass);
            return $"Dragging {log.Name}: {log.Mass:0} kg, center {com.X:0.0}, {com.Y:0.00}, {com.Z:0.0}, speed {log.LinearVelocity.Length():0.0} m/s, walk x{PlayerController.Local!.DragSpeedMultiplier:0.00}, touching: {string.Join(", ", System.Linq.Enumerable.Select(log.GetCollidingBodies(), b => b.Name))}";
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
        // Step up to that end (just past it) so the rope starts slack.
        Vector3 endPos = nearA ? a : b, other = nearA ? b : a;
        Vector3 outward = new Vector3(endPos.X - other.X, 0, endPos.Z - other.Z).Normalized();
        p.GlobalPosition = new Vector3(endPos.X, p.GlobalPosition.Y, endPos.Z) + outward * 1.2f;
        p.Dragger.Grab(best, new Vector3(0, nearA ? start + 0.25f : end - 0.25f, 0));
        return $"Grabbed {best.Name} by the {(nearA ? "butt" : "top")} end, at {endPos.X:0.0}, {endPos.Z:0.0}";
    }
}
