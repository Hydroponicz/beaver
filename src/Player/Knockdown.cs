using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Input;
using Beaver.Trees;
using Beaver.UI;
using Godot;

namespace Beaver.Player;

/// <summary>
/// Logs that tumble into you knock you over: you're thrown back, fall flat, lose the rope and can't
/// act for a moment, then get up. Only the log's own speed toward you counts, so walking into a log
/// that lies still never triggers it. Standing on a log that slides away also costs you your footing.
/// No damage, just lost time. Presentation-side like the rest of player physics (host-authoritative
/// in co-op).
/// </summary>
public partial class Knockdown : Node
{
    private static readonly CVar<bool> Enabled = new("player.knockdown", true, "Moving logs knock you over");
    /// <summary>player.knock_speed with skills (Sure Footing).</summary>
    private static float HitSpeedNow => HitSpeed.Value * (Game.Instance == null ? 1f : (float)Beaver.Sim.SkillDb.Mult(Game.Instance.Sim.State, "knock_speed"));
    private static readonly CVar<float> VehicleSpeed = new CVar<float>("player.knock_vehicle_speed", 2.5f, "A vehicle driving into you faster than this (m/s) knocks you down").WithRange(0.1f, 50f);
    private static readonly CVar<float> HitSpeed = new CVar<float>("player.knock_speed", 4.0f, "A log of player.knock_ref_mass moving toward you faster than this (m/s) knocks you down. Heavier logs need less speed").WithRange(0.1f, 50f);
    private static readonly CVar<float> RefMass = new CVar<float>("player.knock_ref_mass", 400f, "Hit severity = speed × sqrt(mass / this). A 4× heavier log hits as hard at half the speed").WithRange(1f, 100000f);
    private static readonly CVar<float> MaxWeight = new CVar<float>("player.knock_max_weight", 1.6f, "Cap on how much a heavy log's mass multiplies its hit (1.6 = a 1 t+ log knocks you down at 4.0/1.6 = 2.5 m/s)").WithRange(1f, 10f);
    private static readonly CVar<bool> RopeSafe = new("player.knock_rope_safe", true, "Logs on your ropes never knock you down");
    private static readonly CVar<float> RopeGrace = new CVar<float>("player.knock_rope_grace", 1.5f, "...nor for this long after you let go of it (s)").WithRange(0f, 10f);
    private static readonly CVar<float> MinMass = new CVar<float>("player.knock_min_mass", 60f, "Lighter logs than this (kg) never knock you down").WithRange(0f, 10000f);
    private static readonly CVar<bool> FallingTrees = new("player.knock_felling", true, "A falling tree landing on you knocks you down too");
    private static readonly CVar<float> FootingSpeed = new CVar<float>("player.footing_speed", 3.0f, "Standing on a log sliding faster than this (m/s) throws you off").WithRange(0.1f, 50f);
    private static readonly CVar<float> DownTime = new CVar<float>("player.down_time", 2.0f, "Seconds on the ground after a light hit (harder hits add up to +1 s)").WithRange(0.1f, 20f);
    private static readonly CVar<float> Knockback = new CVar<float>("player.knockback", 7f, "How hard a light hit throws you (m/s); hard hits add up to +5").WithRange(0f, 40f);
    private static readonly CVar<float> KnockLift = new CVar<float>("player.knock_lift", 3.5f, "Upward launch of a light hit (m/s); hard hits add up to +2.5").WithRange(0f, 30f);
    private static readonly CVar<float> KnockSpin = new CVar<float>("player.knock_spin", 1.3f, "Tumbles per second while flying after a hit (0 = no tumble)").WithRange(0f, 10f);
    private static readonly CVar<float> Grace = new CVar<float>("player.knock_grace", 2.0f, "Can't be knocked down again for this long after getting up (s)").WithRange(0f, 10f);

    private const float GetUpTime = 0.45f;

    private PlayerController _player = null!;
    private Area3D _sensor = null!;
    private MeshInstance3D _body = null!;
    private Vector3 _bodyRestPosition;
    private double _downLeft, _graceLeft, _getUpLeft;
    private Vector3 _fallDir = Vector3.Forward; // world, horizontal: the way you fall
    private float _tilt; // 0 upright .. 1 flat
    private float _spin, _spinRate, _airTime; // tumble while thrown (radians about the fall axis)

    /// <summary>On the ground (or getting up): no moving, chopping or dragging.</summary>
    public bool IsDown => _downLeft > 0 || _getUpLeft > 0;
    public int Count { get; private set; }

