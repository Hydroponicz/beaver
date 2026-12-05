namespace Beaver.Sim.Trees;

/// <summary>Normal hit; Clean = into your existing notch; BackCut = opposite an existing notch (real felling technique).</summary>
public enum HitQuality { Normal, Clean, BackCut }

public sealed record TreeSpawned(int TreeId) : SimEvent;
public sealed record TreeRemoved(int TreeId) : SimEvent;
public sealed record TreesCleared : SimEvent;

/// <summary>An axe/saw hit landed. PieceStart identifies which piece was hit.</summary>
public sealed record TreeHit(int TreeId, int PieceStart, float Height, float Angle, float VolumeRemoved,
    HitQuality Quality, float RemainingFraction, int PlayerId) : SimEvent;

/// <summary>The trunk gave way: stump is [0, FellBand), the falling log is [FellBand + 1, end).</summary>
public sealed record TreeFelled(int TreeId, int FellBand, float FallAngle, int PlayerId) : SimEvent;

/// <summary>A lying log was cut in two at <see cref="CutBand"/>.</summary>
public sealed record LogSplit(int TreeId, int OldStart, int OldEnd, int CutBand, int PlayerId) : SimEvent;
