using System;
using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>
/// Drag lying logs with ropes (Interact). A rope is tied wherever you pressed Interact on the
/// log and runs to your hand. It only pulls when taut (it can't push), so the log trails behind
/// you, swings round to follow and can still roll; tied near an end it drags nose-first, tied in
/// the middle it drags broadside. The rope's angle from your hand lifts the tied end a little.
/// With the Extra Ropes upgrade you can tie several logs; by default they share your one pull,
/// so it's for hauling several lighter logs, not several giants. Heavier loads slow you down.
/// Presentation-side physics (host-authoritative in co-op); selling goes through SellLogCommand.
/// </summary>
public partial class LogDragger : Node
{
    private static readonly CVar<float> Reach = new CVar<float>("drag.reach", 2.6f, "How far you can tie a rope to a log from (m)").WithRange(0.5f, 10f);
    private static readonly CVar<float> RopeLength = new CVar<float>("drag.rope", 2.0f, "Rope length (m). Grabbing from farther away uses that distance").WithRange(0.3f, 10f);
    private static readonly CVar<float> HandHeight = new CVar<float>("drag.hand_height", 1.0f, "Height of the hand holding the rope (m). Higher lifts the tied end more").WithRange(0f, 2f);
    private static readonly CVar<float> Stiffness = new CVar<float>("drag.stiffness", 6000f, "Rope stretchiness: pull (N) per m of stretch").WithRange(0f, 100000f);
    private static readonly CVar<float> Damping = new CVar<float>("drag.damping", 450f, "Rope damping (N per m/s)").WithRange(0f, 20000f);
    private static readonly CVar<float> MaxForce = new CVar<float>("drag.max_force", 9000f, "Strongest pull (N). Upgrades raise this", CVarFlags.Cheat).WithRange(0f, 1000000f);
    private static readonly CVar<float> Break = new CVar<float>("drag.break", 2.4f, "Rope snaps when stretched this far past its length (m). You can't walk it that far yourself (leash); only a log yanked away does it").WithRange(0.1f, 20f);
    private static readonly CVar<float> HeavyMass = new CVar<float>("drag.heavy", 1500f, "Load (kg) at which you are slowest, at base pull (Stronger Rope multiplies it). About the 'too heavy' line").WithRange(1f, 100000f);
    private static readonly CVar<float> Slowest = new CVar<float>("drag.slowest", 0.25f, "Walk speed multiplier at the heaviest load").WithRange(0.05f, 1f);
    private static readonly CVar<float> SlowCurve = new CVar<float>("drag.slow_curve", 0.6f, "Shape of the slowdown: below 1 = even medium logs slow you a lot, 1 = linear, above 1 = only heavy ones do").WithRange(0.2f, 3f);
    private static readonly CVar<float> LightSpeed = new CVar<float>("drag.light_speed", 0.8f, "Loads that leave you at least this speed count as Light: you can still sprint with them").WithRange(0.3f, 0.99f);
    private static readonly CVar<float> Leash = new CVar<float>("drag.leash", 1f, "1 = you can't walk away from logs that won't follow (stops where your pull maxes out); 0 = off").WithRange(0f, 1f);
    private static readonly CVar<float> StuckTime = new CVar<float>("drag.stuck_time", 1.2f, "Seconds the load must refuse to move at full pull before 'too heavy' shows").WithRange(0.1f, 10f);
    private static readonly CVar<float> SkidFriction = new CVar<float>("drag.skid_friction", 0.45f, "Friction of a log while dragged (lying logs: 0.9). Applies from the next grab").WithRange(0f, 2f);
    private static readonly CVar<float> CapacityMargin = new CVar<float>("drag.capacity_margin", 1.35f, "Pull must beat ground friction by this factor to drag at a useful pace. Sets the 'too heavy' line on the timber card").WithRange(1f, 3f);
    private static readonly CVar<float> RopeThickness = new CVar<float>("drag.rope_thickness", 0.035f, "Rope radius (visual, m)").WithRange(0.005f, 0.2f);
    private static readonly CVar<bool> SharedPull = new("drag.shared_pull", true, "With several ropes, they share your one pull (1) or each pulls at full strength (0)");
    private static readonly CVar<int> ExtraRopes = new CVar<int>("drag.extra_ropes", 0, "Extra ropes on top of the upgrade (testing)", CVarFlags.Cheat).WithRange(0, 20);

