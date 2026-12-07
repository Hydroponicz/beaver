using System.Collections.Generic;

using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Vehicles;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// Young trees and shrubs have no physical collider (layer <see cref="Layers.Brush"/>, which vehicles, logs and
/// players don't collide with). Instead, each physics frame this works out how far anything pressing on them
/// bends them, from plain geometry:
/// - a vehicle (its <see cref="Skidder.KeepOut"/> box): the trunk is pushed out of the box, in the direction of
///   travel (or sideways when that's shorter). Bend = atan(push / contact height). Past the break angle the tree
///   snaps (<see cref="TreeManager.Crush"/>: young trees fall as small logs, shrubs are flattened). Bending
///   resists the vehicle a little (stiffness grows with trunk radius³).
/// - a player on foot: brushes saplings aside (a small bend, never breaks them).
/// - a moving log (a falling tree, a log dragged by the winch): snaps the saplings it sweeps through.
/// Canopy trees are solid; a vehicle running into one makes it shake (<see cref="TreeView.Wobble"/>).
/// </summary>
public partial class BrushPusher : Node
{
    private static readonly CVar<bool> Enabled = new CVar<bool>("tree.push", true, "Vehicles, players and moving logs bend and push over young trees and shrubs");
    private static readonly CVar<float> BreakDeg = new CVar<float>("tree.push_break", 55f, "A young tree snaps when a vehicle bends it this far (deg)").WithRange(5f, 89f);
    private static readonly CVar<float> BushBreakDeg = new CVar<float>("tree.bush_break", 40f, "A shrub is flattened when a vehicle bends it this far (deg)").WithRange(5f, 89f);
    private static readonly CVar<float> ContactHeight = new CVar<float>("tree.push_height", 0.45f, "Lowest height (m) a vehicle presses on a trunk; lower = bends (and snaps) sooner").WithRange(0.05f, 3f);
    private static readonly CVar<float> Resist = new CVar<float>("tree.push_resist", 6000f, "Force (N) a 5 cm-radius young tree bent 1 rad pushes back on a vehicle; scales with radius³").WithRange(0f, 1000000f);
    private static readonly CVar<float> PlayerBendDeg = new CVar<float>("tree.push_player", 25f, "Most a player on foot bends a sapling (deg)").WithRange(0f, 80f);
    private static readonly CVar<float> LogSnapSpeed = new CVar<float>("tree.push_log_speed", 1.0f, "A log moving at least this fast (m/s) snaps young trees and shrubs it sweeps through").WithRange(0.05f, 50f);
    private static readonly CVar<int> MaxPerFrame = new CVar<int>("tree.push_per_frame", 4, "Most trees pushed over per physics frame (each falling sapling is a new physics body)").WithRange(1, 100);
    private static readonly CVar<float> BumpWobble = new CVar<float>("tree.bump_wobble", 1.6f, "How hard a canopy tree shakes when a vehicle drives into it (per m/s)").WithRange(0f, 50f);

    private const float PlayerRadius = 0.35f;

    private readonly List<TreeView> _brush = new();
    private readonly List<TreeView> _canopy = new();
    private readonly List<(TreeView View, Vector3 Dir, PhysicsBody3D? By, int PlayerId)> _crush = new();
    private readonly Dictionary<ulong, double> _bumped = new();
    private static int _crushedTotal;

    public override void _PhysicsProcess(double delta)
    {
        var trees = TreeManager.Instance;
        if (trees == null || !Enabled.Value) return;
        using var _ = Profiler.Measure("Trees.Brush");

        _brush.Clear();
        _canopy.Clear();
        foreach (var v in trees.Views)
        {
            if (!v.Standing || !IsInstanceValid(v)) continue;
            (v.Pushable ? _brush : _canopy).Add(v);
        }
        _crush.Clear();

        if (VehicleManager.Instance is { } vehicles)
            foreach (var s in vehicles.Views)
            {
                PushByVehicle(s);
                BumpCanopy(s);
            }
        if (PlayerController.Local is { InVehicle: false } player) PushByPlayer(player);
        if (_brush.Count > 0)
            foreach (var piece in trees.Pieces)
                if (IsInstanceValid(piece) && !piece.Sleeping) PushByLog(piece);

        int done = 0;
        var seen = new HashSet<TreeView>();
        foreach (var (view, dir, by, playerId) in _crush)
        {
            if (done >= MaxPerFrame.Value) break;
            if (!seen.Add(view) || !IsInstanceValid(view) || !view.Standing) continue;
            trees.Crush(view, dir, by, playerId);
            done++;
            _crushedTotal++;
        }
    }

    // ------------------------------------------------------------------ vehicles

