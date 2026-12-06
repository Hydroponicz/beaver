using System.Collections.Generic;

namespace Beaver.Sim.Trees;

public enum TreeState { Standing, Felled }

/// <summary>A contiguous run of trunk bands [Start, End) that forms one physical piece.</summary>
public sealed class TrunkSpan
{
    public int Start { get; set; }
    public int End { get; set; }
    public bool IsStump { get; set; }

    public TrunkSpan() { }
    public TrunkSpan(int start, int end, bool isStump = false) { Start = start; End = end; IsStump = isStump; }
    /// <summary>
    /// Where a lying log is (world position + rotation of the tree's base frame), written when saving.
    /// Null for stumps/standing trees and logs that haven't been saved yet.
    /// </summary>
    public LogPose? Pose { get; set; }
    /// <summary>Id of the woodcutter dragging this log to the yard (0 = none). While set, the sim owns <see cref="Pose"/>.</summary>
    public int HauledBy { get; set; }

    public bool Contains(int band) => band >= Start && band < End;
    public int Length => End - Start;
}

/// <summary>Position + rotation (quaternion) of a log's frame. Plain data for saves and co-op sync.</summary>
public sealed record LogPose(float X, float Y, float Z, float Qx, float Qy, float Qz, float Qw);

/// <summary>Simulation state of one tree.</summary>
public sealed class TreeData
{
    public int Id { get; set; }
    /// <summary>The generated forest tree this came from (see ForestGen), or -1 for trees placed by hand.</summary>
    public int Source { get; set; } = -1;
    public string Species { get; set; } = "pine";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Yaw { get; set; }
    public float Height { get; set; }
    public float BaseRadius { get; set; }
    public int Seed { get; set; }
    public TreeState State { get; set; }
    public int Hits { get; set; }

    /// <summary>Angle (tree-local) of the first real notch: the tree falls toward it.</summary>
    public float? FaceAngle { get; set; }
    public float FallAngle { get; set; }
    public int FellBand { get; set; } = -1;
    /// <summary>Player id that felled it (woodcutters have their own ids, see WorkerDb). Null while standing.</summary>
    public int? FelledBy { get; set; }

    /// <summary>Cut grid. Null until the first hit (keeps big forests cheap to store).</summary>
    public TrunkGrid? Grid { get; set; }

    /// <summary>Indices (into <see cref="BranchGenerator.Generate"/>) of branches that have been cut off.</summary>
    public List<int> CutBranches { get; set; } = new();

    /// <summary>Physical pieces. A standing tree is one span; felling makes a stump + log; bucking splits logs.</summary>
    public List<TrunkSpan> Pieces { get; set; } = new();

    public TreeSpecies SpeciesDef => TreeSpeciesDb.Get(Species);

    public TrunkGrid EnsureGrid() =>
        Grid ??= new TrunkGrid(Height, BaseRadius, BaseRadius * SpeciesDef.TopRadiusFactor);

    /// <summary>The grid if cut, else a pristine one (not stored). For rendering.</summary>
    public TrunkGrid GridOrPristine() =>
        Grid ?? new TrunkGrid(Height, BaseRadius, BaseRadius * SpeciesDef.TopRadiusFactor);

    private IReadOnlyList<Branch>? _branches;

    /// <summary>Every branch (cut or not). Generated once from the seed; never saved.</summary>
    public IReadOnlyList<Branch> AllBranches() => _branches ??= BranchGenerator.Generate(this);

    public bool IsBranchCut(int index) => CutBranches.Contains(index);

    /// <summary>Uncut branches growing on the given piece.</summary>
    public IEnumerable<Branch> BranchesOn(TrunkSpan span)
    {
        foreach (var b in AllBranches())
            if (!IsBranchCut(b.Index) && PieceForBranch(b) is { } p && p.Start == span.Start && p.End == span.End)
                yield return b;
    }

    /// <summary>The piece a branch grows on. A branch exactly on a cut line goes with the piece above it.</summary>
    public TrunkSpan? PieceForBranch(Branch b) => PieceAt(b.Band) ?? PieceAt(b.Band + 1);

    /// <summary>True when no uncut branch remains on this piece (sells for more later).</summary>
    public bool IsLimbed(TrunkSpan span)
    {
        foreach (var _ in BranchesOn(span)) return false;
        return true;
    }

    public TrunkSpan? PieceAt(int band)
    {
        foreach (var p in Pieces) if (p.Contains(band)) return p;
        return null;
    }
}