    /// <summary>One rope from your hand to a log.</summary>
    private sealed class Rope
    {
        public TreePiece Log = null!;
        public Vector3 GrabLocal;   // where it's tied, in the log's frame
        public float Length;
        public PhysicsMaterial? SavedMaterial;
    }

    private PlayerController _player = null!;
    private MeshInstance3D _rope = null!;
    private ImmediateMesh _ropeMesh = null!;
    private readonly List<Rope> _ropes = new();
    private readonly Dictionary<TreePiece, ulong> _releasedAtMs = new();
    private Vector3 _grabLocal;
    private float _stuckTimer;
    private float _pullFraction; // strain on your arms / your strength, last physics frame

    /// <summary>The log under the crosshair within reach (free or already roped), or null.</summary>
    public TreePiece? Candidate { get; private set; }
    /// <summary>The log you tied most recently (the timber card follows it).</summary>
    public TreePiece? Dragged => _ropes.Count > 0 ? _ropes[^1].Log : null;
    public bool IsDragging => _ropes.Count > 0;
    public int RopeCount => _ropes.Count;
    public bool IsRoped(TreePiece log) => _ropes.Any(r => r.Log == log);
    /// <summary>True while this log is on a rope, or was let go of less than <paramref name="seconds"/> ago.</summary>
    public bool HeldWithin(TreePiece log, double seconds) =>
        IsRoped(log) || (_releasedAtMs.TryGetValue(log, out var t) && (Time.GetTicksMsec() - t) / 1000.0 < seconds);
    /// <summary>Total mass on your ropes.</summary>
    public double TotalMass => _ropes.Sum(r => (double)r.Log.Mass);
    /// <summary>Nothing budges even at full pull (too heavy for here, or snagged).</summary>
    public bool Stuck => IsDragging && _stuckTimer >= StuckTime.Value;