    private void PushByVehicle(Skidder s)
    {
        var xf = s.GlobalTransform;
        var inv = xf.AffineInverse();
        var box = Skidder.KeepOut;
        Vector3 vLocal = inv.Basis * s.LinearVelocity;
        float reach = box.Size.Length() * 0.5f + 1f;
        Vector3 center = xf * box.GetCenter();
        int playerId = s.Driven ? Simulation.LocalPlayerId : Simulation.WorldPlayerId;

        foreach (var view in _brush)
        {
            Vector3 b = view.GlobalPosition;
            if (Flat(b - center).Length() > reach) continue;
            Vector3 local = inv * b;
            Vector3 top = inv * (b + Vector3.Up * view.TrunkHeight);
            if (Mathf.Max(local.Y, top.Y) < box.Position.Y || local.Y > box.End.Y) continue;

            float r = view.BaseRadius;
            float minX = box.Position.X - r, maxX = box.End.X + r, minZ = box.Position.Z - r, maxZ = box.End.Z + r;
            if (local.X <= minX || local.X >= maxX || local.Z <= minZ || local.Z >= maxZ) continue;

            // Shortest way out of the box: sideways, or the way the vehicle is going (it's run over, bent ahead).
            float best = float.MaxValue;
            Vector3 dir = Vector3.Zero;
            void Try(float d, Vector3 localDir) { if (d < best) { best = d; dir = localDir; } }
            Try(local.X - minX, Vector3.Left);
            Try(maxX - local.X, Vector3.Right);
            bool moving = Mathf.Abs(vLocal.Z) > 0.3f;
            if (!moving || vLocal.Z < 0) Try(local.Z - minZ, Vector3.Forward);
            if (!moving || vLocal.Z > 0) Try(maxZ - local.Z, Vector3.Back);

            float hc = Mathf.Clamp(box.Position.Y - local.Y, ContactHeight.Value, Mathf.Max(ContactHeight.Value, view.TrunkHeight * 0.85f));
            float angle = Mathf.Atan2(best, hc);
            Vector3 worldDir = Flat(xf.Basis * dir).Normalized();
            if (worldDir == Vector3.Zero) continue;
            view.Push(worldDir, Mathf.Min(angle, Mathf.DegToRad(85f)));

            // It pushes back a little (a thicket slows you down; a lone sapling hardly at all).
            float stiffness = Resist.Value * Mathf.Pow(r / 0.05f, 3f) * (view.IsBush ? 0.5f : 1f);
            Vector3 contact = b + Vector3.Up * hc;
            s.ApplyForce(-worldDir * stiffness * angle, contact - s.GlobalPosition);

            float limit = Mathf.DegToRad(view.IsBush ? BushBreakDeg.Value : BreakDeg.Value);
            if (angle >= limit) _crush.Add((view, worldDir, s, playerId));
        }
    }

    /// <summary>Driving into a canopy tree shakes it (once per bump).</summary>
    private void BumpCanopy(Skidder s)
    {
        float speed = Flat(s.LinearVelocity).Length();
        if (speed < 0.8f) return;
        var xf = s.GlobalTransform;
        var inv = xf.AffineInverse();
        var box = Skidder.KeepOut;
        Vector3 center = xf * box.GetCenter();
        float reach = box.Size.Length() * 0.5f + 2f;
        double now = Time.GetTicksMsec() / 1000.0;
        const float margin = 0.35f; // a frame or two ahead of the collision, while the speed is still there
        foreach (var view in _canopy)
        {
            Vector3 b = view.GlobalPosition;
            if (Flat(b - center).Length() > reach) continue;
            Vector3 local = inv * b;
            float r = view.BaseRadius + margin;
            if (local.X <= box.Position.X - r || local.X >= box.End.X + r || local.Z <= box.Position.Z - r || local.Z >= box.End.Z + r) continue;
            ulong key = view.GetInstanceId();
            if (_bumped.TryGetValue(key, out double last) && now - last < 0.8) { _bumped[key] = now; continue; }
            _bumped[key] = now;
            // Thick trees barely notice; a skinny one shakes hard.
            float size = Mathf.Clamp(0.25f / Mathf.Max(0.05f, view.BaseRadius), 0.3f, 3f);
            view.Wobble(Flat(s.LinearVelocity).Normalized(), speed * BumpWobble.Value * size);
            Log.Debug($"{s.Name} bumped {view.Name} at {speed:0.0} m/s");
            Fx.FxManager.Instance?.Thud(b + Vector3.Up, Mathf.Clamp(speed / 6f, 0.1f, 1f));
        }
        if (_bumped.Count > 256)
        {
            var stale = new List<ulong>();
            foreach (var (k, t) in _bumped) if (now - t > 2.0) stale.Add(k);
            foreach (var k in stale) _bumped.Remove(k);
        }
    }

