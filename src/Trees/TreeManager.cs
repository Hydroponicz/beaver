using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Fx;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Godot;

namespace Beaver.Trees;

/// <summary>Something an axe can hit: a standing tree/stump or a lying log.</summary>
public readonly record struct TrunkTargetInfo(Node3D Frame, int TreeId, int PieceStart, float StartHeight, float EndHeight, float Radius);

/// <summary>
/// Presentation for all trees: creates views from sim state and reacts to tree events
/// (hits → notch rebuild + juice, felled → physics fall, split → two logs).
/// Everything here is driven by sim events, so co-op clients will see the same thing.
/// </summary>
public partial class TreeManager : Node3D
{
    public static TreeManager? Instance { get; private set; }

    private static readonly CVar<float> FallPush = new CVar<float>("tree.fall_push", 0.18f, "Initial tip-over speed when a tree gives way (rad/s)").WithRange(0f, 5f);
    private static readonly CVar<float> LandShake = new CVar<float>("tree.land_shake", 0.55f, "Camera shake when a tree hits the ground").WithRange(0f, 2f);
    private static readonly CVar<float> SnapDown = new CVar<float>("tree.snap_down", 0.55f,
        "Branches pointing into the ground snap off when a felled tree settles (1 = only straight down, 0 = half of them, -1 = all)").WithRange(-1f, 1.01f);
    private static readonly CVar<bool> BurySnap = new("tree.bury_snap", true,
        "Branches that end up inside the ground (slopes, rolling, dragging) snap off, checked against the terrain all the time");
    private static readonly CVar<float> BuryDepth = new CVar<float>("tree.bury_depth", 0.08f,
        "How far (m) a branch may poke into the ground before it snaps off").WithRange(0f, 5f);
    private static readonly CVar<float> BuryInterval = new CVar<float>("tree.bury_interval", 0.15f,
        "Seconds between buried-branch checks").WithRange(0.02f, 5f);
    private static readonly CVar<float> WorldSnapLeaves = new CVar<float>("fx.world_snap_leaves", 20f,
        "Branches that snap off by themselves (crushed under a log, poking into the ground) puff leaves only this close to you (m; 0 = never)").WithRange(0f, 1000f);
    private static readonly CVar<float> CrewLeaves = new CVar<float>("fx.crew_leaves", 30f,
        "Woodcutters' limbing puffs leaves only this close to you (m). Their trees landing always show").WithRange(0f, 1000f);
    private ulong _worldLeavesFrame = ulong.MaxValue;
    private static readonly CVar<float> LandShakeRadius = new CVar<float>("tree.land_shake_radius", 30f, "Distance (m) at which landing shake fades out").WithRange(1f, 200f);

    private static readonly CVar<float> WorkerTimberCallout = new CVar<float>("worker.timber_callout", 40f,
        "A woodcutter's falling tree closer than this (m) shows a TIMBER! warning").WithRange(0f, 500f);
    private static readonly CVar<float> HaulSmoothing = new CVar<float>("worker.haul_smooth", 12f,
        "How quickly a hauled log's display catches up with the sim (higher = snappier)").WithRange(1f, 100f);

    private readonly Dictionary<int, TreeView> _views = new();

