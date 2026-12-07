using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Beaver.Sim.Trees;
using Beaver.Sim.World;

namespace Beaver.Sim;

/// <summary>
/// Runs every woodcutter: find the nearest untouched forest tree to the log yard, notch it on the
/// fall side and back-cut it so it falls away from the yard, limb the log branch by branch, then
/// either drag it to the yard and sell it or leave it there. Work goes through the same commands
/// as the player's (ChopCommand, LimbCommand, SellLogCommand) with the worker's own player id.
/// Logs lying in the world are physics on the display side; their poses come back through
/// SetLogPosesCommand. While a worker hauls a log the sim owns its pose (the display follows it).
/// </summary>
public sealed class WorkerSystem : ISimSystem
{
    public string Name => "Workers";

    private static WorkerSettings S => WorkerDb.Settings;
    private static float Band => TrunkGrid.DefaultBandHeight;

    public void Tick(SimContext ctx, double dt)
    {
        var state = ctx.State;
        if (state.Workers.Count == 0) return;
        dt *= WorkerDb.Speed.Value;
        foreach (var w in state.Workers.ToList())
        {
            w.TaskTime += dt;
            try { Step(ctx, w, dt); }
            finally { ctx.PlayerId = -1; }
        }
    }

    private static void Step(SimContext ctx, Worker w, double dt)
    {
        var state = ctx.State;
        switch (w.Task)
        {
            case WorkerTask.Unpaid:
                {
                    var (hx, hz) = WorkerDb.Home(ctx.World);
                    MoveTo(ctx, w, hx + (w.Id % 3 - 1) * 0.8f, hz, S.WalkSpeed, dt); // wait at the bunkhouse
                }
                if (state.Money >= S.WagePerDay && Economy.TrySpend(ctx, S.WagePerDay, "wages"))
                {
                    Reset(w);
                    ctx.Emit(new WorkerBackToWork(w.Id, S.WagePerDay));
                }
                return;

            case WorkerTask.Idle:
                w.Timer -= dt;
                if (w.Timer > 0) return;
                if (FindTree(ctx, w) is not { } t) { w.Timer = 5; return; } // nothing in reach: look again soon
                var p = ctx.World.Params;
                w.TreeId = TreeClaims.VirtualId(t.SourceId);
                w.TreeSource = t.SourceId;
                w.FallDir = MathF.Atan2(t.Z - p.YardZ, t.X - p.YardX); // fall away from the yard
                SetTask(w, WorkerTask.ToTree);
                return;

            case WorkerTask.ToTree:
            case WorkerTask.Chopping:
                Chop(ctx, w, dt);
                return;

            case WorkerTask.Waiting:
                Wait(ctx, w, dt);
                return;

            case WorkerTask.ToLog:
            case WorkerTask.Limbing:
                Limb(ctx, w, dt);
                return;

            case WorkerTask.ToButt:
            case WorkerTask.Hauling:
                Haul(ctx, w, dt);
                return;
        }
    }

    // ------------------------------------------------------------------ chopping

    /// <summary>Tree-local hit angle for a world direction (TreeView rotates by Yaw around Y).</summary>
    private static float LocalAngle(TreeData tree, float worldAngle) => worldAngle + tree.Yaw;

    private static (float X, float Z, float R) TreeSpot(SimContext ctx, Worker w)
    {
        // Before the first hit the tree is only generated data.
        var tree = TreeClaims.IsVirtual(w.TreeId) ? null : ctx.State.Trees.Find(t => t.Id == w.TreeId);
        if (tree != null) return (tree.X, tree.Z, tree.BaseRadius);
        var gen = ctx.World.Forest.Get(w.TreeSource);
        if (gen is not { } g) return (w.X, w.Z, 0.3f);
        var (_, r) = ForestGen.BaseSize(TreeSpeciesDb.Get(g.Species));
        return (g.X, g.Z, r * g.Scale);
    }

