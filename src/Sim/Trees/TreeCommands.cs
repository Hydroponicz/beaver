using System.Collections.Generic;
using System;
using System.Linq;
using Beaver.Sim.World;

namespace Beaver.Sim.Trees;

public sealed record SpawnTreeCommand(string Species, float X, float Y, float Z, float Yaw, float Height, float Radius, int Seed) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var s = ctx.State;
        var tree = new TreeData
        {
            Id = s.NextTreeId++, Species = Species, X = X, Y = Y, Z = Z, Yaw = Yaw,
            Height = Height, BaseRadius = Radius, Seed = Seed,
        };
        int bands = (int)MathF.Ceiling(Height / TrunkGrid.DefaultBandHeight);
        tree.Pieces.Add(new TrunkSpan(0, bands));
        s.Trees.Add(tree);
        ctx.Emit(new TreeSpawned(tree.Id));
    }

    /// <summary>Random tree of a species using its size ranges.</summary>
    public static SpawnTreeCommand Random(string species, float x, float y, float z, Random rng)
    {
        var def = TreeSpeciesDb.Get(species);
        float h = def.HeightMin + (float)rng.NextDouble() * (def.HeightMax - def.HeightMin);
        float r = def.RadiusMin + (float)rng.NextDouble() * (def.RadiusMax - def.RadiusMin);
        return new SpawnTreeCommand(species, x, y, z, (float)(rng.NextDouble() * Math.Tau), h, r, rng.Next());
    }
}

public sealed record RemoveTreeCommand(int TreeId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        if (ctx.State.Trees.RemoveAll(t => t.Id == TreeId) > 0) ctx.Emit(new TreeRemoved(TreeId));
    }
}

public sealed record ClearTreesCommand : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        ctx.State.Trees.Clear();
        ctx.Emit(new TreesCleared());
    }
}