    // ------------------------------------------------------------------ players

    private void PushByPlayer(PlayerController player)
    {
        Vector3 p = player.GlobalPosition;
        float maxBend = Mathf.DegToRad(PlayerBendDeg.Value);
        if (maxBend <= 0f) return;
        foreach (var view in _brush)
        {
            Vector3 rel = Flat(view.GlobalPosition - p);
            float reach = PlayerRadius + view.BaseRadius;
            float d = rel.Length();
            if (d >= reach || Mathf.Abs(view.GlobalPosition.Y - p.Y) > 1.2f) continue;
            Vector3 dir = d > 0.01f ? rel / d : Flat(player.Velocity).Normalized();
            if (dir == Vector3.Zero) continue;
            float hc = Mathf.Min(0.9f, view.TrunkHeight * 0.7f);
            view.Push(dir, Mathf.Min(maxBend, Mathf.Atan2(reach - d, hc)));
        }
    }

    // ------------------------------------------------------------------ logs

    private void PushByLog(TreePiece piece)
    {
        if (piece.LinearVelocity.LengthSquared() < 0.01f && piece.AngularVelocity.LengthSquared() < 0.01f) return;
        var (a, b) = piece.AxisWorld();
        Vector3 mid = (a + b) * 0.5f;
        float half = (b - a).Length() * 0.5f;
        Vector3 com = piece.ToGlobal(piece.CenterOfMass);
        foreach (var view in _brush)
        {
            Vector3 p0 = view.GlobalPosition;
            if (Flat(p0 - mid).Length() > half + 2f) continue;
            Vector3 p1 = p0 + Vector3.Up * view.TrunkHeight * 0.9f;
            ClosestPoints(a, b, p0, p1, out Vector3 onLog, out Vector3 onTree);
            if (onLog.DistanceTo(onTree) > piece.Radius + view.BaseRadius + 0.15f) continue;
            Vector3 v = piece.LinearVelocity + piece.AngularVelocity.Cross(onLog - com);
            Vector3 flat = Flat(v);
            if (flat.Length() < LogSnapSpeed.Value && v.Length() < LogSnapSpeed.Value * 2f) continue;
            Vector3 dir = flat.LengthSquared() > 1e-4f ? flat.Normalized() : Flat(onTree - onLog).Normalized();
            if (dir == Vector3.Zero) dir = Vector3.Forward;
            _crush.Add((view, dir, piece, Simulation.WorldPlayerId));
        }
    }

    // ------------------------------------------------------------------ helpers

    private static Vector3 Flat(Vector3 v) => new(v.X, 0f, v.Z);

    /// <summary>Closest points between segments [a,b] and [c,d].</summary>
    private static void ClosestPoints(Vector3 a, Vector3 b, Vector3 c, Vector3 d, out Vector3 p, out Vector3 q)
    {
        Vector3 d1 = b - a, d2 = d - c, r = a - c;
        float aa = d1.Dot(d1), ee = d2.Dot(d2), f = d2.Dot(r);
        float s, t;
        if (aa < 1e-8f) { s = 0; t = Mathf.Clamp(f / Mathf.Max(ee, 1e-8f), 0, 1); }
        else
        {
            float cc = d1.Dot(r);
            if (ee < 1e-8f) { t = 0; s = Mathf.Clamp(-cc / aa, 0, 1); }
            else
            {
                float bb = d1.Dot(d2), denom = aa * ee - bb * bb;
                s = denom > 1e-8f ? Mathf.Clamp((bb * f - cc * ee) / denom, 0, 1) : 0f;
                t = (bb * s + f) / ee;
                if (t < 0) { t = 0; s = Mathf.Clamp(-cc / aa, 0, 1); }
                else if (t > 1) { t = 1; s = Mathf.Clamp((bb - cc) / aa, 0, 1); }
            }
        }
        p = a + d1 * s;
        q = c + d2 * t;
    }

    // ------------------------------------------------------------------ console

    [ConCommand("tree.brush", "Young trees and shrubs near the player (full nodes), and how many have been pushed over")]
    private static string Info()
    {
        var trees = TreeManager.Instance;
        if (trees == null) return "No trees.";
        int young = 0, bushes = 0, canopy = 0;
        foreach (var v in trees.Views)
        {
            if (!v.Standing) continue;
            if (v.IsBush) bushes++;
            else if (v.Pushable) young++;
            else canopy++;
        }
        return $"Standing full trees: {canopy} canopy, {young} young, {bushes} shrubs. Pushed over this session: {_crushedTotal}.";
    }
}