    private static void Chop(SimContext ctx, Worker w, double dt)
    {
        var existing = TreeClaims.IsVirtual(w.TreeId) ? null : ctx.State.Trees.Find(t => t.Id == w.TreeId);
        if (!TreeClaims.IsVirtual(w.TreeId) && (existing == null || existing.State != TreeState.Standing))
        {
            Reset(w); // someone else felled or removed it
            return;
        }
        // Notch from the fall side, then back-cut from the other side so it falls away from you.
        bool backCut = existing?.FaceAngle != null;
        var (tx, tz, r) = TreeSpot(ctx, w);
        float side = backCut ? -1f : 1f;
        float sx = tx + MathF.Cos(w.FallDir) * (r + 0.85f) * side, sz = tz + MathF.Sin(w.FallDir) * (r + 0.85f) * side;
        if (!MoveTo(ctx, w, sx, sz, S.WalkSpeed, dt))
        {
            if (w.Task != WorkerTask.ToTree) SetTask(w, WorkerTask.ToTree);
            if (w.TaskTime > 120) Reset(w); // can't get there
            return;
        }
        Face(w, tx, tz);
        if (w.Task != WorkerTask.Chopping) { SetTask(w, WorkerTask.Chopping); w.Timer = S.HitInterval; }
        w.Timer -= dt;
        if (w.Timer > 0) return;
        w.Timer += S.HitInterval;

        ctx.PlayerId = WorkerDb.PlayerIdOf(w.Id);
        var tree = TreeClaims.Resolve(ctx, w.TreeId);
        if (tree == null) { Reset(w); return; }
        w.TreeId = tree.Id;
        float angle = LocalAngle(tree, w.FallDir) + (backCut ? MathF.PI : 0f);
        new ChopCommand(tree.Id, S.ChopHeight, angle, S.HitPower).Execute(ctx);
        if (tree.State != TreeState.Felled) return;

        w.TreesFelled++;
        var log = tree.Pieces.FirstOrDefault(p => !p.IsStump);
        if (log == null) { Reset(w); return; }
        w.PieceStart = log.Start;
        log.Pose = null; // the display reports where it lands
        SetTask(w, WorkerTask.Waiting);
        w.Timer = S.FellWait;
    }

    private static void Wait(SimContext ctx, Worker w, double dt)
    {
        var (tree, piece) = Piece(ctx, w);
        if (tree == null || piece == null) { Reset(w); return; }
        w.Timer -= dt;
        if (w.Timer > 0) return;
        // No physics reported a pose (headless tests, or the log never settled): assume it lies where it fell.
        if (piece.Pose == null && w.TaskTime > S.FellWait + 6) piece.Pose = FallenPose(ctx.World, tree, piece, w.FallDir);
        if (piece.Pose != null) SetTask(w, WorkerTask.ToLog);
    }

    // ------------------------------------------------------------------ limbing

    private static void Limb(SimContext ctx, Worker w, double dt)
    {
        var (tree, piece) = Piece(ctx, w);
        if (tree == null || piece?.Pose == null) { Reset(w); return; }
        var branch = tree.BranchesOn(piece).OrderBy(b => b.Band).Select(b => (Branch?)b).FirstOrDefault();
        if (branch is not { } b)
        {
            if (w.Haul) SetTask(w, WorkerTask.ToButt);
            else Reset(w); // done: the log stays here, limbed
            return;
        }
        var (butt, tail) = Ends(tree, piece);
        var axis = Vector3.Normalize(tail - butt);
        var at = butt + axis * ((Math.Clamp(b.Band, piece.Start, piece.End) - piece.Start) * Band);
        // Stand beside the log on the side you're already on.
        var flat = Vector3.Normalize(new Vector3(axis.X, 0, axis.Z) + new Vector3(1e-4f, 0, 0));
        var perp = new Vector3(-flat.Z, 0, flat.X);
        float sideSign = Vector3.Dot(new Vector3(w.X - at.X, 0, w.Z - at.Z), perp) >= 0 ? 1 : -1;
        float off = tree.EnsureGrid().OriginalRadius(b.Band) + 0.8f;
        float sx = at.X + perp.X * off * sideSign, sz = at.Z + perp.Z * off * sideSign;
        if (!MoveTo(ctx, w, sx, sz, S.WalkSpeed, dt, arrive: 0.35f))
        {
            if (w.Task != WorkerTask.ToLog) SetTask(w, WorkerTask.ToLog);
            if (w.TaskTime > 120) Reset(w);
            return;
        }
        Face(w, at.X, at.Z);
        if (w.Task != WorkerTask.Limbing) { SetTask(w, WorkerTask.Limbing); w.Timer = S.LimbInterval; }
        w.Timer -= dt;
        if (w.Timer > 0) return;
        w.Timer = S.LimbInterval;
        ctx.PlayerId = WorkerDb.PlayerIdOf(w.Id);
        new LimbCommand(tree.Id, b.Index).Execute(ctx);
    }