/// <summary>
/// One tool hit on a tree. Height/Angle are tree-local (see <see cref="TrunkGrid"/>).
/// Power scales the bite (1 = basic axe swing). Saw = a chainsaw pass: a thin kerf instead of a V notch
/// (the saw sends many small passes per second).
/// </summary>
public sealed record ChopCommand(int TreeId, float Height, float Angle, float Power = 1f, bool Saw = false) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var tree = TreeClaims.Resolve(ctx, TreeId);
        if (tree == null) return;
        var grid = tree.EnsureGrid();
        int band = grid.BandAt(Height);
        var piece = tree.PieceAt(band);
        if (piece == null) return; // hit the gap where the tree was cut through

        // Skill rewards: hitting into your notch (clean) or opposite it (back cut) bites deeper.
        var quality = ClassifyHit(grid, band, Angle);
        float bonus = quality switch
        {
            HitQuality.Clean => ChopRules.CleanBonus.Value * (float)SkillDb.Mult(ctx.State, "clean_bonus"),
            HitQuality.BackCut => ChopRules.BackCutBonus.Value * (float)SkillDb.Mult(ctx.State, "backcut_bonus"),
            _ => 1f,
        };
        float bite = ChopRules.Bite.Value * Power / Math.Max(0.1f, tree.SpeciesDef.Hardness) * bonus;

        float removed = Saw
            ? grid.Chop(Height, Angle, bite, ChopRules.SawKerf.Value, ChopRules.SawWiden.Value)
            : grid.Chop(Height, Angle, bite, ChopRules.NotchHalfHeight.Value, ChopRules.NotchWiden.Value);
        tree.Hits++;

        if (tree.State == TreeState.Standing && tree.FaceAngle == null
            && grid.DepthAt(band, Angle) >= grid.OriginalRadius(band) * ChopRules.FaceNotchDepth.Value)
        {
            tree.FaceAngle = Angle;
            ctx.Emit(new FaceNotched(TreeId, Angle, ctx.PlayerId));
        }

        // Logs can only split away from their ends (leftover felling notches don't count).
        int min = ChopRules.MinLogBands.Value;
        var (weakBand, fraction) = tree.State == TreeState.Standing
            ? grid.Weakest(0, grid.Bands)
            : piece.IsStump ? grid.Weakest(piece.Start, piece.End) : grid.Weakest(piece.Start + min, piece.End - min);

        ctx.Emit(new TreeHit(TreeId, piece.Start, Height, Angle, removed, quality, fraction, ctx.PlayerId, Saw));

        if (tree.State == TreeState.Standing)
        {
            // Felling from the opposite side of your notch is proper technique, whichever rule triggers first.
            bool fromBack = tree.FaceAngle is float face
                && MathF.Abs(MathF.IEEERemainder(Angle - face, MathF.Tau)) >= ChopRules.BackCutAngle.Value * MathF.PI / 180f;
            if (fraction < ChopRules.FellThreshold.Value && weakBand >= 0) Fell(ctx, tree, weakBand, tree.FaceAngle ?? Angle, directed: fromBack);
            else if (IsHingeReleased(tree, grid, band)) Fell(ctx, tree, band, tree.FaceAngle!.Value, directed: true);
        }
        else if (!piece.IsStump && weakBand >= 0 && fraction < ChopRules.BuckThreshold.Value)
        {
            if (weakBand - piece.Start >= min && piece.End - (weakBand + 1) >= min)
            {
                int oldStart = piece.Start, oldEnd = piece.End;
                tree.Pieces.Remove(piece);
                tree.Pieces.Add(new TrunkSpan(oldStart, weakBand));
                tree.Pieces.Add(new TrunkSpan(weakBand + 1, oldEnd));
                ctx.Emit(new LogSplit(TreeId, oldStart, oldEnd, weakBand, ctx.PlayerId));
            }
        }
    }

    /// <summary>Proper technique: a face notch plus a deep enough back cut near it releases the tree.</summary>
    private static bool IsHingeReleased(TreeData tree, TrunkGrid grid, int band)
    {
        if (tree.FaceAngle is not float face) return false;
        float back = face + MathF.PI;
        float faceDepth = 0, backDepth = 0, orig = grid.OriginalRadius(band);
        for (int b = Math.Max(0, band - 6); b <= Math.Min(grid.Bands - 1, band + 6); b++)
        {
            faceDepth = MathF.Max(faceDepth, grid.DepthAt(b, face));
            backDepth = MathF.Max(backDepth, grid.DepthAt(b, back));
        }
        return faceDepth >= orig * ChopRules.FaceNotchDepth.Value && backDepth >= orig * ChopRules.BackCutFellDepth.Value;
    }

    /// <summary>Compares the hit with the deepest existing cut near this height.</summary>
    private static HitQuality ClassifyHit(TrunkGrid grid, int band, float angle)
    {
        // Look a few bands around the hit: a back cut is usually a little above/below the notch.
        float bestDepth = 0, bestAngle = angle;
        for (int b = Math.Max(0, band - 4); b <= Math.Min(grid.Bands - 1, band + 4); b++)
        {
            float orig = grid.OriginalRadius(b);
            for (int s = 0; s < grid.Sectors; s++)
            {
                float d = orig - grid.Get(b, s);
                if (d > bestDepth) { bestDepth = d; bestAngle = grid.SectorAngle(s); }
            }
        }
        if (bestDepth < 0.01f) return HitQuality.Normal;
        float diff = MathF.Abs(MathF.IEEERemainder(angle - bestAngle, MathF.Tau));
        if (diff <= ChopRules.CleanAngleTolerance.Value * MathF.PI / 180f && grid.DepthAt(band, angle) > 0.005f) return HitQuality.Clean;
        if (diff >= ChopRules.BackCutAngle.Value * MathF.PI / 180f) return HitQuality.BackCut;
        return HitQuality.Normal;
    }

    internal static void Fell(SimContext ctx, TreeData tree, int band, float fallAngle, bool directed)
    {
        int bands = tree.EnsureGrid().Bands;
        tree.State = TreeState.Felled;
        tree.FelledBy = ctx.PlayerId;
        tree.FellBand = band;
        tree.FallAngle = fallAngle;
        tree.Pieces.Clear();
        if (band > 0) tree.Pieces.Add(new TrunkSpan(0, band, isStump: true));
        if (band + 1 < bands) tree.Pieces.Add(new TrunkSpan(band + 1, bands));
        ctx.Emit(new TreeFelled(tree.Id, band, fallAngle, directed, ctx.PlayerId));
    }
}

