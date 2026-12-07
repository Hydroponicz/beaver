using System.Collections.Generic;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Trees;
using Beaver.UI;
using Godot;

namespace Beaver.Vehicles;

/// <summary>
/// Shows the sim's vehicles (one <see cref="Skidder"/> each), puts the local player in and out of them,
/// lets you choke logs to a skidder's winch on foot, and reports poses back to the sim (where the vehicle
/// is when the game saves; in co-op, what other machines show). Also the vehicle.* console commands.
/// </summary>
public partial class VehicleManager : Node3D
{
    public static VehicleManager? Instance { get; private set; }
    public static readonly Color Accent = new("C8452B");

    private static readonly CVar<float> EnterRange = new CVar<float>("vehicle.enter_range", 3.4f, "How close to the cab (m) you can get in").WithRange(0.5f, 20f);
    private static readonly CVar<float> HookReach = new CVar<float>("winch.reach", 2.8f, "How far from you (m) a log can be to choke it").WithRange(0.5f, 10f);
    private static readonly CVar<float> PoseInterval = new CVar<float>("vehicle.pose_interval", 0.25f, "How often (s) a moving vehicle reports its pose to the sim").WithRange(0.02f, 10f);

    private readonly Dictionary<int, Skidder> _views = new();
    private float _poseTimer;