    // ------------------------------------------------------------------ hauling

    private static void Haul(SimContext ctx, Worker w, double dt)
    {
        var (tree, piece) = Piece(ctx, w);
        if (tree == null || piece?.Pose == null) { Reset(w); return; }
        var world = ctx.World;
        var (butt, tail) = Ends(tree, piece);

        if (w.Task == WorkerTask.ToButt)
        {
            var away = Vector3.Normalize(new Vector3(butt.X - tail.X, 0, butt.Z - tail.Z) + new Vector3(1e-4f, 0, 0));
            float sx = butt.X + away.X * 0.9f, sz = butt.Z + away.Z * 0.9f;
            if (!MoveTo(ctx, w, sx, sz, S.WalkSpeed, dt))
            {
                if (w.TaskTime > 120) Reset(w);
                return;
            }
            piece.HauledBy = w.Id;
            w.TailX = tail.X;
            w.TailZ = tail.Z;
            SetTask(w, WorkerTask.Hauling);
            ctx.Emit(new WorkerHaulStarted(w.Id, tree.Id, piece.Start));
            return;
        }

        if (piece.HauledBy != w.Id) { Reset(w); return; } // somebody took it
        var p = world.Params;
        bool there = MoveTo(ctx, w, p.YardX, p.YardZ, S.HaulSpeed, dt, arrive: S.SellDistance);

        // The log follows like on a rope: the butt stays just behind you, the rest trails behind the butt.
        var me = new Vector3(w.X, 0, w.Z);
        var toButt = new Vector3(butt.X, 0, butt.Z) - me;
        var b2 = me + (toButt.LengthSquared() > 1e-4f ? Vector3.Normalize(toButt) : -Forward(w)) * 0.9f;
        float length = (piece.End - piece.Start) * Band;
        var toTail = new Vector3(w.TailX, 0, w.TailZ) - b2;
        var t2 = b2 + (toTail.LengthSquared() > 1e-4f ? Vector3.Normalize(toTail) : -Forward(w)) * length;
        w.TailX = t2.X;
        w.TailZ = t2.Z;
        var grid = tree.EnsureGrid();
        b2.Y = world.Height(b2.X, b2.Z) + grid.OriginalRadius(piece.Start);
        t2.Y = world.Height(t2.X, t2.Z) + grid.OriginalRadius(Math.Max(piece.Start, piece.End - 1));
        piece.Pose = PoseFromEnds(b2, t2, piece);

        if (!there)
        {
            if (w.TaskTime > 600) { StopHauling(ctx, w); Reset(w); } // stuck for 10 minutes: give up
            return;
        }
        ctx.PlayerId = WorkerDb.PlayerIdOf(w.Id);
        double before = ctx.State.Money;
        int start = piece.Start, treeId = tree.Id;
        piece.HauledBy = 0;
        new SellLogCommand(treeId, start).Execute(ctx);
        w.Earned += Math.Max(0, ctx.State.Money - before);
        w.LogsHauled++;
        ctx.Emit(new WorkerHaulEnded(w.Id, treeId, start));
        Reset(w);
    }