    // ---- strength and weight classes (shared with the timber card and the shop)
    private static double Stat(string id) => Game.Instance == null ? 1 : Beaver.Sim.UpgradeDb.Stat(Game.Instance.Sim.State, id);
    /// <summary>Rope upgrade multiplier: a stronger rope pulls harder, is as much stiffer (same stretch at full pull) and makes heavy logs feel lighter.</summary>
    public static float PullMult => (float)Stat("rope_pull");
    /// <summary>How many ropes you own (Extra Ropes upgrade).</summary>
    public static int MaxRopes => Math.Max(1, (int)Math.Round(Stat("rope_count")) + ExtraRopes.Value
        + (Game.Instance == null ? 0 : (int)Math.Round(Beaver.Sim.SkillDb.Add(Game.Instance.Sim.State, "rope_count"))));
    private static float PullNow => MaxForce.Value * PullMult;
    private static float StiffnessNow => Stiffness.Value * PullMult;
    private static float HeavyNow => HeavyMass.Value * PullMult * Skill("drag_heavy");
    private static float Skill(string stat) => Game.Instance == null ? 1f : (float)Beaver.Sim.SkillDb.Mult(Game.Instance.Sim.State, stat);
    /// <summary>Up to this mass a load barely slows you (speed stays above drag.light_speed) and you can still sprint.</summary>
    public static double LightMass
    {
        get
        {
            float slowest = Mathf.Min(Slowest.Value, LightSpeed.Value - 0.01f);
            return HeavyNow * Math.Pow((1 - LightSpeed.Value) / (1 - slowest), 1.0 / SlowCurve.Value) * Skill("drag_light");
        }
    }
    /// <summary>Heaviest load you can drag over flat ground at a useful pace (measured: logs start to slide at ~0.45 × weight of pull). Shared by all ropes.</summary>
    public static double Capacity => PullNow / (9.81 * Math.Max(0.05, SkidFriction.Value) * CapacityMargin.Value);
    public static Beaver.Sim.Trees.WeightClass ClassOf(double mass) => Beaver.Sim.Trees.LogInfo.Classify(mass, LightMass, Capacity);
    /// <summary>Walking speed multiplier while dragging this (total) mass.</summary>
    public static float SpeedFor(double mass) =>
        Mathf.Lerp(1f, Slowest.Value, Mathf.Pow(Mathf.Clamp((float)(mass / HeavyNow), 0f, 1f), SlowCurve.Value));
    /// <summary>How much of the sprint bonus you keep with this load: all of it up to Light, none from twice that.</summary>
    public static float SprintFor(double mass) =>
        mass <= 0 ? 1f : 1f - Mathf.Clamp((float)((mass - LightMass) / Math.Max(1, LightMass)), 0f, 1f);
    /// <summary>Stretch (m past the rope length) at which one rope alone pulls at full strength.</summary>
    private float FullPullStretch => Mathf.Min(PullNow / Mathf.Max(1f, StiffnessNow), Break.Value * 0.75f);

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
        if (IsRoped(piece)) Untie(piece, "log removed");
        _releasedAtMs.Remove(piece);
        if (piece == Candidate) Candidate = null;
    }

    /// <summary>The hand holding the ropes (right side of the body, about waist height).</summary>
    private Vector3 Hand => _player.GlobalPosition + _player.GlobalBasis * new Vector3(0.32f, HandHeight.Value, -0.1f);

    public override void _Process(double delta)
    {
        // A woodcutter started hauling a log you had roped: it's theirs now.
        foreach (var r in _ropes.ToList())
            if (IsInstanceValid(r.Log) && r.Log.Freeze) Untie(r.Log, "a woodcutter took it");
        bool blocked = Game.Instance.GameplayInputBlocked || _player.Knockdown.IsDown || _player.InVehicle;
        // At the tool shed (empty-handed), Interact opens the shop instead.
        bool atShed = !IsDragging && Beaver.World.ToolShed.Instance?.PlayerInRange == true;
        Candidate = blocked || _player.Noclip || atShed ? null : FindCandidate(out _grabLocal);
        // Our own press edge (not IsActionJustPressed), so a press made later in the frame isn't missed.
        bool interactDown = Godot.Input.IsActionPressed(Actions.Interact);
        bool interactPressed = interactDown && !_interactWasDown;
        _interactWasDown = interactDown;
        if (!blocked)
        {
            if (interactPressed)
            {
                if (Candidate != null && IsRoped(Candidate)) Untie(Candidate, "untied");           // aim at a roped log: untie just that one
                else if (Candidate != null && _ropes.Count < MaxRopes) Grab(Candidate, _grabLocal); // a free log and a spare rope: tie it
                else if (IsDragging) _releaseHold = 0f;                                             // otherwise start holding to let go of everything
            }
            // Letting go of everything needs a held press, so a stray tap never drops your load.
            if (_releaseHold >= 0f)
            {
                if (!IsDragging || !Godot.Input.IsActionPressed(Actions.Interact)) _releaseHold = -1f;
                else if ((_releaseHold += (float)delta) >= ReleaseHold.Value) { _releaseHold = -1f; Release(); }
            }
        }
        else _releaseHold = -1f;
        if (IsDragging) DrawRope();
        UpdateCameraFraming();
    }

    private static readonly CVar<float> ReleaseHold =
        new CVar<float>("drag.release_hold", 0.5f, "Hold Interact this long (s) to let go of every rope (a tap on a roped log still unties just that one)").WithRange(0f, 3f);
    private float _releaseHold = -1f;
    private bool _interactWasDown;

    private static readonly CVar<float> FrameLength =
        new CVar<float>("cam.drag_frame_length", 5f, "Only this much of each roped log (m, from the end nearest you) is kept in view, so long trees don't pull the camera far back").WithRange(0.5f, 40f);

    /// <summary>Tell the camera which points to keep in view: the near part of every roped log (not all of a long tree).</summary>
    private void UpdateCameraFraming()
    {
        var points = _player.Rig.FramePoints;
        points.Clear();
        var me = _player.GlobalPosition;
        foreach (var rope in _ropes)
        {
            if (!IsInstanceValid(rope.Log)) continue;
            var (a, b) = rope.Log.AxisWorld();
            if (b.DistanceSquaredTo(me) < a.DistanceSquaredTo(me)) (a, b) = (b, a); // a = the end nearest you
            float length = a.DistanceTo(b);
            var far = length > FrameLength.Value ? a + (b - a) * (FrameLength.Value / length) : b;
            points.Add(a + Vector3.Up * 0.4f);
            points.Add(far + Vector3.Up * 0.4f);
            points.Add((a + far) * 0.5f + Vector3.Up * 0.4f);
        }
        if (points.Count > 0) points.Add(_player.GlobalPosition + Vector3.Up * 1.8f);
    }

    /// <summary>The button prompt for ropes right now ("" if none).</summary>
    public string PromptText()
    {
        string key = InputPrompts.For(Actions.Interact);
        int max = MaxRopes;
        string count = max > 1 ? $" ({_ropes.Count}/{max})" : "";
        if (Candidate != null && IsRoped(Candidate)) return $"[{key}] Untie{count}";
        if (Candidate != null && _ropes.Count < max) return IsDragging ? $"[{key}] Tie another rope{count}" : $"[{key}] Drag";
        if (IsDragging)
        {
            string what = _ropes.Count > 1 ? "let go of all" : "let go";
            if (_releaseHold < 0f) return $"Hold [{key}] to {what}{count}";
            int pct = Mathf.Clamp(Mathf.RoundToInt(_releaseHold / Mathf.Max(0.01f, ReleaseHold.Value) * 100f), 0, 100);
            return $"Hold [{key}] to {what}: {new string('|', pct / 10)}{new string('.', 10 - pct / 10)}";
        }
        return "";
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
        // Logs a woodcutter is hauling (kinematic) can't be roped.
        if (piece == null || piece.Joint != null || piece.Freeze || point.DistanceTo(_player.Chest) > Reach.Value) return null;
        if (Beaver.Vehicles.VehicleManager.Instance?.IsHooked(piece) == true) return null; // on a skidder's winch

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
        if (IsRoped(piece)) return;
        if (_ropes.Count >= MaxRopes) { Log.Debug("No spare rope"); return; }
        var rope = new Rope { Log = piece, GrabLocal = grabLocal, SavedMaterial = piece.PhysicsMaterialOverride };
        // A fresh log often lies with its butt against its own stump and hooks on it. Let it slide past.
        if (Beaver.Trees.TreeManager.Instance?.View(piece.TreeId) is { } stump) piece.AddCollisionExceptionWith(stump.Body);
        // A dragged log skids on its lifted end instead of lying flat: less friction (restored on release).
        piece.PhysicsMaterialOverride = new PhysicsMaterial { Friction = SkidFriction.Value, Bounce = rope.SavedMaterial?.Bounce ?? 0.05f };
        rope.Length = Mathf.Max(RopeLength.Value, Hand.DistanceTo(piece.ToGlobal(grabLocal)));
        _ropes.Add(rope);
        _releasedAtMs.Remove(piece);
        piece.Sleeping = false;
        _rope.Visible = true;
        DrawRope();
        Beaver.UI.Hints.Instance?.Complete("dragged");
        Beaver.UI.Hints.Instance?.Show("sell");
        if (_ropes.Count == 2) Beaver.UI.Hints.Instance?.Show("ropes");
        Log.Debug($"Rope tied to log {piece.Name} ({piece.Mass:0} kg), rope {rope.Length:0.0} m ({_ropes.Count}/{MaxRopes})");
    }

    /// <summary>Untie one log.</summary>
    public void Untie(TreePiece log, string reason = "untied")
    {
        int i = _ropes.FindIndex(r => r.Log == log);
        if (i < 0) return;
        var rope = _ropes[i];
        _ropes.RemoveAt(i);
        if (IsInstanceValid(rope.Log))
        {
            if (rope.SavedMaterial != null) rope.Log.PhysicsMaterialOverride = rope.SavedMaterial;
            _releasedAtMs[rope.Log] = Time.GetTicksMsec();
        }
        Log.Debug($"Released log ({reason})");
        if (_ropes.Count == 0) ClearDragState();
    }

    /// <summary>Let go of every rope.</summary>
    public void Release(string reason = "let go")
    {
        while (_ropes.Count > 0) Untie(_ropes[^1].Log, reason);
        ClearDragState();
    }

    private void ClearDragState()
    {
        if (IsInstanceValid(_rope)) { _rope.Visible = false; _ropeMesh.ClearSurfaces(); }
        if (IsInstanceValid(_player)) { _player.DragSpeedMultiplier = 1f; _player.DragSprintFactor = 1f; _player.LeashDirection = Vector3.Zero; }
        _stuckTimer = 0f;
        _pullFraction = 0f;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_ropes.Count == 0) return;
        if (_player.Noclip) { Release("noclip"); return; }
        for (int i = _ropes.Count - 1; i >= 0; i--)
            if (!IsInstanceValid(_ropes[i].Log) || _ropes[i].Log.Joint != null) Untie(_ropes[i].Log, "log gone");
        if (_ropes.Count == 0) return;

        // Pass 1: what each rope wants to pull, and how hard you're straining overall.
        Vector3 hand = Hand;
        var pulls = new List<(TreePiece Log, Vector3 Grab, Vector3 Dir, float Pull)>(_ropes.Count);
        float strain = 0f;
        Vector3 leashSum = Vector3.Zero;
        foreach (var rope in _ropes.ToArray())
        {
            var log = rope.Log;
            Vector3 grab = log.ToGlobal(rope.GrabLocal);
            Vector3 toHand = hand - grab;
            float dist = toHand.Length();
            float stretch = dist - rope.Length;
            if (stretch > Break.Value) { Untie(log, $"rope stretched {stretch:0.0} m past its length"); continue; }
            if (stretch <= 0f || dist < 1e-4f) continue;          // slack rope pulls nothing
            if (_player.IsStandingOn(log)) continue;              // no pulling the log along under you (free sledding)
            Vector3 dir = toHand / dist;
            Vector3 com = log.ToGlobal(log.CenterOfMass);
            Vector3 grabVel = log.LinearVelocity + log.AngularVelocity.Cross(grab - com);
            float separating = (_player.Velocity - grabVel).Dot(dir); // > 0: hand moving away from the tie point
            float pull = Mathf.Clamp(stretch * StiffnessNow + separating * Damping.Value * PullMult, 0f, PullNow); // a rope can't push
            pulls.Add((log, grab, dir, pull));
            float spring = stretch * StiffnessNow;
            strain += SharedPull.Value ? spring : 0f;
            if (!SharedPull.Value) strain = Mathf.Max(strain, spring); // separate ropes: the tightest one decides
            leashSum += new Vector3(toHand.X, 0, toHand.Z) * stretch;
        }
        if (_ropes.Count == 0) return;

        _player.DragSpeedMultiplier = SpeedFor(TotalMass);
        _player.DragSprintFactor = SprintFor(TotalMass);

        // Leash: past half your strength you can't walk farther away from the load. With one rope this is
        // the same as before (half of full-pull stretch).
        _pullFraction = strain / Mathf.Max(1f, PullNow);
        if (Leash.Value > 0f && _pullFraction > 0.5f && leashSum.LengthSquared() > 1e-6f)
        {
            _player.LeashDirection = leashSum.Normalized();
            _player.LeashFactor = Mathf.Clamp((_pullFraction - 0.5f) / 0.5f, 0f, 1f) * Leash.Value;
        }
        else _player.LeashDirection = Vector3.Zero;

        float dt = (float)GetPhysicsProcessDeltaTime();
        bool straining = _pullFraction >= 0.9f && _ropes.All(r => r.Log.LinearVelocity.Length() < 0.25f);
        _stuckTimer = straining ? _stuckTimer + dt : Mathf.Max(0f, _stuckTimer - dt * 2f);

        // Pass 2: one pair of arms. With shared pull every rope is scaled down to your total strength.
        float total = pulls.Sum(p => p.Pull);
        float scale = SharedPull.Value && total > PullNow ? PullNow / total : 1f;
        foreach (var (log, grab, dir, pull) in pulls)
        {
            log.Sleeping = false;
            log.ApplyForce(dir * pull * scale, grab - log.GlobalPosition);
        }
    }

    /// <summary>All ropes, hand to tie point: thin tubes that sag when slack and pull straight when taut. One mesh.</summary>
    private void DrawRope()
    {
        _ropeMesh.ClearSurfaces();
        if (_ropes.Count == 0) return;
        _ropeMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        Vector3 a = Hand;
        foreach (var rope in _ropes)
            if (IsInstanceValid(rope.Log)) AddRopeTube(a, rope.Log.ToGlobal(rope.GrabLocal), rope.Length);
        _ropeMesh.SurfaceEnd();
    }

    private void AddRopeTube(Vector3 a, Vector3 b, float length)
    {
        float d = a.DistanceTo(b);
        float sag = d < length ? 0.5f * Mathf.Sqrt(length * length - d * d) : 0f;
        const int segments = 14, sides = 5;
        float radius = RopeThickness.Value;
        var points = new Vector3[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float t = (float)i / segments;
            points[i] = a.Lerp(b, t) + Vector3.Down * (sag * 4f * t * (1f - t));
        }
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
    }

    // ------------------------------------------------------------------ console

    [ConCommand("drag.release", "Let go of every rope")]
    private static string ReleaseCmd()
    {
        var d = PlayerController.Local?.Dragger;
        if (d == null || !d.IsDragging) return "Not dragging.";
        int n = d.RopeCount;
        d.Release();
        return $"Released {n} log(s).";
    }

    [ConCommand("drag.status", "What you're dragging / could grab")]
    private static string Status()
    {
        var d = PlayerController.Local?.Dragger;
        if (d == null) return "No player.";
        if (d.IsDragging)
        {
            var p = PlayerController.Local!;
            var sb = new System.Text.StringBuilder($"Dragging {d.RopeCount}/{MaxRopes} log(s), {d.TotalMass:0} kg total, strain {d._pullFraction * 100:0}% of {PullNow / 1000f:0.0} kN{(SharedPull.Value ? " (shared)" : " (each rope)")}{(d.Stuck ? " STUCK" : "")}, walk x{p.DragSpeedMultiplier:0.00}, sprint {p.DragSprintFactor * 100:0}%, camera pulled back {p.Rig.FrameExtra:0.0} m");
            foreach (var r in d._ropes)
            {
                var log = r.Log;
                float rope = d.Hand.DistanceTo(log.ToGlobal(r.GrabLocal));
                var com = log.ToGlobal(log.CenterOfMass);
                sb.Append($"\n  {log.Name}: {log.Mass:0} kg, center {com.X:0.0}, {com.Y:0.00}, {com.Z:0.0}, speed {log.LinearVelocity.Length():0.0} m/s, rope {rope:0.0}/{r.Length:0.0} m (one rope full pull at +{d.FullPullStretch:0.0}){(p.IsStandingOn(log) ? ", YOU STAND ON IT (no pull)" : "")}, touching: {string.Join(", ", log.GetCollidingBodies().Select(b => b.Name == "Body" ? $"{b.GetParent().Name}" : (string)b.Name))}");
            }
            return sb.ToString();
        }
        return d.Candidate is { } c ? $"Could grab {c.Name} ({c.Mass:0} kg)" : "Nothing in reach.";
    }

    [ConCommand("drag.grab", "Walk to the nearest free lying log and tie a rope to it (testing): drag.grab [near|butt|top]")]
    private static string GrabNearest(string which = "near")
    {
        var p = PlayerController.Local;
        if (p == null || TreeManager.Instance == null) return "No player.";
        if (p.Dragger.RopeCount >= MaxRopes) return $"No spare rope ({p.Dragger.RopeCount}/{MaxRopes}).";
        TreePiece? best = null;
        float bestD = float.MaxValue;
        foreach (var piece in TreeManager.Instance.Pieces)
        {
            if (!IsInstanceValid(piece) || piece.Joint != null || p.Dragger.IsRoped(piece)) continue;
            float d = piece.GlobalPosition.DistanceTo(p.GlobalPosition);
            if (d < bestD) { bestD = d; best = piece; }
        }
        if (best == null) return "No free logs.";
        var (a, b) = best.AxisWorld();
        bool nearA = which switch { "butt" => true, "top" => false, _ => a.DistanceTo(p.GlobalPosition) < b.DistanceTo(p.GlobalPosition) };
        float start = best.Span.Start * best.BandHeight, end = best.Span.End * best.BandHeight;
        Vector3 endPos = nearA ? a : b, other = nearA ? b : a;
        // Empty-handed: step up to that end (just past it) so the rope starts slack. Already dragging: stay put.
        if (!p.Dragger.IsDragging)
        {
            Vector3 outward = new Vector3(endPos.X - other.X, 0, endPos.Z - other.Z).Normalized();
            var stand = new Vector3(endPos.X, 0, endPos.Z) + outward * 1.2f;
            stand.Y = Game.Instance.Sim.World.Height(stand.X, stand.Z) + 0.1f; // onto the terrain, not into it
            p.GlobalPosition = stand;
            p.Velocity = Vector3.Zero;
        }
        p.Dragger.Grab(best, new Vector3(best.Radius, nearA ? start + 0.25f : end - 0.25f, 0));
        return $"Grabbed {best.Name} by the {(nearA ? "butt" : "top")} end, at {endPos.X:0.0}, {endPos.Z:0.0} ({p.Dragger.RopeCount}/{MaxRopes} ropes)";
    }
}