    /// <summary>The skidder you're close enough to get into (on foot), or null.</summary>
    public Skidder? EnterCandidate { get; private set; }
    /// <summary>The log you aim at that could go on a winch (or come off it), and the skidder.</summary>
    public (TreePiece Log, Skidder Skidder, Vector3 Local, bool Hooked, string? Problem)? HookCandidate { get; private set; }

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        var events = Game.Instance.Events;
        events.Subscribe<StateLoaded>(OnStateLoaded);
        events.Subscribe<VehicleParked>(OnParked);
        events.Subscribe<VehicleSpawned>(OnSpawned);
        events.Subscribe<VehicleHooksChanged>(OnHooksChanged);
        events.Subscribe<VehicleRefused>(OnRefused);
        Game.Instance.BeforeSave += ReportAllPoses;
    }

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        var events = Game.Instance.Events;
        events.Unsubscribe<StateLoaded>(OnStateLoaded);
        events.Unsubscribe<VehicleParked>(OnParked);
        events.Unsubscribe<VehicleSpawned>(OnSpawned);
        events.Unsubscribe<VehicleHooksChanged>(OnHooksChanged);
        events.Unsubscribe<VehicleRefused>(OnRefused);
        Game.Instance.BeforeSave -= ReportAllPoses;
    }

    public Skidder? ViewOf(int id) => _views.GetValueOrDefault(id);
    public IEnumerable<Skidder> Views => _views.Values;

    /// <summary>True if this log hangs on any skidder's winch.</summary>
    public bool IsHooked(TreePiece log) => _views.Values.Any(s => s.IsHooked(log));

    private static GameState State => Game.Instance.Sim.State;

    private static void Run(ISimCommand cmd)
    {
        Game.Instance.Sim.Execute(cmd);
        Game.Instance.PumpSimEvents();
    }

    // ------------------------------------------------------------------ views

    private void SyncViews()
    {
        foreach (var id in _views.Keys.Where(id => State.Vehicles.All(v => v.Id != id)).ToList())
        {
            if (PlayerController.Local?.Vehicle == _views[id]) PlayerController.Local.ExitVehicle(_views[id].GlobalPosition + Vector3.Up * 3f);
            _views[id].QueueFree();
            _views.Remove(id);
        }
        foreach (var v in State.Vehicles)
        {
            if (_views.TryGetValue(v.Id, out var view))
            {
                if (!view.CablesMatch(v)) view.SyncCables(v); // a hooked log built late (after loading)
                continue;
            }
            view = new Skidder();
            AddChild(view);
            view.Init(v);
            view.SyncCables(v);
            _views[v.Id] = view;
        }
    }

    private void OnStateLoaded(StateLoaded e)
    {
        if (PlayerController.Local?.Vehicle != null) PlayerController.Local.ExitVehicle(PlayerController.Local.GlobalPosition);
        foreach (var view in _views.Values) view.QueueFree();
        _views.Clear();
    }

    private void OnParked(VehicleParked e)
    {
        var v = VehicleDb.Find(State, e.VehicleId);
        if (v == null || !_views.TryGetValue(v.Id, out var view)) return;
        if (PlayerController.Local?.Vehicle == view) PlayerController.Local.ExitVehicle(ExitPoint(view));
        view.Teleport(Skidder.PoseOf(v));
        view.SyncCables(v);
    }

    private void OnSpawned(VehicleSpawned e)
    {
        var def = VehicleDb.Get(e.Kind);
        var v = VehicleDb.Find(State, e.VehicleId);
        string where = v != null && v.Bay >= 0 ? $"bay {v.Bay + 1} of the garage" : "outside the garage";
        Toasts.Show($"{def?.Name ?? "Vehicle"} delivered", $"It's in {where}, past the Foreman's Office. Walk up and press {InputPrompts.For(Actions.Interact)} to drive.", Accent);
        Hints.Instance?.Show("skidder");
    }

    private void OnHooksChanged(VehicleHooksChanged e)
    {
        var v = VehicleDb.Find(State, e.VehicleId);
        if (v != null && _views.TryGetValue(v.Id, out var view)) view.SyncCables(v);
    }

    private void OnRefused(VehicleRefused e)
    {
        if (e.PlayerId == Simulation.LocalPlayerId) Hud.Instance?.Flash($"Can't: {e.Reason}", new Color("F2B544"), 1.6f);
    }

    // ------------------------------------------------------------------ per frame

    public override void _Process(double delta)
    {
        SyncViews();
        var p = PlayerController.Local;
        EnterCandidate = null;
        HookCandidate = null;
        if (p == null) return;
        bool blocked = Game.Instance.GameplayInputBlocked;

        if (p.Vehicle is { } driving)
        {
            if (!blocked && Godot.Input.IsActionJustPressed(Actions.Interact)) GetOut(p, driving);
            return;
        }
        if (blocked || p.Noclip || p.Knockdown.IsDown) return;

        HookCandidate = FindHookCandidate(p);
        if (HookCandidate is { } hc && hc.Problem == null && Godot.Input.IsActionJustPressed(Actions.Hook))
        {
            var log = hc.Log;
            if (hc.Hooked) Run(new UnhookLogCommand(hc.Skidder.VehicleId, log.TreeId, log.Span.Start));
            else
            {
                Run(new HookLogCommand(hc.Skidder.VehicleId, log.TreeId, log.Span.Start, hc.Local.X, hc.Local.Y, hc.Local.Z));
                Hints.Instance?.Complete("skidder_hook");
                Hints.Instance?.Show("skidder_winch");
            }
        }

        if (!p.Dragger.IsDragging && p.Dragger.Candidate == null && HookCandidate == null)
        {
            Skidder? best = null;
            float bestD = EnterRange.Value;
            foreach (var s in _views.Values)
            {
                float d = (s.SeatGlobal - p.GlobalPosition with { Y = s.SeatGlobal.Y }).Length();
                if (d < bestD && Mathf.Abs(s.SeatGlobal.Y - p.GlobalPosition.Y) < 3f) { best = s; bestD = d; }
            }
            EnterCandidate = best;
            if (best != null && Godot.Input.IsActionJustPressed(Actions.Interact)) GetIn(p, best);
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        _poseTimer -= (float)delta;
        if (_poseTimer > 0) return;
        _poseTimer = PoseInterval.Value;
        foreach (var view in _views.Values)
            if (!view.Sleeping) ReportPose(view);
    }

    private void ReportAllPoses()
    {
        foreach (var view in _views.Values) ReportPose(view);
    }

    private static void ReportPose(Skidder view)
    {
        var t = view.GlobalTransform;
        var q = t.Basis.GetRotationQuaternion();
        Game.Instance.Sim.Execute(new SetVehiclePoseCommand(view.VehicleId, t.Origin.X, t.Origin.Y, t.Origin.Z, q.X, q.Y, q.Z, q.W));
    }

    // ------------------------------------------------------------------ getting in and out

    public void GetIn(PlayerController p, Skidder s)
    {
        Run(new EnterVehicleCommand(s.VehicleId));
        if (VehicleDb.Find(State, s.VehicleId)?.Driver != Simulation.LocalPlayerId) return;
        p.EnterVehicle(s);
        s.Driven = true;
        s.Sleeping = false;
        Hints.Instance?.Complete("skidder");
        Hints.Instance?.Show("skidder_drive");
    }

    public void GetOut(PlayerController p, Skidder s)
    {
        Run(new ExitVehicleCommand(s.VehicleId));
        s.Driven = false;
        ReportPose(s);
        p.ExitVehicle(ExitPoint(s));
    }

    /// <summary>Somewhere free to stand next to the cab: the driver's door, the other side, behind, in front, or the roof.</summary>
    public Vector3 ExitPoint(Skidder s)
    {
        var world = Game.Instance.Sim.World;
        var space = s.GetWorld3D().DirectSpaceState;
        var shape = new CapsuleShape3D { Radius = 0.35f, Height = 1.8f };
        var flatRight = (s.GlobalBasis.X with { Y = 0 }).Normalized();
        var flatBack = (s.GlobalBasis.Z with { Y = 0 }).Normalized();
        if (flatRight.LengthSquared() < 0.5f) flatRight = Vector3.Right;
        if (flatBack.LengthSquared() < 0.5f) flatBack = Vector3.Back;
        var c = s.SeatGlobal;
        foreach (var offset in new[] { -flatRight * 2.1f, flatRight * 2.1f, flatBack * 4.6f, -flatBack * 4.4f, -flatRight * 3.2f, flatRight * 3.2f })
        {
            var spot = c + offset;
            spot.Y = world.Height(spot.X, spot.Z) + 0.1f;
            var q = new PhysicsShapeQueryParameters3D
            {
                Shape = shape, Transform = new Transform3D(Basis.Identity, spot + Vector3.Up * 0.95f),
                CollisionMask = Layers.World | Layers.Trees | Layers.Vehicles,
            };
            if (space.IntersectShape(q, 1).Count == 0) return spot;
        }
        return s.ToGlobal(new Vector3(0, 3.2f, 0.2f)); // on the roof
    }

    // ------------------------------------------------------------------ chokers (on foot)

    private (TreePiece, Skidder, Vector3, bool, string?)? FindHookCandidate(PlayerController p)
    {
        if (_views.Count == 0 || p.Dragger.IsDragging) return null;
        var cam = p.Rig.Camera;
        Vector3 from = cam.GlobalPosition, dir = -cam.GlobalBasis.Z;
        float length = from.DistanceTo(p.Chest) + HookReach.Value + 1f;
        var query = PhysicsRayQueryParameters3D.Create(from, from + dir * length, Layers.Trees, new Godot.Collections.Array<Rid> { p.GetRid() });
        query.CollideWithAreas = true;
        var hit = cam.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return null;
        var node = hit["collider"].AsGodotObject() as Node;
        var log = node as TreePiece ?? node?.GetParent() as TreePiece;
        var point = hit["position"].AsVector3();
        if (log == null || log.Joint != null || point.DistanceTo(p.Chest) > HookReach.Value) return null;

        var owner = _views.Values.FirstOrDefault(s => s.IsHooked(log));
        if (owner != null) return (log, owner, Vector3.Zero, true, null);
        if (log.Freeze) return null; // a woodcutter is hauling it

        // The choker goes round the end nearest the skidder (logs drag end-first), on the nearest skidder.
        float start = log.Span.Start * log.BandHeight, end = log.Span.End * log.BandHeight;
        float inset = Mathf.Min(0.35f, (end - start) * 0.25f);
        var localA = new Vector3(0, start + inset, 0);
        var localB = new Vector3(0, end - inset, 0);
        Vector3 worldA = log.ToGlobal(localA), worldB = log.ToGlobal(localB);
        Skidder? best = null;
        float bestD = float.MaxValue;
        var local = localA;
        foreach (var s in _views.Values)
        {
            float da = s.FairleadGlobal.DistanceTo(worldA), db = s.FairleadGlobal.DistanceTo(worldB);
            if (Mathf.Min(da, db) < bestD) { best = s; bestD = Mathf.Min(da, db); local = da <= db ? localA : localB; }
        }
        if (best == null) return null;
        var v = VehicleDb.Find(State, best.VehicleId);
        if (v == null) return null;
        string? problem = null;
        if (bestD > best.WinchLength) problem = $"Too far from the skidder ({bestD:0} m, cable {best.WinchLength:0} m)";
        else if (v.Hooks.Count >= VehicleDb.Chokers(State, v)) problem = $"All {VehicleDb.Chokers(State, v)} chokers in use";
        return (log, best, local, false, problem);
    }

    /// <summary>The on-foot prompt for chokers ("" if none).</summary>
    public string HookPromptText()
    {
        if (HookCandidate is not { } hc) return "";
        string key = InputPrompts.For(Actions.Hook);
        if (hc.Hooked) return $"[{key}] Unhook from skidder";
        if (hc.Problem != null) return hc.Problem;
        var v = VehicleDb.Find(State, hc.Skidder.VehicleId);
        int max = v == null ? 0 : VehicleDb.Chokers(State, v);
        return $"[{key}] Choke to skidder ({(v?.Hooks.Count ?? 0) + 1}/{max})";
    }

    /// <summary>The driving prompt line ("" when not driving).</summary>
    public static string DrivePromptText(Skidder s)
    {
        if (s.Flipped)
        {
            string hold = InputPrompts.For(Actions.Handbrake);
            return s.FlipProgress > 0 ? $"Hold [{hold}]: {new string('|', (int)(s.FlipProgress * 10))}{new string('.', 10 - (int)(s.FlipProgress * 10))}" : $"Hold [{hold}] to put it back on its wheels";
        }
        var sb = new StringBuilder($"[{InputPrompts.For(Actions.Interact)}] Get out");
        if (s.CableCount > 0)
        {
            sb.Append($"    [{InputPrompts.For(Actions.WinchIn)}] Reel in    [{InputPrompts.For(Actions.WinchOut)}] Pay out");
            sb.Append(s.ReleaseProgress > 0
                ? $"    Dropping: {new string('|', (int)(s.ReleaseProgress * 10))}{new string('.', 10 - (int)(s.ReleaseProgress * 10))}"
                : $"    Hold [{InputPrompts.For(Actions.WinchRelease)}] Drop logs");
            if (s.Stalled) sb.Insert(0, "Winch stalled: too heavy to reel in. Drive to drag it    ");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ console

    private static Skidder? Nearest(int id = -1)
    {
        var m = Instance;
        if (m == null) return null;
        if (id > 0) return m.ViewOf(id);
        if (PlayerController.Local?.Vehicle is { } driving) return driving;
        var p = PlayerController.Local?.GlobalPosition ?? Vector3.Zero;
        return m._views.Values.OrderBy(s => s.GlobalPosition.DistanceSquaredTo(p)).FirstOrDefault();
    }

    [ConCommand("vehicle.list", "Every vehicle: where it is, who drives it, logs on the winch")]
    private static string ListCmd()
    {
        if (State.Vehicles.Count == 0) return "No vehicles. Buy the skidder at the tool shed (or vehicle.give).";
        var sb = new StringBuilder();
        foreach (var v in State.Vehicles)
            sb.AppendLine($"#{v.Id} {v.Kind} at {v.X:0.0}, {v.Y:0.0}, {v.Z:0.0}, driver {(v.Driver?.ToString() ?? "none")}, {v.Hooks.Count}/{VehicleDb.Chokers(State, v)} chokers");
        return sb.ToString().TrimEnd();
    }

    [ConCommand("vehicle.info", "Live physics of a vehicle (the one you drive, or the nearest): speed, suspension, load")]
    private static string InfoCmd(int id = -1) => Nearest(id)?.Describe() ?? "No vehicle.";

    [ConCommand("vehicle.give", "Own the skidder without paying (it parks by the yard)")]
    private static string GiveCmd()
    {
        Run(new SetUpgradeCommand("skidder", 1));
        Game.Instance.Sim.Step(0.05);
        Game.Instance.PumpSimEvents();
        return ListCmd();
    }

    [ConCommand("vehicle.spawn", "Spawn a vehicle in front of you (owned or not): vehicle.spawn [kind] [distance]")]
    private static string SpawnCmd(string kind = "skidder", float distance = 7f)
    {
        var p = PlayerController.Local;
        if (p == null) return "No player.";
        var fwd = -p.Rig.YawBasis.Z;
        var at = p.GlobalPosition + fwd * distance;
        at.Y = Game.Instance.Sim.World.Height(at.X, at.Z) + 1.4f;
        Run(new SpawnVehicleCommand(kind, at.X, at.Y, at.Z, p.Rig.Yaw));
        return ListCmd();
    }

    [ConCommand("vehicle.remove", "Remove a vehicle: vehicle.remove <id>")]
    private static string RemoveCmd(int id) { Run(new RemoveVehicleCommand(id)); return ListCmd(); }

    [ConCommand("vehicle.park", "Send a vehicle back to its garage bay (stuck or lost; drops its load): vehicle.park [id]")]
    private static string ParkCmd(int id = -1)
    {
        var s = Nearest(id);
        if (s == null) return "No vehicle.";
        Run(new ParkVehicleCommand(s.VehicleId));
        return ListCmd();
    }

    [ConCommand("vehicle.enter", "Get into a vehicle (the nearest, wherever it is): vehicle.enter [id]")]
    private static string EnterCmd(int id = -1)
    {
        var p = PlayerController.Local;
        var s = Nearest(id);
        if (p == null || s == null) return "No vehicle.";
        if (p.Vehicle == s) return "Already driving it.";
        Instance!.GetIn(p, s);
        return p.Vehicle == s ? $"Driving skidder #{s.VehicleId}." : "Couldn't get in.";
    }

    [ConCommand("vehicle.exit", "Get out of the vehicle you're driving")]
    private static string ExitCmd()
    {
        var p = PlayerController.Local;
        if (p?.Vehicle is not { } s) return "Not driving.";
        Instance!.GetOut(p, s);
        return $"Out at {p.GlobalPosition:F1}.";
    }

    [ConCommand("vehicle.flip", "Put the vehicle you drive (or the nearest) back on its wheels")]
    private static string FlipCmd(int id = -1)
    {
        var s = Nearest(id);
        if (s == null) return "No vehicle.";
        s.Unflip();
        return s.Describe();
    }

    [ConCommand("vehicle.drive", "Drive by script for testing: vehicle.drive <throttle -1..1> <steer -1..1, right +> <seconds>")]
    private static string DriveCmd(float throttle, float steer, float seconds)
    {
        var s = Nearest();
        if (s == null) return "No vehicle.";
        s.Script(Mathf.Clamp(throttle, -1f, 1f), Mathf.Clamp(steer, -1f, 1f), seconds);
        return $"Driving #{s.VehicleId} for {seconds:0.0} s.";
    }

    [ConCommand("vehicle.tp", "Teleport the vehicle you drive (or the nearest) to x z (on the ground): vehicle.tp <x> <z> [yaw degrees]")]
    private static string TpCmd(float x, float z, float yawDeg = 0f)
    {
        var s = Nearest();
        if (s == null) return "No vehicle.";
        float y = Game.Instance.Sim.World.Height(x, z) + 1.4f;
        s.Teleport(new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(yawDeg)), new Vector3(x, y, z)));
        return s.Describe();
    }

    [ConCommand("vehicle.slope", "Put the vehicle on the nearest even slope this steep (testing the parking brake and climbing): vehicle.slope <degrees> [down|up|across]")]
    private static string SlopeCmd(float degrees, string facing = "down")
    {
        var s = Nearest();
        var p = PlayerController.Local;
        if (s == null || p == null) return "No vehicle.";
        var world = Game.Instance.Sim.World;
        // Spiral out from the player: a spot this steep, and about as steep a few metres around (not a ledge).
        for (float r = 10f; r < 900f; r += 4f)
            for (float a = 0; a < Mathf.Tau; a += 4f / r)
            {
                float x = p.GlobalPosition.X + Mathf.Cos(a) * r, z = p.GlobalPosition.Z + Mathf.Sin(a) * r;
                if (!world.Contains(x, z) || Mathf.Abs(world.Slope(x, z) - degrees) > 1.5f) continue;
                bool even = true;
                foreach (var (ox, oz) in new[] { (4f, 0f), (-4f, 0f), (0f, 4f), (0f, -4f) })
                    if (Mathf.Abs(world.Slope(x + ox, z + oz) - degrees) > 3f) { even = false; break; }
                if (!even) continue;
                float dx = world.Height(x + 1, z) - world.Height(x - 1, z), dz = world.Height(x, z + 1) - world.Height(x, z - 1);
                var down = new Vector2(-dx, -dz).Normalized(); // downhill
                var nose = facing.StartsWith("u") ? -down : facing.StartsWith("a") ? new Vector2(-down.Y, down.X) : down;
                float yaw = Mathf.Atan2(-nose.X, -nose.Y);
                s.Teleport(new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(x, world.Height(x, z) + 1.4f, z)));
                return $"On a {world.Slope(x, z):0.0}° slope at {x:0}, {z:0}, facing {facing}. {s.Describe()}";
            }
        return $"No even {degrees:0}° slope found.";
    }

    [ConCommand("winch.hook", "Choke the nearest free lying log(s) to the nearest skidder (testing): winch.hook [count]")]
    private static string HookCmd(int count = 1)
    {
        var s = Nearest();
        if (s == null || TreeManager.Instance == null) return "No vehicle.";
        var hooked = 0;
        foreach (var log in TreeManager.Instance.Pieces.Where(l => IsInstanceValid(l) && l.Joint == null && !l.Freeze && !Instance!.IsHooked(l))
                     .OrderBy(l => l.GlobalPosition.DistanceSquaredTo(s.FairleadGlobal)).Take(count).ToList())
        {
            var (a, b) = log.AxisWorld();
            bool nearA = a.DistanceTo(s.FairleadGlobal) < b.DistanceTo(s.FairleadGlobal);
            float start = log.Span.Start * log.BandHeight, end = log.Span.End * log.BandHeight;
            Run(new HookLogCommand(s.VehicleId, log.TreeId, log.Span.Start, 0, nearA ? start + 0.35f : end - 0.35f, 0));
            hooked++;
        }
        return hooked == 0 ? "No free logs." : s.Describe();
    }

    [ConCommand("winch.reel", "Reel the winch for testing: winch.reel <1 in | -1 out | 0 stop>")]
    private static string ReelCmd(int dir)
    {
        var s = Nearest();
        if (s == null) return "No vehicle.";
        s.ScriptReel(System.Math.Sign(dir));
        return s.Describe();
    }

    [ConCommand("winch.face", "Walk up beside the nearest free lying log and aim at it (testing the choker prompt)")]
    private static string FaceLogCmd()
    {
        var p = PlayerController.Local;
        if (p == null || TreeManager.Instance == null) return "No player.";
        if (p.Vehicle != null) Instance!.GetOut(p, p.Vehicle);
        var log = TreeManager.Instance.Pieces.Where(l => IsInstanceValid(l) && l.Joint == null && !l.Freeze)
            .OrderBy(l => l.GlobalPosition.DistanceSquaredTo(p.GlobalPosition)).FirstOrDefault();
        if (log == null) return "No free logs.";
        var (a, b) = log.AxisWorld();
        var mid = (a + b) * 0.5f;
        var axis = (b - a) with { Y = 0 };
        var side = new Vector3(-axis.Z, 0, axis.X).Normalized();
        var stand = mid + side * 1.6f;
        stand.Y = Game.Instance.Sim.World.Height(stand.X, stand.Z) + 0.1f;
        p.GlobalPosition = stand;
        p.Velocity = Vector3.Zero;
        p.ResetPhysicsInterpolation();
        p.Rig.LookAtPoint(mid + Vector3.Up * 0.05f);
        return $"Facing {log.Name} at {mid:F1}";
    }

    [ConCommand("winch.status", "What the choker prompt sees right now (the log you aim at, the skidder, any problem)")]
    private static string StatusCmd()
    {
        var m = Instance;
        if (m == null) return "No vehicles.";
        if (m.HookCandidate is not { } hc) return "Not aiming at a log that could go on a winch.";
        return $"{hc.Log.Name} ({hc.Log.Mass:0} kg) → skidder #{hc.Skidder.VehicleId}: {m.HookPromptText()}";
    }

    [ConCommand("winch.peak", "Worst hooked-log behaviour since the last call (relative speed, spin, depth inside the skidder / ground), then reset: winch.peak")]
    private static string PeakCmd()
    {
        var s = Nearest();
        if (s == null) return "No vehicle.";
        string text = $"peak: log speed vs skidder {s.PeakRelSpeed:0.0} m/s, spin {s.PeakSpin:0.0} rad/s, inside skidder {s.PeakInside * 100:0} cm, under ground {Mathf.Max(0, s.PeakUnder) * 100:0} cm";
        s.ResetPeaks();
        return text;
    }

    [ConCommand("winch.drop", "Drop every log off the winch")]
    private static string DropCmd()
    {
        var s = Nearest();
        if (s == null) return "No vehicle.";
        Run(new UnhookLogCommand(s.VehicleId));
        return s.Describe();
    }
}