    /// <summary>Let go of a log being hauled (fired, unpaid, hauling switched off). It drops where it is.</summary>
    public static void StopHauling(SimContext ctx, Worker w)
    {
        if (w.PieceStart < 0) return;
        var tree = ctx.State.Trees.Find(t => t.Id == w.TreeId);
        var piece = tree?.Pieces.Find(p => p.Start == w.PieceStart && !p.IsStump);
        if (tree == null || piece == null || piece.HauledBy != w.Id) return;
        piece.HauledBy = 0;
        ctx.Emit(new WorkerHaulEnded(w.Id, tree.Id, piece.Start));
    }

    // ------------------------------------------------------------------ wages

    /// <summary>Start of a day: pay every working woodcutter; the ones you can't pay stop until you can.</summary>
    public static void PayDay(SimContext ctx)
    {
        var state = ctx.State;
        if (state.Workers.Count == 0) return;
        double total = 0;
        int paid = 0, unpaid = 0;
        foreach (var w in state.Workers.OrderBy(w => w.Id))
        {
            if (w.Task == WorkerTask.Unpaid) { unpaid++; continue; } // still owed from before: nothing more piles up
            if (Economy.TrySpend(ctx, S.WagePerDay, "wages")) { total += S.WagePerDay; paid++; continue; }
            StopHauling(ctx, w);
            Reset(w);
            w.Task = WorkerTask.Unpaid;
            unpaid++;
            ctx.Emit(new WorkerUnpaid(w.Id));
        }
        ctx.Emit(new WagesPaid(state.Day, total, paid, unpaid));
    }

    // ------------------------------------------------------------------ finding trees

    /// <summary>
    /// The untouched forest tree nearest the log yard (short hauls first) that no other worker has
    /// picked, within <see cref="WorkerSettings.SearchRadius"/>. Trees anyone has touched are left alone.
    /// </summary>
    public static ForestTree? FindTree(SimContext ctx, Worker w)
    {
        var state = ctx.State;
        var world = ctx.World;
        var forest = world.Forest;
        float yx = world.Params.YardX, yz = world.Params.YardZ, radius = S.SearchRadius;
        var reserved = state.Workers.Where(o => o != w && o.TreeSource >= 0).Select(o => o.TreeSource).ToHashSet();

        var (cx0, cz0) = forest.ChunkAt(yx - radius, yz - radius);
        var (cx1, cz1) = forest.ChunkAt(yx + radius, yz + radius);
        float size = forest.ChunkSize, origin = world.Origin;
        var chunks = new List<(int Cx, int Cz, float Min)>();
        for (int cz = cz0; cz <= cz1; cz++)
        for (int cx = cx0; cx <= cx1; cx++)
        {
            if (!forest.ValidChunk(cx, cz)) continue;
            float minX = origin + cx * size, minZ = origin + cz * size;
            float dx = MathF.Max(0, MathF.Max(minX - yx, yx - (minX + size)));
            float dz = MathF.Max(0, MathF.Max(minZ - yz, yz - (minZ + size)));
            float d = MathF.Sqrt(dx * dx + dz * dz);
            if (d <= radius) chunks.Add((cx, cz, d));
        }

        ForestTree? best = null;
        float bestD = float.MaxValue;
        foreach (var (cx, cz, min) in chunks.OrderBy(c => c.Min))
        {
            if (min > bestD) break; // every later chunk is further away than what we have
            foreach (var t in forest.TreesInChunk(cx, cz))
            {
                if (state.ClaimedSources.Contains(t.SourceId) || reserved.Contains(t.SourceId)) continue;
                if (!TreeSpeciesDb.Get(t.Species).IsCanopy) continue; // woodcutters fell timber, not saplings and shrubs
                float d = MathF.Sqrt((t.X - yx) * (t.X - yx) + (t.Z - yz) * (t.Z - yz));
                if (d > radius || d >= bestD) continue;
                if (world.Slope(t.X, t.Z) > S.MaxSlope) continue;
                best = t;
                bestD = d;
            }
        }
        return best;
    }

