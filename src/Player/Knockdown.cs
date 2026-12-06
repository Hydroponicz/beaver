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
    private static readonly CVar<float> HitSpeed = new CVar<float>("player.knock_speed", 2.5f, "A log moving toward you faster than this (m/s) knocks you down").WithRange(0.1f, 50f);
    private static readonly CVar<float> MinMass = new CVar<float>("player.knock_min_mass", 60f, "Lighter logs than this (kg) never knock you down").WithRange(0f, 10000f);
    private static readonly CVar<bool> FallingTrees = new("player.knock_felling", true, "A falling tree landing on you knocks you down too");
    private static readonly CVar<float> FootingSpeed = new CVar<float>("player.footing_speed", 2.0f, "Standing on a log sliding faster than this (m/s) throws you off").WithRange(0.1f, 50f);
    private static readonly CVar<float> DownTime = new CVar<float>("player.down_time", 1.4f, "Seconds on the ground after a light hit (heavier hits add up to +1 s)").WithRange(0.1f, 10f);
    private static readonly CVar<float> Knockback = new CVar<float>("player.knockback", 4.5f, "How hard you're thrown (m/s)").WithRange(0f, 30f);
    private static readonly CVar<float> Grace = new CVar<float>("player.knock_grace", 1.0f, "Can't be knocked down again for this long after getting up (s)").WithRange(0f, 10f);

    private const float GetUpTime = 0.45f;

    private PlayerController _player = null!;
    private Area3D _sensor = null!;
    private MeshInstance3D _body = null!;
    private Vector3 _bodyRestPosition;
    private double _downLeft, _graceLeft, _getUpLeft;
    private Vector3 _fallDir = Vector3.Forward; // world, horizontal: the way you fall
    private float _tilt; // 0 upright .. 1 flat

    /// <summary>On the ground (or getting up): no moving, chopping or dragging.</summary>
    public bool IsDown => _downLeft > 0 || _getUpLeft > 0;
    public int Count { get; private set; }

    public void Init(PlayerController player, MeshInstance3D body, float radius, float height)
    {
        _player = player;
        _body = body;
        _bodyRestPosition = body.Position;
        // A slightly fatter capsule than the collider, so contact is seen before the solver pushes the log away.
        _sensor = new Area3D { Name = "HitSensor", CollisionLayer = 0, CollisionMask = Layers.Trees, Monitoring = true, Monitorable = false };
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
        else if (Enabled.Value && !_player.Noclip) CheckHits();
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
        _body.Basis = new Basis(axis, -t * Mathf.Pi * 0.47f);
        _body.Position = _bodyRestPosition + localDir * (t * _bodyRestPosition.Y * 0.95f) + Vector3.Down * (t * lie);
        _player.Rig.HeightOffset = -t * 1.05f;
    }

    private void CheckHits()
    {
        Vector3 chest = _player.Chest;
        foreach (var node in _sensor.GetOverlappingBodies())
        {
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

            var flat = v with { Y = 0 };
            if (approach > HitSpeed.Value)
            {
                var push = toYou with { Y = 0 };
                KnockDown(push.LengthSquared() > 1e-4f ? push.Normalized() : flat.Normalized(), approach, log.Joint != null ? "falling tree" : "rolling log");
                return;
            }
            if (_player.IsStandingOn(log) && flat.Length() > FootingSpeed.Value)
            {
                // The log slides out from under you: you fall the other way.
                KnockDown(-flat.Normalized(), flat.Length(), "lost your footing");
                return;
            }
        }
    }

    /// <summary>Knock the player over toward <paramref name="direction"/> (horizontal). Strength ≈ impact speed (m/s).</summary>
    public void KnockDown(Vector3 direction, float strength, string cause)
    {
        if (IsDown) return;
        _fallDir = direction.LengthSquared() > 1e-4f ? direction.Normalized() : -_player.GlobalBasis.Z;
        float heavy = Mathf.Clamp((strength - HitSpeed.Value) / 6f, 0f, 1f);
        _downLeft = DownTime.Value + heavy;
        Count++;

        _player.Dragger.Release("knocked down");
        _player.Velocity = _fallDir * Knockback.Value * (0.6f + 0.4f * heavy) + Vector3.Up * 2.2f;

        _player.Rig.AddTrauma(0.45f + 0.35f * heavy);
        Rumble.Play(0.6f, 0.9f, 0.35f);
        FxManager.Instance?.Play(SynthSounds.Thud, _player.GlobalPosition, -2f, 0.8f);
        Hud.Instance?.Flash("Knocked down!", new Color("F0604D"), 1.2f);
        Log.Debug($"Knocked down ({cause}, {strength:0.0} m/s) for {_downLeft:0.0} s");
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
        return $"Rolling {best.Name} ({best.Mass:0} kg) at you at {speed:0.0} m/s from {distance:0.0} m";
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
