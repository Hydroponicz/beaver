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
    private static readonly CVar<float> BushBreakDeg = new CVar<float>("tree.bush_break", 50f, "A shrub is flattened when a vehicle bends it this far (deg)").WithRange(5f, 89f);
    private static readonly CVar<float> ContactHeight = new CVar<float>("tree.push_height", 0.45f, "Lowest height (m) a vehicle presses on a trunk; lower = bends (and snaps) sooner").WithRange(0.05f, 3f);
    private static readonly CVar<float> Resist = new CVar<float>("tree.push_resist", 6000f, "Force (N) a 5 cm-radius young tree bent 1 rad pushes back on a vehicle; scales with radius³").WithRange(0f, 1000000f);
    private static readonly CVar<float> PlayerBendDeg = new CVar<float>("tree.push_player", 25f, "Most a player on foot bends a sapling (deg)").WithRange(0f, 80f);
    private static readonly CVar<float> LogSnapSpeed = new CVar<float>("tree.push_log_speed", 1.0f, "A log moving at least this fast (m/s) snaps young trees and shrubs it sweeps through").WithRange(0.05f, 50f);
    private static readonly CVar<int> MaxPerFrame = new CVar<int>("tree.push_per_frame", 4, "Most trees pushed over per physics frame (each falling sapling is a new physics body)").WithRange(1, 100);
    private static readonly CVar<float> BumpDeg = new CVar<float>("tree.bump_deg", 1.0f, "How far a canopy tree sways when a vehicle drives into it (deg per m/s, for a 50 cm trunk; thinner sways more)").WithRange(0f, 20f);
    private static readonly CVar<float> BumpMaxDeg = new CVar<float>("tree.bump_max_deg", 12f, "Most a canopy tree sways from a vehicle hit (deg)").WithRange(0f, 45f);
    private static readonly CVar<float> BumpLeavesSpeed = new CVar<float>("tree.bump_leaves_speed", 2f, "Vehicle speed (m/s) from which hitting a tree shakes leaves loose").WithRange(0f, 50f);
    private static readonly CVar<float> BumpShake = new CVar<float>("tree.bump_shake", 1f, "Camera shake for the driver when hitting a tree").WithRange(0f, 5f);

    private const float PlayerRadius = 0.35f;

    private readonly List<TreeView> _brush = new();
    private readonly List<TreeView> _canopy = new();
    private readonly List<(TreeView View, Vector3 Dir, PhysicsBody3D? By, int PlayerId)> _crush = new();
    private readonly Dictionary<ulong, double> _bumped = new();
    /// <summary>Shrubs a vehicle has grazed: damage 0..1 (1 = gives way), last push direction, seconds since last pressed.</summary>
    private readonly Dictionary<TreeView, (float Amount, Vector3 Dir, float Since)> _damage = new();
    private readonly HashSet<TreeView> _pressed = new();
    private static readonly CVar<float> BushDamage = new CVar<float>("tree.bush_damage", 1.2f, "How fast grazing a shrub wears it down (per second, at the break bend); at 1 it gives way").WithRange(0f, 100f);
    private static readonly CVar<float> BushRecoverDelay = new CVar<float>("tree.bush_recover_delay", 1.5f, "Seconds after the last graze before a shrub starts recovering").WithRange(0f, 60f);
    private static readonly CVar<float> BushRecover = new CVar<float>("tree.bush_recover", 0.25f, "Damage a shrub heals per second (1 = full)").WithRange(0f, 100f);
    private static readonly CVar<float> BushDroopDeg = new CVar<float>("tree.bush_droop", 30f, "How far a fully worn-down shrub stays bent while it recovers (deg)").WithRange(0f, 80f);
    private static int _crushedTotal;
    private static BrushPusher? _instance;
    public override void _EnterTree() => _instance = this;
    public override void _ExitTree() { if (_instance == this) _instance = null; }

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
        _pressed.Clear();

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

        RecoverBushes((float)delta);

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
            if (view.IsBush) _pressed.Add(view);

            // It pushes back a little (a thicket slows you down; a lone sapling hardly at all).
            float stiffness = Resist.Value * Mathf.Pow(r / 0.05f, 3f) * (view.IsBush ? 0.5f : 1f);
            Vector3 contact = b + Vector3.Up * hc;
            s.ApplyForce(-worldDir * stiffness * angle, contact - s.GlobalPosition);

            float limit = Mathf.DegToRad(view.IsBush ? BushBreakDeg.Value : BreakDeg.Value);
            if (angle >= limit) { _crush.Add((view, worldDir, s, playerId)); continue; }
            if (!view.IsBush) continue;

            // Grazed, not run over: it takes damage (more the deeper it's bent and the faster you go) and gives
            // way only once that adds up. Left alone, it droops a bit and then recovers.
            float depth = angle / limit;
            float speed = Flat(s.LinearVelocity).Length();
            var d = _damage.GetValueOrDefault(view);
            d.Amount += depth * depth * BushDamage.Value * (0.5f + speed / 3f) * (float)GetPhysicsProcessDeltaTime();
            d.Dir = worldDir;
            d.Since = 0f;
            _damage[view] = d;
            if (d.Amount >= 1f) _crush.Add((view, worldDir, s, playerId));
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
            // Thick trees barely notice; a skinny one shakes hard. Full speed into a mid-size pine: ~6°.
            Vector3 dir = Flat(s.LinearVelocity).Normalized();
            float size = Mathf.Clamp(0.25f / Mathf.Max(0.05f, view.BaseRadius), 0.3f, 3f);
            float deg = Mathf.Min(BumpMaxDeg.Value, speed * BumpDeg.Value * size);
            view.WobbleDegrees(dir, deg);
            Vector3 contact = b + Vector3.Up * 1f;
            Fx.FxManager.Instance?.Thud(contact, Mathf.Clamp(speed / 6f, 0.1f, 1f));
            // Leaves shaken loose from the crown, drifting down; more the harder you hit.
            if (speed >= BumpLeavesSpeed.Value && Fx.FxManager.Instance is { } fx)
            {
                float hard = Mathf.Clamp((speed - BumpLeavesSpeed.Value) / 5f, 0f, 1f);
                Vector3 crown = b + Vector3.Up * view.TrunkHeight * 0.7f + dir * 0.5f;
                float spread = Mathf.Max(0.8f, view.TrunkHeight * 0.12f);
                fx.Leaves(crown, spread, view.CrownColor, 0.12f + 0.15f * hard, 0.35f + 0.65f * hard);
                if (hard > 0.5f) fx.Leaves(crown + Vector3.Up * spread, spread, view.CrownColor, 0.2f, 0.5f);
            }
            if (s.Driven && PlayerController.Local?.Vehicle == s)
            {
                Beaver.Player.CameraRig.Current?.AddTrauma(Mathf.Clamp(speed / 7f, 0.05f, 0.6f) * BumpShake.Value);
                Beaver.Input.Rumble.Play(0.3f, Mathf.Clamp(speed / 7f, 0.1f, 1f), 0.35f);
            }
            Log.Debug($"{s.Name} bumped {view.Name} at {speed:0.0} m/s: sways {deg:0.0}°");
        }
        if (_bumped.Count > 256)
        {
            var stale = new List<ulong>();
            foreach (var (k, t) in _bumped) if (now - t > 2.0) stale.Add(k);
            foreach (var k in stale) _bumped.Remove(k);
        }
    }

    /// <summary>Grazed shrubs: droop while damaged, then heal back upright.</summary>
    private void RecoverBushes(float dt)
    {
        if (_damage.Count == 0) return;
        List<TreeView>? done = null;
        foreach (var view in new List<TreeView>(_damage.Keys))
        {
            var d = _damage[view];
            if (!IsInstanceValid(view) || !view.Standing) { (done ??= new()).Add(view); continue; }
            if (_pressed.Contains(view)) continue;
            d.Since += dt;
            if (d.Since >= BushRecoverDelay.Value) d.Amount -= BushRecover.Value * dt;
            if (d.Amount <= 0f) { (done ??= new()).Add(view); continue; } // the spring brings it the last bit upright
            _damage[view] = d;
            view.Push(d.Dir, Mathf.DegToRad(BushDroopDeg.Value) * Mathf.Clamp(d.Amount, 0f, 1f));
        }
        if (done != null) foreach (var v in done) _damage.Remove(v);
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

    [ConCommand("tree.bushes", "Shrubs a vehicle has grazed: damage (1 = gives way), and whether they're recovering")]
    private static string Bushes()
    {
        if (_instance == null || _instance._damage.Count == 0) return "No damaged shrubs.";
        var sb = new System.Text.StringBuilder($"{_instance._damage.Count} damaged shrubs:");
        foreach (var (view, d) in _instance._damage)
            if (IsInstanceValid(view))
                sb.Append($"\n  {view.Name} at ({view.GlobalPosition.X:0.0}, {view.GlobalPosition.Z:0.0}): damage {d.Amount:0.00}, {(d.Since >= BushRecoverDelay.Value ? "recovering" : $"pressed {d.Since:0.0} s ago")}, bent {Mathf.RadToDeg(view.SwayAngle):0}°");
        return sb.ToString();
    }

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