    public void Init(PlayerController player, MeshInstance3D body, float radius, float height)
    {
        _player = player;
        _body = body;
        _bodyRestPosition = body.Position;
        // A slightly fatter capsule than the collider, so contact is seen before the solver pushes the log away.
        _sensor = new Area3D { Name = "HitSensor", CollisionLayer = 0, CollisionMask = Layers.Trees | Layers.Vehicles, Monitoring = true, Monitorable = false };
        _sensor.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = radius + 0.2f, Height = height + 0.2f }, Position = new Vector3(0, height * 0.5f, 0) });
        player.AddChild(_sensor);
    }

    public override void _PhysicsProcess(double delta)
    {
        using var _ = Profiler.Measure("Player.Knockdown");
        if (_downLeft > 0)
        {
            _downLeft -= delta;
            if (_downLeft <= 0) _getUpLeft = GetUpTime;
        }
        else if (_getUpLeft > 0)
        {
            _getUpLeft -= delta;
            if (_getUpLeft <= 0) _graceLeft = Grace.Value;
        }
        else if (_graceLeft > 0) _graceLeft -= delta;
        else if (Enabled.Value && !_player.Noclip && !_player.InVehicle) CheckHits();
    }

    public override void _Process(double delta)
    {
        // Fall over fast, get up a bit slower.
        float target = _downLeft > 0 ? 1f : 0f;
        _tilt = Mathf.MoveToward(_tilt, target, (float)delta * (target > _tilt ? 6f : 1f / GetUpTime));
        float t = Mathf.SmoothStep(0f, 1f, _tilt);
        // Tip the body over its feet, away from the hit, so it lies on the ground.
        var localDir = (_player.GlobalBasis.Inverse() * _fallDir) with { Y = 0 };
        localDir = localDir.LengthSquared() < 1e-4f ? Vector3.Forward : localDir.Normalized();
        var axis = Vector3.Up.Cross(localDir).Normalized();
        float lie = _bodyRestPosition.Y - 0.33f; // capsule center drops to about its radius
        // Tumble while airborne after a hit, then roll on to the nearest whole turn when you land.
        float dt = (float)delta;
        bool flying = _downLeft > 0 && !_player.IsOnFloor() && _airTime < 1.5f;
        _airTime = _downLeft > 0 && !_player.IsOnFloor() ? _airTime + dt : 0f;
        if (flying) _spin += _spinRate * dt;
        else if (_spin != 0f)
        {
            float rest = Mathf.Ceil(_spin / Mathf.Tau - 0.25f) * Mathf.Tau;
            _spin = Mathf.MoveToward(_spin, rest, dt * Mathf.Max(_spinRate, 8f));
            if (Mathf.IsEqualApprox(_spin, rest)) _spin = 0f;
        }
        _body.Basis = new Basis(axis, -(t * Mathf.Pi * 0.47f + _spin));
        _body.Position = _bodyRestPosition + localDir * (t * _bodyRestPosition.Y * 0.95f) + Vector3.Down * (t * lie);
        _player.Rig.HeightOffset = -t * 1.05f;
    }

    private void CheckHits()
    {
        Vector3 chest = _player.Chest;
        foreach (var node in _sensor.GetOverlappingBodies())
        {
            if (node is Beaver.Vehicles.Skidder vehicle)
            {
                // Don't stand in front of a moving skidder.
                Vector3 toMe = (chest - vehicle.GlobalPosition) with { Y = 0 };
                float closing = toMe.LengthSquared() < 1e-4f ? 0f : vehicle.LinearVelocity.Dot(toMe.Normalized());
                if (closing > VehicleSpeed.Value) { KnockDown(toMe.Normalized(), closing * 1.5f, "run over"); return; }
                continue;
            }
            if (node is not TreePiece log || log.Mass < MinMass.Value) continue;
            if (log.Joint != null && !FallingTrees.Value) continue;

            // Velocity of the log at the point nearest to you, and how much of it points at you.
            var (a, b) = log.AxisWorld();
            Vector3 onAxis = ClosestOnSegment(a, b, chest);
            Vector3 com = log.ToGlobal(log.CenterOfMass);
            Vector3 v = log.LinearVelocity + log.AngularVelocity.Cross(onAxis - com);
            Vector3 toYou = chest - onAxis;
            if (toYou.LengthSquared() < 1e-4f) continue;
            float approach = v.Dot(toYou.Normalized());
            // Heavier logs hit harder: compare momentum, not just speed.
            float weight = Mathf.Clamp(Mathf.Sqrt(log.Mass / RefMass.Value), 0.5f, MaxWeight.Value);
            // The log on your own rope follows you around: it has to come in a lot faster to count.
            // The log you're hauling (or just let go of) is yours to manage: it never knocks you down.
            if (RopeSafe.Value && _player.Dragger.HeldWithin(log, RopeGrace.Value)) continue;
            float need = HitSpeedNow;

            var flat = v with { Y = 0 };
            if (approach * weight > need)
            {
                var push = toYou with { Y = 0 };
                KnockDown(push.LengthSquared() > 1e-4f ? push.Normalized() : flat.Normalized(), approach * weight, log.Joint != null ? "falling tree" : "rolling log");
                return;
            }
            if (_player.IsStandingOn(log) && flat.Length() > FootingSpeed.Value)
            {
                // The log slides out from under you: you fall the other way.
                KnockDown(-flat.Normalized(), FootingSpeed.Value, "lost your footing"); // a stumble, not a hit
                return;
            }
        }
    }

    /// <summary>Knock the player over toward <paramref name="direction"/> (horizontal). Strength = hit severity (≈ m/s for a log of player.knock_ref_mass).</summary>
    public void KnockDown(Vector3 direction, float strength, string cause)
    {
        if (IsDown) return;
        _fallDir = direction.LengthSquared() > 1e-4f ? direction.Normalized() : -_player.GlobalBasis.Z;
        float heavy = Mathf.Clamp((strength - HitSpeedNow) / 6f, 0f, 1f);
        _downLeft = DownTime.Value + 1f * heavy;
        _spin = 0f;
        _airTime = 0f;
        _spinRate = KnockSpin.Value * Mathf.Tau * (0.6f + 0.4f * heavy);
        Count++;

        _player.Dragger.Release("knocked down");
        _player.Velocity = _fallDir * (Knockback.Value + 5f * heavy) + Vector3.Up * (KnockLift.Value + 2.5f * heavy);

        _player.Rig.AddTrauma(0.45f + 0.35f * heavy);
        Rumble.Play(0.6f, 0.9f, 0.35f);
        FxManager.Instance?.Play(SynthSounds.Thud, _player.GlobalPosition, -2f, 0.8f);
        Hud.Instance?.Callout("Knocked down!", new Color("F0604D"), 1.2f);
        Log.Debug($"Knocked down ({cause}, severity {strength:0.0}) for {_downLeft:0.0} s");
    }

    private static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a;
        float len2 = ab.LengthSquared();
        return len2 < 1e-6f ? a : a + ab * Mathf.Clamp((p - a).Dot(ab) / len2, 0f, 1f);
    }

    [ConCommand("player.knockdown_test", "Knock yourself over (test): player.knockdown_test [impact speed]")]
    private static string Test(float speed = 4f)
    {
        var p = PlayerController.Local;
        if (p == null) return "No player.";
        p.Knockdown.KnockDown(-p.GlobalBasis.Z, speed, "console");
        return $"Down for {p.Knockdown._downLeft:0.0} s.";
    }

    [ConCommand("player.knock_throw", "Test: roll the nearest log at you (or 'under': slide it out from under you). player.knock_throw [speed m/s] [distance m] [roll|under]")]
    private static string Throw(float speed = 4f, float distance = 3f, string mode = "roll")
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
        // Lay it crosswise in front of you, axis centred on your line, rolling toward you.
        var fwd = (p.Rig.YawBasis * Vector3.Forward).Normalized(); // where the camera looks
        var side = fwd.Cross(Vector3.Up).Normalized();
        float mid = (best.Span.Start + best.Span.End) * 0.5f * best.BandHeight;
        var centre = p.GlobalPosition + fwd * distance + Vector3.Up * (best.Radius + 0.15f);
        var basis = new Basis(side.Cross(-fwd), side, -fwd).Orthonormalized();
        best.GlobalTransform = new Transform3D(basis, centre - basis.Y * mid);
        best.LinearVelocity = -fwd * speed;
        best.AngularVelocity = side * (speed / Mathf.Max(best.Radius, 0.05f));
        best.Sleeping = false;
        if (mode == "under")
        {
            // Lengthwise under your feet, sliding along its axis.
            basis = new Basis(side.Cross(fwd), fwd, side).Orthonormalized();
            centre = p.GlobalPosition + Vector3.Up * (best.Radius + 0.05f);
            best.GlobalTransform = new Transform3D(basis, centre - basis.Y * mid);
            best.LinearVelocity = fwd * speed;
            best.AngularVelocity = Vector3.Zero;
            p.GlobalPosition += Vector3.Up * (best.Radius * 2f + 0.15f);
            p.Velocity = Vector3.Zero;
            return $"Sliding {best.Name} out from under you at {speed:0.0} m/s";
        }
        return $"Rolling {best.Name} ({best.Mass:0} kg, spin damping {best.AngularDamp:0.00}) at you at {speed:0.0} m/s from {distance:0.0} m";
    }

    [ConCommand("player.knockdown_status", "Knockdown state")]
    private static string Status()
    {
        var k = PlayerController.Local?.Knockdown;
        if (k == null) return "No player.";
        var near = string.Join(", ", System.Linq.Enumerable.Select(k._sensor.GetOverlappingBodies(), b => b.Name.ToString()));
        return $"touching [{near}]{(System.Linq.Enumerable.Any(k._sensor.GetOverlappingBodies(), b => k._player.IsStandingOn(b)) ? " (standing on it)" : "")}, {(k.IsDown ? $"DOWN ({k._downLeft:0.0} s + get up)" : k._graceLeft > 0 ? "grace" : "up")}, knocked down {k.Count}×";
    }
}
