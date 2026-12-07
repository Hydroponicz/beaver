namespace Beaver.Sim.Trees;

/// <summary>Normal hit; Clean = into your existing notch; BackCut = opposite an existing notch (real felling technique).</summary>
public enum HitQuality { Normal, Clean, BackCut }

public sealed record TreeSpawned(int TreeId) : SimEvent;
public sealed record TreeRemoved(int TreeId) : SimEvent;
/// <summary>A generated forest tree became real sim data (first touch). Its view switches from the virtual id to TreeId.</summary>
public sealed record TreeClaimed(int SourceId, int TreeId) : SimEvent;
public sealed record TreesCleared : SimEvent;

/// <summary>
/// A young tree or shrub was pushed over (by a vehicle or a falling log). A shrub is flattened and
/// removed (a <see cref="TreeRemoved"/> follows); a young tree snaps at the base (a <see cref="TreeFelled"/> follows).
/// </summary>
public sealed record TreeCrushed(int TreeId, string Species, float X, float Y, float Z, bool Flattened, int PlayerId) : SimEvent;

/// <summary>An axe/saw hit landed. PieceStart identifies which piece was hit.</summary>
public sealed record TreeHit(int TreeId, int PieceStart, float Height, float Angle, float VolumeRemoved,
    HitQuality Quality, float RemainingFraction, int PlayerId, bool Saw = false) : SimEvent;

/// <summary>
/// The trunk gave way: stump is [0, FellBand), the falling log is [FellBand + 1, end).
/// Directed = felled with proper technique (face notch + back cut), so it fell where the player chose.
/// </summary>
public sealed record TreeFelled(int TreeId, int FellBand, float FallAngle, bool Directed, int PlayerId) : SimEvent;

/// <summary>A standing tree got its face notch: from now on it will fall toward <see cref="Angle"/>.</summary>
public sealed record FaceNotched(int TreeId, float Angle, int PlayerId) : SimEvent;

/// <summary>A branch was chopped off a felled tree.</summary>
public sealed record BranchCut(int TreeId, int BranchIndex, int PieceStart, int PlayerId) : SimEvent;

/// <summary>The last branch on a piece was removed.</summary>
public sealed record PieceLimbed(int TreeId, int PieceStart, int PlayerId) : SimEvent;

/// <summary>A lying log was cut in two at <see cref="CutBand"/>.</summary>
public sealed record LogSplit(int TreeId, int OldStart, int OldEnd, int CutBand, int PlayerId) : SimEvent;

/// <summary>A log was sold (it no longer exists).</summary>
/// <summary>A log was sold. Species, length (m) and butt diameter (m) let orders check it after the log is gone.</summary>
public sealed record LogSold(int TreeId, int PieceStart, double Value, bool Limbed, int PlayerId,
    string Species = "", float Length = 0, float Diameter = 0) : SimEvent;