    /// <summary>The standing tree or stump view of a tree, if it has one.</summary>
    public TreeView? View(int treeId) => _views.GetValueOrDefault(treeId);
    /// <summary>Every standing tree or stump drawn as a full node (claimed trees and nearby forest proxies).</summary>
    public IEnumerable<TreeView> Views => _views.Values;
    private readonly Dictionary<(int, int), TreePiece> _pieces = new();
    /// <summary>Untouched generated trees near the player, shown as full trees (virtual id → transient data, not in the sim).</summary>
    private readonly Dictionary<int, TreeData> _proxyData = new();
    private EventBus Events => Game.Instance.Events;
    private Simulation Sim => Game.Instance.Sim;

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        Events.Subscribe<TreeSpawned>(OnSpawned);
        Events.Subscribe<TreeRemoved>(OnRemoved);
        Events.Subscribe<TreesCleared>(OnCleared);
        Events.Subscribe<StateLoaded>(OnStateLoaded);
        Events.Subscribe<TreeHit>(OnHit);
        Events.Subscribe<TreeFelled>(OnFelled);
        Events.Subscribe<TreeCrushed>(OnCrushed);
        Events.Subscribe<LogSplit>(OnSplit);
        Events.Subscribe<BranchCut>(OnBranchCut);
        Events.Subscribe<PieceLimbed>(OnPieceLimbed);
        Events.Subscribe<LogSold>(OnLogSold);
        Events.Subscribe<TreeClaimed>(OnClaimed);
        Events.Subscribe<WorkerHaulStarted>(OnHaulStarted);
        Events.Subscribe<WorkerHaulEnded>(OnHaulEnded);
        Game.Instance.BeforeSave += SyncLogPoses;
        AddChild(new FellingGuide { Name = "FellingGuide" });
        RebuildAll();
    }

    public override void _ExitTree()
    {
        Events.Unsubscribe<WorkerHaulStarted>(OnHaulStarted);
        Events.Unsubscribe<WorkerHaulEnded>(OnHaulEnded);
        Events.Unsubscribe<TreeSpawned>(OnSpawned);
        Events.Unsubscribe<TreeRemoved>(OnRemoved);
        Events.Unsubscribe<TreesCleared>(OnCleared);
        Events.Unsubscribe<StateLoaded>(OnStateLoaded);
        Events.Unsubscribe<TreeHit>(OnHit);
        Events.Unsubscribe<TreeFelled>(OnFelled);
        Events.Unsubscribe<TreeCrushed>(OnCrushed);
        Events.Unsubscribe<LogSplit>(OnSplit);
        Events.Unsubscribe<BranchCut>(OnBranchCut);
        Events.Unsubscribe<PieceLimbed>(OnPieceLimbed);
        Events.Unsubscribe<LogSold>(OnLogSold);
        Events.Unsubscribe<TreeClaimed>(OnClaimed);
        Game.Instance.BeforeSave -= SyncLogPoses;
        if (Instance == this) Instance = null;
    }

    public TreeData? Data(int id) =>
        TreeClaims.IsVirtual(id) ? _proxyData.GetValueOrDefault(id) : Sim.State.Trees.FirstOrDefault(t => t.Id == id);

    public int ProxyCount => _proxyData.Count;

    /// <summary>Show an untouched generated tree as a full tree (collider, chopping). Its sim data is created on the first hit.</summary>
    public void AddProxy(ForestTree t)
    {
        int id = TreeClaims.VirtualId(t.SourceId);
        if (_views.ContainsKey(id)) return;
        var data = ForestGen.MakeData(t, id);
        _proxyData[id] = data;
        var view = new TreeView();
        AddChild(view);
        view.InitShared(data, TreePrototypes.Near(t.Species, t.Variant), t.Scale);
        _views[id] = view;
    }

    public void RemoveProxy(int sourceId)
    {
        int id = TreeClaims.VirtualId(sourceId);
        _proxyData.Remove(id);
        if (_views.Remove(id, out var v)) v.QueueFree();
    }

    /// <summary>First hit on a generated tree: its proxy view now shows the real (saved) tree.</summary>
    private void OnClaimed(TreeClaimed e)
    {
        int vid = TreeClaims.VirtualId(e.SourceId);
        _proxyData.Remove(vid);
        if (Data(e.TreeId) is not { } tree) return;
        if (_views.Remove(vid, out var view))
        {
            view.Rebind(tree);
            _views[tree.Id] = view;
        }
        else CreateView(tree);
    }

    public TreeView? ViewOf(int id) => _views.TryGetValue(id, out var v) ? v : null;

    /// <summary>Everything the axe can currently target (for aim assist).</summary>
    public IEnumerable<TrunkTargetInfo> Targets()
    {
        foreach (var v in _views.Values)
            if (v.Span.Length > 0 && !v.IsBush) // shrubs aren't timber: vehicles flatten them
                yield return new TrunkTargetInfo(v.Body, v.TreeId, v.Span.Start, v.Span.Start * TrunkGrid.DefaultBandHeight, v.Span.End * TrunkGrid.DefaultBandHeight, v.Body.GetChild<CollisionShape3D>(0).Shape is CylinderShape3D c ? c.Radius : 0.25f);
        foreach (var p in _pieces.Values)
            yield return new TrunkTargetInfo(p, p.TreeId, p.Span.Start, p.Span.Start * p.BandHeight, p.Span.End * p.BandHeight, p.Radius);
    }

    // ------------------------------------------------------------------ lifecycle

    private void RebuildAll()
    {
        foreach (var v in _views.Values) v.QueueFree();
        foreach (var p in _pieces.Values) p.QueueFree();
        _views.Clear();
        _proxyData.Clear(); // ForestView re-adds proxies
        _pieces.Clear();
        foreach (var tree in Sim.State.Trees)
        {
            CreateView(tree);
            // Lying logs come back where they were saved.
            foreach (var span in tree.Pieces.Where(p => !p.IsStump && p.Pose != null && tree.State == TreeState.Felled))
            {
                var pose = span.Pose!;
                var frame = new Transform3D(new Basis(new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw)), new Vector3(pose.X, pose.Y, pose.Z));
                AddPiece(tree, span, frame);
            }
        }
    }

    private TreePiece AddPiece(TreeData tree, TrunkSpan span, Transform3D frame)
    {
        var piece = new TreePiece();
        AddChild(piece);
        piece.Init(tree, span, frame);
        piece.Impact += OnPieceImpact;
        piece.Settled += OnPieceSettled;
        _pieces[(tree.Id, span.Start)] = piece;
        return piece;
    }

    /// <summary>Writes where every log lies into the sim (before saving).</summary>
    private void SyncLogPoses()
    {
        var poses = _pieces.Values.Where(IsInstanceValid).Select(p =>
        {
            var q = p.GlobalBasis.GetRotationQuaternion();
            var o = p.GlobalPosition;
            return (p.TreeId, p.Span.Start, new LogPose(o.X, o.Y, o.Z, q.X, q.Y, q.Z, q.W));
        }).ToList();
        Sim.Execute(new SetLogPosesCommand(poses));
    }

    /// <summary>The physical log for a sim piece, if it exists.</summary>
    public TreePiece? PieceOf(int treeId, int pieceStart) => _pieces.TryGetValue((treeId, pieceStart), out var p) ? p : null;

    /// <summary>All physical logs (not stumps/standing trees).</summary>
    public IEnumerable<TreePiece> Pieces => _pieces.Values;

    private void OnLogSold(LogSold e)
    {
        if (!_pieces.Remove((e.TreeId, e.PieceStart), out var piece)) return;
        PieceRemoved?.Invoke(piece);
        var center = piece.ToGlobal(piece.CenterOfMass);
        FxManager.Instance?.MoneyPopup(center, e.Value, e.Limbed);
        var (a, b) = piece.AxisWorld();
        FxManager.Instance?.Dust(center, a.DistanceTo(b) * 0.5f, 0.6f);
        piece.QueueFree();
    }

    /// <summary>Raised just before a log node is freed (sold, removed), so draggers etc. can let go.</summary>
    public event Action<TreePiece>? PieceRemoved;

    private void CreateView(TreeData tree)
    {
        var view = new TreeView();
        AddChild(view);
        view.Init(tree);
        _views[tree.Id] = view;
    }

    private void OnSpawned(TreeSpawned e) { if (Data(e.TreeId) is { } t) CreateView(t); }
    private void OnCleared(TreesCleared e) => RebuildAll();
    private void OnStateLoaded(StateLoaded e) => RebuildAll();

    private void OnRemoved(TreeRemoved e)
    {
        if (_views.Remove(e.TreeId, out var v)) v.QueueFree();
        foreach (var key in _pieces.Keys.Where(k => k.Item1 == e.TreeId).ToList())
        {
            _pieces[key].QueueFree();
            _pieces.Remove(key);
        }
    }

    // ------------------------------------------------------------------ hits

    private int _sawPasses;

    private void OnHit(TreeHit e)
    {
        var tree = Data(e.TreeId);
        if (tree == null) return;
        var grid = tree.EnsureGrid();
        var colors = TreeColors.For(tree.SpeciesDef);

        Node3D frame;
        if (_pieces.TryGetValue((e.TreeId, e.PieceStart), out var piece))
        {
            piece.Rebuild(tree);
            frame = piece;
        }
        else if (_views.TryGetValue(e.TreeId, out var view))
        {
            view.Rebuild(tree);
            frame = view;
        }
        else return;

        // Where the blade landed, in world space.
        int band = grid.BandAt(e.Height);
        float r = grid.Get(band, grid.SectorAt(e.Angle));
        var localDir = new Vector3(Mathf.Cos(e.Angle), 0, Mathf.Sin(e.Angle));
        Vector3 point = frame.GlobalTransform * (localDir * Mathf.Max(r, 0.02f) + Vector3.Up * e.Height);
        Vector3 normal = (frame.GlobalBasis * localDir).Normalized();

        float strength = e.Quality == HitQuality.Normal ? 1f : 1.35f;
        if (e.Saw)
        {
            // A chainsaw pass: a steady spray of fine sawdust, no chop sound or flying chunks, a light shiver.
            strength = 0.3f;
            if ((++_sawPasses & 1) == 0) FxManager.Instance?.Chips(point, normal, colors.Wood.Lightened(0.25f), colors.Wood, strength);
        }
        else
        {
            FxManager.Instance?.Chips(point, normal, colors.Wood, colors.Bark, strength);
            FxManager.Instance?.ChopSound(point, e.Quality);
            if (e.Quality != HitQuality.Normal) FxManager.Instance?.Chunk(point, normal, colors.Wood);
        }

        if (frame is TreeView standing && tree.State == TreeState.Standing)
        {
            // Weaker trunk = bigger wobble, so you can feel it's about to go.
            float weakness = 1f + (1f - e.RemainingFraction) * 3f;
            standing.Wobble(-normal, strength * weakness);
        }
        else if (frame is TreePiece log)
        {
            log.ApplyImpulse(-normal * log.Mass * (e.Saw ? 0.003f : 0.02f), point - log.GlobalPosition);
        }
    }

    // ------------------------------------------------------------------ felling

    private void OnFelled(TreeFelled e)
    {
        var tree = Data(e.TreeId);
        if (tree == null || !_views.TryGetValue(e.TreeId, out var view)) return;
        Log.Debug($"Tree #{tree.Id} felled at band {e.FellBand}, {(e.Directed ? "directed" : "not directed")}, fall {Mathf.RadToDeg(e.FallAngle):0}°, face {(tree.FaceAngle is float f ? Mathf.RadToDeg(f).ToString("0") : "-")}°");
        var logSpan = tree.Pieces.FirstOrDefault(p => !p.IsStump);
        // A young tree pushed over by a vehicle is already bent: the log starts where it was drawn, not upright
        // (upright it would start inside the vehicle).
        var logFrame = view.GlobalTransform * new Transform3D(view.SwayBasis, Vector3.Zero);
        view.Rebuild(tree); // now a stump

        if (logSpan != null)
        {
            var piece = AddPiece(tree, logSpan, logFrame);
            if (_crusher != null && IsInstanceValid(_crusher)) piece.AddCollisionExceptionWith(_crusher);

            // Hinge on the stump: the tree tips toward the face notch, then tears free.
            var localDir = new Vector3(Mathf.Cos(e.FallAngle), 0, Mathf.Sin(e.FallAngle));
            Vector3 dirWorld = (view.GlobalBasis * localDir).Normalized();
            Vector3 axis = Vector3.Up.Cross(dirWorld).Normalized();
            float hingeHeight = (e.FellBand + 0.5f) * TrunkGrid.DefaultBandHeight;
            var joint = new HingeJoint3D { Name = $"Hinge{tree.Id}" };
            AddChild(joint);
            var x = Vector3.Up.Cross(axis).Normalized();
            joint.GlobalTransform = new Transform3D(new Basis(x, axis.Cross(x), axis), view.GlobalTransform * new Vector3(0, hingeHeight, 0));
            joint.NodeA = piece.GetPath();
            joint.NodeB = view.Body.GetPath();
            piece.Joint = joint;
            piece.AngularVelocity = axis * FallPush.Value;
        }

        var basePos = view.GlobalTransform * new Vector3(0, (e.FellBand + 0.5f) * TrunkGrid.DefaultBandHeight, 0);
        FxManager.Instance?.FellSounds(basePos);
        FxManager.Instance?.Chips(basePos, Vector3.Up, TreeColors.For(tree.SpeciesDef).Wood, TreeColors.For(tree.SpeciesDef).Bark, 1.5f);
        if (e.PlayerId == Simulation.LocalPlayerId)
        {
            CameraRig.Current?.AddTrauma(0.2f);
            Beaver.Input.Rumble.Play(0.3f, 0.6f, 0.5f);
            UI.Hud.Instance?.Callout("TIMBER!", new Color("F2B544"), 1.4f);
        }
        else if (WorkerDb.IsWorker(e.PlayerId) && Beaver.Player.PlayerController.Local is { } me
                 && me.GlobalPosition.DistanceTo(basePos) < WorkerTimberCallout.Value)
        {
            // A woodcutter's tree is coming down near you: shout, so you can get out of the way.
            string who = WorkerDb.Get(Sim.State, WorkerDb.WorkerIdOf(e.PlayerId))?.Name ?? "A woodcutter";
            UI.Hud.Instance?.Callout($"{who}: TIMBER!", new Color("F2B544"), 1.2f);
        }
    }

    /// <summary>Who pushed a young tree over (set just before its CrushTreeCommand): its log won't collide with that vehicle.</summary>
    private PhysicsBody3D? _crusher;
    private Vector3 _crushDir;
    private static readonly CVar<float> LogWobble = new CVar<float>("tree.log_wobble", 0.6f, "How far a standing tree sways when a log hits it (deg per m/s of impact, for a 200 kg log and a 50 cm trunk)").WithRange(0f, 50f);

    /// <summary>Push over a young tree or shrub (a vehicle or a log hit it). <paramref name="worldDir"/> = which way it goes down.</summary>
    public void Crush(TreeView view, Vector3 worldDir, PhysicsBody3D? by, int playerId)
    {
        var local = view.GlobalBasis.Inverse() * worldDir;
        float angle = Mathf.Atan2(local.Z, local.X);
        // Knocked by a log, it hasn't been bent yet: start it on its way down instead of from upright.
        view.LeanAtLeast(worldDir, Mathf.DegToRad(25f));
        _crusher = by;
        _crushDir = worldDir;
        try
        {
            Sim.Execute(new CrushTreeCommand(view.TreeId, angle), playerId);
            Game.Instance.PumpSimEvents();
        }
        finally { _crusher = null; }
    }

    private void OnCrushed(TreeCrushed e)
    {
        var def = TreeSpeciesDb.Get(e.Species);
        var colors = TreeColors.For(def);
        var me = PlayerController.Local;
        var at = new Vector3(e.X, e.Y + (e.Flattened ? 0.7f : 1.2f), e.Z);
        // A run-over shrub ragdolls away and despawns (like a cut branch), instead of just vanishing.
        if (e.Flattened && _views.TryGetValue(e.TreeId, out var view) && IsInstanceValid(view))
        {
            var frame = view.GlobalTransform * new Transform3D(view.SwayBasis, Vector3.Zero);
            var dir = _crushDir.LengthSquared() > 1e-4f ? _crushDir.Normalized() : Vector3.Forward;
            if (FxManager.Instance is { } fx) fx.PlantDebris(view.DetachVisual(), frame, view.TrunkHeight, dir, _crusher);
        }
        if (me != null && me.GlobalPosition.DistanceTo(at) > CrewLeaves.Value) return;
        FxManager.Trace("crushed", at, $"{e.Species} #{e.TreeId} pushed over");
        FxManager.Instance?.Leaves(at, e.Flattened ? 0.5f : 0.6f, colors.Crown);
        FxManager.Instance?.BranchSnap(at);
        if (!e.Flattened) FxManager.Instance?.Crack(at);
    }

    private void OnPieceImpact(TreePiece piece, Vector3 point, float speed)
    {
        var tree = Data(piece.TreeId);
        if (tree == null) return;
        var colors = TreeColors.For(tree.SpeciesDef);
        float strength = Mathf.Clamp(speed / 8f, 0.15f, 1.5f);
        bool first = !piece.Landed && speed > 3f;

        // Hit a standing tree: it shakes (a big log harder than a small one).
        if (piece.LastImpactCollider is StaticBody3D body && body.GetParent() is TreeView hitTree && hitTree.Standing && IsInstanceValid(hitTree))
        {
            Vector3 push = new Vector3(piece.LastImpactVelocity.X, 0, piece.LastImpactVelocity.Z);
            if (push.LengthSquared() < 1e-4f) push = hitTree.GlobalPosition - piece.GlobalPosition;
            float heft = Mathf.Clamp(Mathf.Sqrt(piece.Mass / 200f), 0.3f, 3f);
            float deg = Mathf.Min(10f, speed * LogWobble.Value * heft / Mathf.Clamp(hitTree.BaseRadius / 0.25f, 0.5f, 3f));
            hitTree.WobbleDegrees(push.Normalized(), deg);
            if (deg > 3f)
                FxManager.Instance?.Leaves(hitTree.GlobalPosition + Vector3.Up * hitTree.TrunkHeight * 0.7f, Mathf.Max(0.8f, hitTree.TrunkHeight * 0.12f), hitTree.CrownColor, 0.15f, Mathf.Clamp(deg / 10f, 0.2f, 1f));
        }

        var (a, b) = piece.AxisWorld();
        FxManager.Instance?.Dust(first ? (a + b) * 0.5f : point, first ? (a - b).Length() * 0.5f : 0.5f, strength);
        FxManager.Instance?.Thud(point, strength);

        if (first)
        {
            piece.Landed = true;
            // The crown smashes into the ground: a big leaf burst (branches stay on for limbing).
            if (piece.HasBranches)
            {
                var crown = piece.FoliageCenterWorld();
                FxManager.Trace("crown impact", crown, $"{piece.Name} landed ({speed:0.0} m/s)");
                FxManager.Instance?.CrownImpact(crown, Game.Instance.Sim.World.Height(crown.X, crown.Z), tree.Height * 0.2f, strength, colors.Crown, colors.Bark);
            }
        }

        float shake = LandShake.Value * strength;
        CameraRig.ShakeAt(point, shake, LandShakeRadius.Value);
        var player = PlayerController.Local;
        if (player != null)
        {
            float falloff = 1f - Mathf.Clamp(player.GlobalPosition.DistanceTo(point) / LandShakeRadius.Value, 0f, 1f);
            if (falloff > 0.05f) Beaver.Input.Rumble.Play(0.2f * falloff, 0.9f * falloff * strength, 0.35f);
        }
    }

    // ------------------------------------------------------------------ bucking

    private void OnSplit(LogSplit e)
    {
        var tree = Data(e.TreeId);
        if (tree == null || !_pieces.Remove((e.TreeId, e.OldStart), out var old)) return;
        PieceRemoved?.Invoke(old);
        var spans = tree.Pieces.Where(p => !p.IsStump && p.Start >= e.OldStart && p.End <= e.OldEnd).ToList();
        foreach (var span in spans)
        {
            var piece = AddPiece(tree, span, old.GlobalTransform);
            piece.LinearVelocity = old.LinearVelocity;
            piece.AngularVelocity = old.AngularVelocity;
            piece.Landed = old.Landed;
            // Small pop apart so the split reads clearly.
            var (a, b) = piece.AxisWorld();
            var axis = (b - a).Normalized();
            piece.ApplyCentralImpulse(axis * (span.Start == e.OldStart ? -1f : 1f) * piece.Mass * 0.4f + Vector3.Up * piece.Mass * 0.6f);
        }
        if (old.Joint != null) old.Joint.QueueFree();
        old.QueueFree();
        var cutPoint = old.GlobalTransform * new Vector3(0, (e.CutBand + 0.5f) * TrunkGrid.DefaultBandHeight, 0);
        FxManager.Instance?.Chips(cutPoint, Vector3.Up, TreeColors.For(tree.SpeciesDef).Wood, TreeColors.For(tree.SpeciesDef).Bark, 1.4f);
        FxManager.Instance?.Crack(cutPoint);
        if (e.PlayerId == Simulation.LocalPlayerId) UI.Hud.Instance?.Callout("Bucked!", new Color("EBC98F"), 0.9f);
    }

    // ------------------------------------------------------------------ limbing

    private void OnBranchCut(BranchCut e)
    {
        var tree = Data(e.TreeId);
        if (tree == null || !_pieces.TryGetValue((e.TreeId, e.PieceStart), out var piece)) return;
        var branch = tree.AllBranches()[e.BranchIndex];
        var colors = TreeColors.For(tree.SpeciesDef);
        piece.RebuildBranches(tree);

        Vector3 basePoint = piece.GlobalTransform * BranchMeshBuilder.BasePoint(tree, branch);
        Vector3 foliage = piece.GlobalTransform * BranchMeshBuilder.FoliageCenter(tree, branch);
        Vector3 dirWorld = (piece.GlobalBasis * BranchMeshBuilder.Direction(branch)).Normalized();
        // Leaf bursts are for what you're watching. Branches the world snaps off (crushed under a log, poking into
        // the ground) and the crew's limbing far away used to puff leaves all over the map.
        bool world = e.PlayerId == Simulation.WorldPlayerId;
        float range = world ? WorldSnapLeaves.Value : WorkerDb.IsWorker(e.PlayerId) ? CrewLeaves.Value : float.MaxValue;
        var me = PlayerController.Local;
        bool show = me == null || me.GlobalPosition.DistanceTo(foliage) <= range;
        if (show && world)
        {
            // Several branches often snap at once: one puff per check is plenty.
            ulong frame = Engine.GetPhysicsFrames();
            if (_worldLeavesFrame == frame) show = false;
            _worldLeavesFrame = frame;
        }
        if (show)
        {
            FxManager.Trace("branch leaves", foliage, world ? $"{piece.Name}: branch snapped off by the world (crushed or buried)"
                : WorkerDb.IsWorker(e.PlayerId) ? $"{piece.Name}: a woodcutter limbed it" : $"{piece.Name}: player {e.PlayerId} limbed it");
            FxManager.Instance?.Leaves(foliage, branch.FoliageSize, colors.Crown);
        }
        if (world) return; // crushed under the log or buried: at most a leaf burst
        FxManager.Instance?.Chips(basePoint, dirWorld, colors.Wood, colors.Bark, 0.6f);
        FxManager.Instance?.BranchSnap(basePoint);
        if (BranchMeshBuilder.BuildSingle(tree, branch) is { } mesh)
            FxManager.Instance?.BranchDebris(mesh, new Transform3D(piece.GlobalBasis, basePoint), dirWorld, branch.Length, piece.LinearVelocity);
        piece.ApplyImpulse(-dirWorld * piece.Mass * 0.01f, basePoint - piece.GlobalPosition);
    }

    /// <summary>
    /// Branches crushed under a fallen tree break off (real trees do too). Otherwise they'd be
    /// buried and impossible to limb. Physics outcome → world command; in co-op only the host does this.
    /// </summary>
    private void OnPieceSettled(TreePiece piece)
    {
        var tree = Data(piece.TreeId);
        if (tree == null || SnapDown.Value > 1f) return;
        var crushed = tree.BranchesOn(piece.Span)
            .Where(b => !b.IsTop && (piece.GlobalBasis * BranchMeshBuilder.Direction(b)).Normalized().Dot(Vector3.Down) > SnapDown.Value)
            .Select(b => b.Index).ToList();
        Log.Debug($"Log {piece.Name} settled: {crushed.Count} crushed branches snap off");
        if (crushed.Count == 0) return;
        if (crushed.Count > 0) FxManager.Trace("(next: crushed)", piece.GlobalPosition, $"{piece.Name} settled, {crushed.Count} crushed");
        foreach (int index in crushed) Sim.Execute(new LimbCommand(tree.Id, index), Simulation.WorldPlayerId);
        Game.Instance.PumpSimEvents();
        FxManager.Instance?.BranchSnap(piece.FoliageCenterWorld());
    }

    private double _buryTimer;

    /// <summary>
    /// Any branch on a lying log that pokes into the terrain snaps off. Runs all the time (a few times
    /// a second), so it also covers slopes, logs that roll later and logs being dragged, not just the
    /// first time a tree comes to rest. Physics outcome → world command, like <see cref="OnPieceSettled"/>.
    /// </summary>
    public override void _PhysicsProcess(double delta)
    {
        if (Sim.State.Workers.Count > 0)
        {
            using var w = Profiler.Measure("Trees.WorkerLogs");
            FollowHauledLogs(delta);
            ReportWorkerLogPoses(delta);
        }
        if (!BurySnap.Value || _pieces.Count == 0) return;
        _buryTimer -= delta;
        if (_buryTimer > 0) return;
        _buryTimer = BuryInterval.Value;
        using var _ = Profiler.Measure("Trees.BuriedBranches");
        var world = Sim.World;
        List<(int Tree, int Branch, Vector3 At)>? snap = null;
        foreach (var piece in _pieces.Values)
        {
            if (piece.Joint != null || !piece.HasBranches || !IsInstanceValid(piece)) continue;
            var tree = Data(piece.TreeId);
            if (tree == null || tree.State != TreeState.Felled) continue;
            var xf = piece.GlobalTransform;
            foreach (var b in tree.BranchesOn(piece.Span))
                if (BuriedPoint(tree, b, xf, world) is { } at) (snap ??= new()).Add((tree.Id, b.Index, at));
        }
        if (snap == null) return;
        FxManager.Trace("(next: buried)", snap[0].At, $"{snap.Count} buried branch(es)");
        foreach (var (treeId, index, _) in snap) Sim.Execute(new LimbCommand(treeId, index), Simulation.WorldPlayerId);
        Game.Instance.PumpSimEvents();
        FxManager.Instance?.BranchSnap(snap[0].At);
        Log.Debug($"{snap.Count} buried branch(es) snapped off");
    }

    /// <summary>A point of the branch (wood or leaf tuft) that is in the ground, or null.</summary>
    private static Vector3? BuriedPoint(TreeData tree, Branch b, Transform3D xf, WorldMap world)
    {
        var basePoint = BranchMeshBuilder.BasePoint(tree, b);
        var dir = BranchMeshBuilder.Direction(b);
        float depth = BuryDepth.Value;
        // Along the wood (tips matter most), then the bottom of the leaf tuft.
        foreach (float t in stackalloc float[] { 0.35f, 0.65f, 0.92f })
        {
            var p = xf * (basePoint + dir * b.Length * t);
            if (world.Height(p.X, p.Z) - p.Y > depth) return p;
        }
        var tuft = xf * BranchMeshBuilder.FoliageCenter(tree, b);
        if (world.Height(tuft.X, tuft.Z) - (tuft.Y - b.FoliageSize * 0.5f) > b.FoliageSize * 0.6f + depth) return tuft;
        return null;
    }

    [ConCommand("tree.buried", "List branches on lying logs that are inside the ground right now (should be none)")]
    private static string BuriedCmd()
    {
        if (Instance == null) return "No tree manager.";
        var world = Game.Instance.Sim.World;
        var sb = new StringBuilder();
        int total = 0, branches = 0;
        foreach (var piece in Instance._pieces.Values)
        {
            var tree = Instance.Data(piece.TreeId);
            if (tree == null) continue;
            foreach (var b in tree.BranchesOn(piece.Span))
            {
                branches++;
                if (BuriedPoint(tree, b, piece.GlobalTransform, world) is not { } at) continue;
                total++;
                sb.AppendLine($"  {piece.Name} branch {b.Index} in the ground at {at.X:0.0}, {at.Y:0.0}, {at.Z:0.0}{(piece.Joint != null ? " (still hinged)" : "")}");
            }
        }
        return $"{total} buried of {branches} branches on {Instance._pieces.Count} logs\n{sb}".TrimEnd();
    }

    // ------------------------------------------------------------------ woodcutters' logs

    /// <summary>While a woodcutter hauls a log the sim moves it: the physics body turns kinematic and follows.</summary>
    private void OnHaulStarted(WorkerHaulStarted e)
    {
        if (PieceOf(e.TreeId, e.PieceStart) is not { } piece) return;
        piece.FreezeMode = RigidBody3D.FreezeModeEnum.Kinematic;
        piece.Freeze = true;
    }

    private void OnHaulEnded(WorkerHaulEnded e)
    {
        if (PieceOf(e.TreeId, e.PieceStart) is not { } piece || !IsInstanceValid(piece)) return;
        piece.Freeze = false;
        piece.Sleeping = false;
    }

    private void FollowHauledLogs(double delta)
    {
        float k = 1f - Mathf.Exp(-HaulSmoothing.Value * (float)delta);
        foreach (var piece in _pieces.Values)
        {
            if (!IsInstanceValid(piece)) continue;
            var span = Data(piece.TreeId)?.Pieces.Find(p => p.Start == piece.Span.Start && !p.IsStump);
            bool hauled = span is { HauledBy: not 0, Pose: not null };
            // Read from the state, not just the events, so a game loaded mid-haul follows too.
            if (hauled != piece.Freeze)
            {
                piece.FreezeMode = RigidBody3D.FreezeModeEnum.Kinematic;
                piece.Freeze = hauled;
                if (!hauled) piece.Sleeping = false;
            }
            if (!hauled) continue;
            var pose = span!.Pose!;
            var target = new Transform3D(new Basis(new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw)), new Vector3(pose.X, pose.Y, pose.Z));
            var current = piece.GlobalTransform;
            if (current.Origin.DistanceTo(target.Origin) > 6f) { piece.GlobalTransform = target; continue; }
            piece.GlobalTransform = current.InterpolateWith(target, k);
        }
    }

    private double _poseReportTimer;

    /// <summary>
    /// Woodcutters walk to where their logs really lie: logs they're working on report their pose to the sim
    /// once they've come to rest (physics outcome → world command; host-authoritative in co-op).
    /// </summary>
    private void ReportWorkerLogPoses(double delta)
    {
        _poseReportTimer -= delta;
        if (_poseReportTimer > 0) return;
        _poseReportTimer = 0.5;
        List<(int, int, LogPose)>? poses = null;
        foreach (var w in Sim.State.Workers)
        {
            if (w.PieceStart < 0 || PieceOf(w.TreeId, w.PieceStart) is not { } piece || !IsInstanceValid(piece)) continue;
            if (piece.Freeze || piece.Joint != null) continue;
            if (!piece.Sleeping && (piece.LinearVelocity.Length() > 0.4f || piece.AngularVelocity.Length() > 0.4f)) continue;
            var q = piece.GlobalBasis.GetRotationQuaternion();
            var o = piece.GlobalPosition;
            (poses ??= new()).Add((piece.TreeId, piece.Span.Start, new LogPose(o.X, o.Y, o.Z, q.X, q.Y, q.Z, q.W)));
        }
        if (poses != null) Sim.Execute(new SetLogPosesCommand(poses));
    }

    private void OnPieceLimbed(PieceLimbed e)
    {
        if (e.PlayerId == Simulation.LocalPlayerId) UI.Hud.Instance?.Callout("Limbed!", new Color("9BD46A"), 0.9f);
    }

    // ------------------------------------------------------------------ console

    /// <summary>A tree by id, or the nearest one (including untouched forest trees near you) for id -1.</summary>
    private static TreeData? Nearest(int id = -1)
    {
        var sim = Game.Instance.Sim;
        if (id != -1) return Instance?.Data(id) ?? sim.State.Trees.FirstOrDefault(t => t.Id == id);
        var p = PlayerController.Local?.GlobalPosition ?? Vector3.Zero;
        var all = Instance == null ? sim.State.Trees : sim.State.Trees.Concat(Instance._proxyData.Values);
        return all.OrderBy(t => new Vector3(t.X, t.Y, t.Z).DistanceSquaredTo(p)).FirstOrDefault();
    }

    [ConCommand("tree.measure", "Compare a tree's drawn trunk with the size the timber card shows (nearest if no id): tree.measure [id]")]
    private static string Measure(int id = -1)
    {
        var t = Nearest(id);
        if (t == null) return "No trees.";
        if (t.State != TreeState.Standing) return $"#{t.Id} is not standing.";
        var info = Beaver.Sim.Trees.LogInfo.For(t, new TrunkSpan(0, t.GridOrPristine().Bands));
        var view = Instance?.View(t.Id);
        if (view == null) return $"#{t.Id}: card {info.Length:0.00} m long, {info.Diameter:0.00} m across, {info.Mass:0} kg (not drawn as a full tree right now: walk closer)";
        if (view.DrawnTrunkSize() is not var (h, d))
            return $"#{t.Id}: card {info.Length:0.00} m × {info.Diameter:0.00} m ({info.Mass:0} kg)  |  drawn with the shared forest mesh at ×{view.SharedScale:0.00} (built from the same numbers; hit it once to compare its own mesh)";
        return $"#{t.Id} {t.Species}: card {info.Length:0.00} m × {info.Diameter:0.00} m ({info.Mass:0} kg)  |  drawn {h:0.00} m × {d:0.00} m  ({(Mathf.Abs(h - info.Length) < 0.05f && Mathf.Abs(d - info.Diameter) < 0.05f ? "match" : "MISMATCH")})";
    }

    [ConCommand("tree.face", "Walk up to a tree (nearest if no id) and aim at its trunk at chest height: tree.face [id] [distance]")]
    private static string Face(int id = -1, float distance = 1.3f)
    {
        var t = Nearest(id);
        var player = PlayerController.Local;
        if (t == null || player == null) return "No tree.";
        var basePos = new Vector3(t.X, t.Y, t.Z);
        var away = player.GlobalPosition with { Y = 0 } - basePos with { Y = 0 };
        away = away.LengthSquared() < 1e-4f ? Vector3.Back : away.Normalized();
        var stand = basePos + away * (t.BaseRadius + distance);
        stand.Y = Game.Instance.Sim.World.Height(stand.X, stand.Z) + 0.1f;
        player.GlobalPosition = stand;
        player.Velocity = Vector3.Zero;
        Beaver.Player.CameraRig.Current?.LookAtPoint(new Vector3(t.X, stand.Y + 1.0f, t.Z));
        return $"Facing tree #{t.Id} ({t.Species}, {t.Height:0.0} m, r {t.BaseRadius:0.00} m).";
    }

    [ConCommand("log.face", "Walk up beside the nearest log and aim at it: log.face [fraction along it from the butt, 0..1] [distance]")]
    private static string FaceLog(float fraction = 0.35f, float distance = 1.4f)
    {
        var player = PlayerController.Local;
        if (Instance == null || player == null) return "No player.";
        TreePiece? best = null;
        foreach (var piece in Instance._pieces.Values)
            if (IsInstanceValid(piece) && (best == null || piece.GlobalPosition.DistanceSquaredTo(player.GlobalPosition) < best.GlobalPosition.DistanceSquaredTo(player.GlobalPosition)))
                best = piece;
        if (best == null) return "No logs.";
        var (a, b) = best.AxisWorld();
        var point = a.Lerp(b, Mathf.Clamp(fraction, 0f, 1f));
        var axis = (b - a) with { Y = 0 };
        var side = axis.LengthSquared() < 1e-4f ? Vector3.Back : Vector3.Up.Cross(axis.Normalized());
        if (side.Dot(player.GlobalPosition - point) < 0) side = -side;
        var stand = point + side * (best.Radius + distance);
        stand.Y = Game.Instance.Sim.World.Height(stand.X, stand.Z) + 0.1f;
        player.GlobalPosition = stand;
        player.Velocity = Vector3.Zero;
        Beaver.Player.CameraRig.Current?.LookAtPoint(point);
        return $"Facing {best.Name} at {fraction:0.00} of its length.";
    }

    [ConCommand("tree.spawn", "Spawn a tree in front of the player: tree.spawn [species] [distance] [size: 0 = random, else 0..1 from the species' smallest to biggest]")]
    private static string Spawn(string species = "pine", float distance = 3f, float size = 0f)
    {
        if (!TreeSpeciesDb.Has(species)) return $"Unknown species '{species}'. Known: {string.Join(", ", TreeSpeciesDb.All.Select(s => s.Id))}";
        var player = PlayerController.Local ?? throw new InvalidOperationException("No player.");
        var forward = -player.Rig.YawBasis.Z;
        var pos = player.GlobalPosition + forward * distance;
        var cmd = SpawnTreeCommand.Random(species, pos.X, Game.Instance.Sim.World.Height(pos.X, pos.Z), pos.Z, new Random());
        if (size > 0f)
        {
            var def = TreeSpeciesDb.Get(species);
            float t = Mathf.Clamp(size, 0f, 1f);
            cmd = cmd with { Height = Mathf.Lerp(def.HeightMin, def.HeightMax, t), Radius = Mathf.Lerp(def.RadiusMin, def.RadiusMax, t) };
        }
        Game.Instance.Sim.Execute(cmd);
        Game.Instance.PumpSimEvents();
        return $"Spawned {species} ({cmd.Height:0.0} m tall, {cmd.Radius * 200:0} cm across).";
    }

    [ConCommand("tree.spawn_at", "Spawn a tree at a spot: tree.spawn_at <species> <x> <z> [size 0..1, 0 = random]")]
    private static string SpawnAt(string species, float x, float z, float size = 0f)
    {
        if (!TreeSpeciesDb.Has(species)) return $"Unknown species '{species}'. Known: {string.Join(", ", TreeSpeciesDb.All.Select(s => s.Id))}";
        var cmd = SpawnTreeCommand.Random(species, x, Game.Instance.Sim.World.Height(x, z), z, new Random());
        if (size > 0f)
        {
            var def = TreeSpeciesDb.Get(species);
            float t = Mathf.Clamp(size, 0f, 1f);
            cmd = cmd with { Height = Mathf.Lerp(def.HeightMin, def.HeightMax, t), Radius = Mathf.Lerp(def.RadiusMin, def.RadiusMax, t) };
        }
        Game.Instance.Sim.Execute(cmd);
        Game.Instance.PumpSimEvents();
        return $"Spawned {species} at ({x:0.0}, {z:0.0}), {cmd.Height:0.0} m tall, {cmd.Radius * 200:0} cm across.";
    }

    [ConCommand("tree.forest", "Spawn trees in a ring around the player: tree.forest [count] [radius]")]
    private static string Forest(int count = 14, float radius = 18f)
    {
        var center = PlayerController.Local?.GlobalPosition ?? Vector3.Zero;
        SpawnForest(center, count, radius, new Random());
        return $"Spawned {count} trees.";
    }

    private static readonly CVar<float> TreeSpacing = new CVar<float>("tree.spacing", 3.5f, "Minimum distance between spawned trees (m)").WithRange(0.5f, 50f);

    /// <summary>Scatters trees around <paramref name="center"/>, keeping spacing and a clear area at the center.</summary>
    public static void SpawnForest(Vector3 center, int count, float radius, Random rng, float clearRadius = 5f, Vector2? avoid = null, float avoidRadius = 0f)
    {
        var species = TreeSpeciesDb.All.Select(s => s.Id).ToArray();
        if (species.Length == 0) return;
        var existing = Game.Instance.Sim.State.Trees.Select(t => new Vector2(t.X, t.Z)).ToList();
        float spacing = TreeSpacing.Value;
        int placed = 0;
        for (int attempt = 0; attempt < count * 30 && placed < count; attempt++)
        {
            float angle = (float)(rng.NextDouble() * Math.Tau);
            float dist = clearRadius + (float)Math.Sqrt(rng.NextDouble()) * Math.Max(0.1f, radius - clearRadius);
            var pos = center + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * dist;
            var p2 = new Vector2(pos.X, pos.Z);
            if (existing.Any(e => e.DistanceTo(p2) < spacing)) continue;
            if (avoid is { } av && av.DistanceTo(p2) < avoidRadius) continue;
            existing.Add(p2);
            Game.Instance.Sim.Execute(SpawnTreeCommand.Random(species[placed % species.Length], pos.X, Game.Instance.Sim.World.Height(pos.X, pos.Z), pos.Z, rng));
            placed++;
        }
        Game.Instance.PumpSimEvents();
    }

    [ConCommand("tree.clear", "Remove all trees")]
    private static void Clear()
    {
        Game.Instance.Sim.Execute(new ClearTreesCommand());
        Game.Instance.PumpSimEvents();
    }

    [ConCommand("tree.reset", "Clear trees and spawn a fresh forest around the player")]
    private static string ResetForest()
    {
        Clear();
        return Forest();
    }

    [ConCommand("tree.list", "List trees")]
    private static string List()
    {
        var trees = Game.Instance.Sim.State.Trees;
        if (trees.Count == 0) return "No trees.";
        return string.Join("\n", trees.Select(t => $"  #{t.Id,-4} {t.Species,-6} {t.State,-8} h={t.Height:0.0}m r={t.BaseRadius:0.00}m hits={t.Hits} pieces={t.Pieces.Count} at ({t.X:0.0}, {t.Z:0.0})"));
    }

    [ConCommand("tree.info", "Details of a tree (nearest if no id): tree.info [id]")]
    private static string Info(int id = -1)
    {
        var t = Nearest(id);
        if (t == null) return "No trees.";
        var sb = new StringBuilder($"#{t.Id} {t.Species} {t.State}  height {t.Height:0.00}m  radius {t.BaseRadius:0.00}m  hits {t.Hits}\n");
        if (t.Grid is { } g)
        {
            var (band, frac) = g.Weakest(0, g.Bands);
            sb.Append($"weakest band {band} ({band * g.BandHeight:0.00}m): {frac:P0} wood left (falls below {ChopRules.FellThreshold.Value:P0})\n");
        }
        else sb.Append("untouched\n");
        sb.Append($"branches {t.AllBranches().Count - t.CutBranches.Count}/{t.AllBranches().Count} left\n");
        sb.Append($"face notch {(t.FaceAngle is float f ? $"{Mathf.RadToDeg(f):0}°" : "none")}\n");
        sb.Append("pieces: " + string.Join(", ", t.Pieces.Select(p => $"[{p.Start}-{p.End}{(p.IsStump ? " stump" : "")}]")));
        return sb.ToString();
    }

    [ConCommand("tree.fell", "Fell a tree instantly, away from the player (nearest if no id)")]
    private static string FellCmd(int id = -1)
    {
        var t = Nearest(id);
        if (t == null || t.State != TreeState.Standing) return "No standing tree.";
        var player = PlayerController.Local;
        float angle = 0;
        if (player != null)
        {
            var away = (new Vector3(t.X, 0, t.Z) - player.GlobalPosition with { Y = 0 }).Normalized();
            var local = new Basis(Vector3.Up, t.Yaw).Inverse() * away;
            angle = Mathf.Atan2(local.Z, local.X);
        }
        Game.Instance.Sim.Execute(new ForceFellCommand(t.Id, 0.6f, angle));
        Game.Instance.PumpSimEvents();
        return $"Felled #{t.Id}.";
    }

    [ConCommand("tree.limb", "Cut branches off the nearest felled tree: tree.limb [count] [id] (count 0 = all)")]
    private static string LimbCmd(int count = 0, int id = -1)
    {
        var sim = Game.Instance.Sim;
        TreeData? t;
        if (id >= 0) t = sim.State.Trees.FirstOrDefault(x => x.Id == id);
        else
        {
            var p = PlayerController.Local?.GlobalPosition ?? Vector3.Zero;
            t = sim.State.Trees.Where(x => x.State == TreeState.Felled && x.CutBranches.Count < x.AllBranches().Count)
                .OrderBy(x => new Vector3(x.X, x.Y, x.Z).DistanceSquaredTo(p)).FirstOrDefault();
        }
        if (t == null || t.State != TreeState.Felled) return "No felled tree with branches.";
        int cut = 0;
        foreach (var b in t.AllBranches())
        {
            if (count > 0 && cut >= count) break;
            if (t.IsBranchCut(b.Index)) continue;
            sim.Execute(new LimbCommand(t.Id, b.Index), Simulation.LocalPlayerId);
            cut++;
        }
        Game.Instance.PumpSimEvents();
        return $"Cut {cut} branches off #{t.Id} ({t.AllBranches().Count - t.CutBranches.Count} left).";
    }

    [ConCommand("tree.logs", "List physical log pieces (position, mass)")]
    private static string Logs()
    {
        if (Instance == null) return "No tree manager.";
        var sb = new System.Text.StringBuilder($"{Instance._pieces.Count} log pieces, {Instance._views.Count} trees/stumps, {TreePiece.Rescues} logs lifted out of the ground so far.");
        foreach (var piece in Instance._pieces.Values)
        {
            var p = piece.GlobalPosition;
            var data = Instance.Data(piece.TreeId);
            int branches = data?.BranchesOn(piece.Span).Count() ?? 0;
            var (a, b) = piece.AxisWorld();
            sb.Append($"\n  {piece.Name}: butt ({a.X:0.0}, {a.Y:0.0}, {a.Z:0.0}) top ({b.X:0.0}, {b.Y:0.0}, {b.Z:0.0}) {piece.Mass:0} kg, {branches} branches{(piece.Sleeping ? " sleeping" : "")}{(piece.Joint != null ? " hinged" : "")}");
        }
        return sb.ToString();
    }
}