    // ------------------------------------------------------------------ helpers

    public static void Reset(Worker w)
    {
        w.Task = WorkerTask.Idle;
        w.TreeId = 0;
        w.TreeSource = -1;
        w.PieceStart = -1;
        w.Timer = 0;
        w.TaskTime = 0;
    }

    private static void SetTask(Worker w, WorkerTask task)
    {
        w.Task = task;
        w.TaskTime = 0;
    }

    private static (TreeData? Tree, TrunkSpan? Piece) Piece(SimContext ctx, Worker w)
    {
        var tree = ctx.State.Trees.Find(t => t.Id == w.TreeId);
        return (tree, tree?.Pieces.Find(p => p.Start == w.PieceStart && !p.IsStump));
    }

    private static Vector3 Forward(Worker w) => new(MathF.Cos(w.Facing), 0, MathF.Sin(w.Facing));

    private static void Face(Worker w, float x, float z)
    {
        if (MathF.Abs(x - w.X) + MathF.Abs(z - w.Z) > 0.01f) w.Facing = MathF.Atan2(z - w.Z, x - w.X);
    }

    /// <summary>Walks straight toward a spot. True once within <paramref name="arrive"/> metres.</summary>
    private static bool MoveTo(SimContext ctx, Worker w, float x, float z, float speed, double dt, float arrive = 0.25f)
    {
        float dx = x - w.X, dz = z - w.Z;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        if (dist <= arrive) return true;
        float step = MathF.Min(dist, speed * (float)dt);
        w.X += dx / dist * step;
        w.Z += dz / dist * step;
        w.Facing = MathF.Atan2(dz, dx);
        return dist - step <= arrive;
    }

    /// <summary>World positions of a lying log's two ends (butt = its lowest band).</summary>
    public static (Vector3 Butt, Vector3 Tail) Ends(TreeData tree, TrunkSpan piece)
    {
        var pose = piece.Pose!;
        var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        var o = new Vector3(pose.X, pose.Y, pose.Z);
        var axis = Vector3.Transform(Vector3.UnitY, q);
        return (o + axis * (piece.Start * Band), o + axis * (piece.End * Band));
    }

    /// <summary>A log frame whose axis runs from <paramref name="butt"/> to <paramref name="tail"/>.</summary>
    public static LogPose PoseFromEnds(Vector3 butt, Vector3 tail, TrunkSpan piece)
    {
        var axis = Vector3.Normalize(tail - butt);
        var cross = Vector3.Cross(Vector3.UnitY, axis);
        float dot = Math.Clamp(Vector3.Dot(Vector3.UnitY, axis), -1f, 1f);
        var q = cross.LengthSquared() < 1e-8f
            ? (dot > 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI))
            : Quaternion.CreateFromAxisAngle(Vector3.Normalize(cross), MathF.Acos(dot));
        var o = butt - axis * (piece.Start * Band);
        return new LogPose(o.X, o.Y, o.Z, q.X, q.Y, q.Z, q.W);
    }

    /// <summary>Where a felled log would lie if nothing else happened: flat on the ground in the fall direction.</summary>
    public static LogPose FallenPose(WorldMap world, TreeData tree, TrunkSpan piece, float fallDir)
    {
        var dir = new Vector3(MathF.Cos(fallDir), 0, MathF.Sin(fallDir));
        var grid = tree.EnsureGrid();
        var butt = new Vector3(tree.X, 0, tree.Z) + dir * (grid.OriginalRadius(0) + 0.2f);
        var tail = butt + dir * ((piece.End - piece.Start) * Band);
        butt.Y = world.Height(butt.X, butt.Z) + grid.OriginalRadius(piece.Start);
        tail.Y = world.Height(tail.X, tail.Z) + grid.OriginalRadius(Math.Max(piece.Start, piece.End - 1));
        return PoseFromEnds(butt, tail, piece);
    }
}