/// <summary>Debug: fell a tree instantly at a given height toward an angle.</summary>
public sealed record ForceFellCommand(int TreeId, float Height, float FallAngle) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var tree = TreeClaims.Resolve(ctx, TreeId);
        if (tree == null || tree.State != TreeState.Standing) return;
        var grid = tree.EnsureGrid();
        grid.Chop(Height, FallAngle, grid.OriginalRadius(grid.BandAt(Height)) * 0.8f, ChopRules.NotchHalfHeight.Value, ChopRules.NotchWiden.Value);
        ChopCommand.Fell(ctx, tree, grid.BandAt(Height), FallAngle, directed: false);
    }
}

/// <summary>
/// Push over a young tree or shrub (species role "young" / "bush"): a vehicle drove into it or a log
/// fell on it. Shrubs are flattened (removed); young trees snap just above the ground and fall toward
/// FallAngle (tree-local, like <see cref="ChopCommand"/>). Canopy trees can't be pushed over.
/// </summary>
public sealed record CrushTreeCommand(int TreeId, float FallAngle) : ISimCommand
{
    /// <summary>Where a pushed-over young tree snaps (m above its base).</summary>
    public const float SnapHeight = 0.12f;

    public void Execute(SimContext ctx)
    {
        var tree = TreeClaims.Resolve(ctx, TreeId);
        if (tree == null || tree.State != TreeState.Standing || tree.SpeciesDef.IsCanopy) return;
        bool flatten = tree.SpeciesDef.IsBush;
        ctx.Emit(new TreeCrushed(tree.Id, tree.Species, tree.X, tree.Y, tree.Z, flatten, ctx.PlayerId));
        if (flatten)
        {
            ctx.State.Trees.Remove(tree);
            ctx.Emit(new TreeRemoved(tree.Id));
            return;
        }
        var grid = tree.EnsureGrid();
        grid.Chop(SnapHeight, FallAngle, grid.OriginalRadius(grid.BandAt(SnapHeight)) * 0.8f, ChopRules.NotchHalfHeight.Value, ChopRules.NotchWiden.Value);
        ChopCommand.Fell(ctx, tree, grid.BandAt(SnapHeight), FallAngle, directed: false);
    }
}

/// <summary>
/// Chop a branch off a felled tree (limbing). One hit per branch: limbing should feel like
/// popping bubble wrap, not a chore. Standing trees can't be limbed (branches are out of reach).
/// </summary>
public sealed record LimbCommand(int TreeId, int BranchIndex) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var tree = ctx.State.Trees.Find(t => t.Id == TreeId);
        if (tree == null || tree.State != TreeState.Felled) return;
        var branches = tree.AllBranches();
        if (BranchIndex < 0 || BranchIndex >= branches.Count || tree.IsBranchCut(BranchIndex)) return;
        var piece = tree.PieceForBranch(branches[BranchIndex]);
        if (piece == null || piece.IsStump) return;

        tree.CutBranches.Add(BranchIndex);
        ctx.Emit(new BranchCut(TreeId, BranchIndex, piece.Start, ctx.PlayerId));
        if (tree.IsLimbed(piece)) ctx.Emit(new PieceLimbed(TreeId, piece.Start, ctx.PlayerId));
    }
}

/// <summary>Sell a log (dropped in a sell area). Pays its value and removes it from the world.</summary>
public sealed record SellLogCommand(int TreeId, int PieceStart) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var tree = ctx.State.Trees.Find(t => t.Id == TreeId);
        var piece = tree?.Pieces.Find(p => p.Start == PieceStart && !p.IsStump);
        if (tree == null || piece == null || tree.State != TreeState.Felled) return;
        double value = LogPricing.Value(tree, piece, SkillDb.Mult(ctx.State, "log_price"));
        bool limbed = tree.IsLimbed(piece);
        var info = LogInfo.For(tree, piece);
        tree.Pieces.Remove(piece);
        Economy.AddMoney(ctx, value, "sell_log");
        ctx.Emit(new LogSold(TreeId, PieceStart, value, limbed, ctx.PlayerId, tree.Species, info.Length, info.Diameter));
    }
}

/// <summary>Record where logs lie (sent before saving; in co-op the host's physics is authoritative).</summary>
public sealed record SetLogPosesCommand(IReadOnlyList<(int TreeId, int PieceStart, LogPose Pose)> Poses) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        foreach (var (treeId, start, pose) in Poses)
        {
            var piece = ctx.State.Trees.Find(t => t.Id == treeId)?.Pieces.Find(p => p.Start == start && !p.IsStump);
            if (piece != null && piece.HauledBy == 0) piece.Pose = pose; // a woodcutter's sim moves hauled logs
        }
    }
}
