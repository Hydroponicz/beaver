using System;
using System.Collections.Generic;
using System.Linq;
using Beaver.Sim.Trees;

namespace Beaver.Sim.World;

/// <summary>
/// One generated (not yet touched) tree. Its shape is one of a few variants per species,
/// uniformly scaled, so far-away trees can share meshes (MultiMesh) and still match exactly
/// when the tree becomes a full tree up close.
/// </summary>
public readonly record struct ForestTree(int SourceId, string Species, int Variant, float X, float Y, float Z, float Yaw, float Scale)
{
    public int Seed => ForestGen.VariantSeed(Species, Variant);
}

/// <summary>
/// Places the forest deterministically from the seed. Nothing here is stored: a chunk's trees
/// are recomputed whenever they're needed. Only trees someone has touched become
/// <see cref="TreeData"/> in the save (see <see cref="TreeClaims"/>).
/// SourceId = chunkIndex × <see cref="SlotsPerChunk"/> + candidate slot.
/// </summary>
public sealed class ForestGen
{
    public const int SlotsPerChunk = 1024;

    private readonly WorldMap _map;
    private readonly Noise _patches;
    private readonly string[] _species;
    private readonly WorldParams _p;

    public int ChunksPerSide { get; }
    public float ChunkSize => _p.ChunkSize;
    public int SlotsPerSide { get; }

    public ForestGen(WorldMap map)
    {
        _map = map;
        _p = map.Params;
        _patches = new Noise(map.Seed ^ 0x68e31da4);
        _species = TreeSpeciesDb.All.Select(s => s.Id).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        ChunksPerSide = (int)MathF.Ceiling(map.Size / _p.ChunkSize);
        SlotsPerSide = Math.Min(32, Math.Max(1, (int)(_p.ChunkSize / _p.TreeSpacing)));
    }

    public IReadOnlyList<string> Species => _species;

    /// <summary>The shape seed shared by every tree of a species variant.</summary>
    public static int VariantSeed(string species, int variant)
    {
        int h = 17;
        foreach (char c in species) h = h * 31 + c;
        return Math.Abs(h * 101 + variant * 7919) % 1_000_000 + 1;
    }

    /// <summary>Height and radius of a variant at scale 1 (middle of the species' ranges).</summary>
    public static (float Height, float Radius) BaseSize(TreeSpecies def) =>
        ((def.HeightMin + def.HeightMax) * 0.5f, (def.RadiusMin + def.RadiusMax) * 0.5f);

    public int ChunkIndex(int cx, int cz) => cz * ChunksPerSide + cx;

    public (int Cx, int Cz) ChunkAt(float x, float z) =>
        ((int)MathF.Floor((x - _map.Origin) / _p.ChunkSize), (int)MathF.Floor((z - _map.Origin) / _p.ChunkSize));

    public bool ValidChunk(int cx, int cz) => cx >= 0 && cz >= 0 && cx < ChunksPerSide && cz < ChunksPerSide;

    /// <summary>Trees per m² at a spot (before slope).</summary>
    public float Density(float x, float z)
    {
        float d = _map.DistanceToYard(x, z);
        if (d < _p.ClearRadius) return 0f;
        float ramp = Noise.SmoothStep(_p.ClearRadius, _p.DenseDistance, d);
        float density = _p.MinDensity + (_p.MaxDensity - _p.MinDensity) * ramp;
        float patch = _patches.Fbm(x / _p.PatchScale, z / _p.PatchScale, 3); // ~[-1,1]
        return density * Math.Clamp(1f + patch * 1.6f * _p.PatchStrength, 0f, 1.6f);
    }

    /// <summary>All untouched-or-not trees of a chunk (claimed ones included; callers filter).</summary>
    public List<ForestTree> TreesInChunk(int cx, int cz)
    {
        var list = new List<ForestTree>();
        if (!ValidChunk(cx, cz)) return list;
        for (int slot = 0; slot < SlotsPerSide * SlotsPerSide; slot++)
            if (Generate(cx, cz, slot) is { } t) list.Add(t);
        return list;
    }

    /// <summary>The generated tree with this source id, or null if that slot holds no tree.</summary>
    public ForestTree? Get(int sourceId)
    {
        if (sourceId < 0) return null;
        int chunk = sourceId / SlotsPerChunk, slot = sourceId % SlotsPerChunk;
        if (slot >= SlotsPerSide * SlotsPerSide) return null;
        return Generate(chunk % ChunksPerSide, chunk / ChunksPerSide, slot);
    }

    private ForestTree? Generate(int cx, int cz, int slot)
    {
        if (!ValidChunk(cx, cz) || _species.Length == 0) return null;
        int chunk = ChunkIndex(cx, cz);
        int seed = _map.Seed;
        float cell = _p.ChunkSize / SlotsPerSide;
        int sx = slot % SlotsPerSide, sz = slot / SlotsPerSide;
        float x = _map.Origin + cx * _p.ChunkSize + (sx + 0.1f + 0.8f * Noise.Hash01(seed, chunk, slot * 8)) * cell;
        float z = _map.Origin + cz * _p.ChunkSize + (sz + 0.1f + 0.8f * Noise.Hash01(seed, chunk, slot * 8 + 1)) * cell;
        if (!_map.Contains(x, z)) return null;
        float edgeDist = _map.Size * 0.5f - MathF.Max(MathF.Abs(x), MathF.Abs(z));
        if (edgeDist < _p.EdgeWidth * 0.5f) return null; // the edge mountains are bare

        float density = Density(x, z);
        if (density <= 0f) return null;
        float slope = _map.Slope(x, z);
        density *= 1f - Noise.SmoothStep(_p.MaxSlope - 10f, _p.MaxSlope, slope);
        if (Noise.Hash01(seed, chunk, slot * 8 + 2) >= density * cell * cell) return null;

        float h = _map.Height(x, z);
        float d = _map.DistanceToYard(x, z);
        // Birch likes the low valley, pine the slopes.
        float birchChance = 0.55f * (1f - Noise.SmoothStep(_p.BirchLine * 0.4f, _p.BirchLine, h));
        string species = PickSpecies(Noise.Hash01(seed, chunk, slot * 8 + 3) < birchChance);
        int variant = (int)(Noise.Hash01(seed, chunk, slot * 8 + 4) * Math.Max(1, _p.VariantsPerSpecies)) % Math.Max(1, _p.VariantsPerSpecies);
        float yaw = Noise.Hash01(seed, chunk, slot * 8 + 5) * MathF.Tau;
        float scale = (_p.NearScale + (_p.FarScale - _p.NearScale) * Noise.SmoothStep(_p.ClearRadius, _p.BigDistance, d))
                      * (0.85f + 0.3f * Noise.Hash01(seed, chunk, slot * 8 + 6));
        // Sink the base so the downhill side of the trunk doesn't float on slopes.
        var (_, r0) = BaseSize(TreeSpeciesDb.Get(species));
        float sink = 0.05f + r0 * scale * MathF.Tan(MathF.Min(slope, 60f) * MathF.PI / 180f);
        return new ForestTree(chunk * SlotsPerChunk + slot, species, variant, x, h - sink, z, yaw, scale);
    }

    private string PickSpecies(bool wantBirch)
    {
        if (_species.Length == 1) return _species[0];
        string want = wantBirch ? "birch" : "pine";
        return Array.IndexOf(_species, want) >= 0 ? want : _species[wantBirch ? 0 : _species.Length - 1];
    }

    /// <summary>Full sim data for a generated tree (same shape as its forest variant, scaled).</summary>
    public static TreeData MakeData(ForestTree t, int id)
    {
        var (h0, r0) = BaseSize(TreeSpeciesDb.Get(t.Species));
        var tree = new TreeData
        {
            Id = id, Source = t.SourceId, Species = t.Species, X = t.X, Y = t.Y, Z = t.Z, Yaw = t.Yaw,
            Height = h0 * t.Scale, BaseRadius = r0 * t.Scale, Seed = t.Seed,
        };
        int bands = (int)MathF.Ceiling(tree.Height / TrunkGrid.DefaultBandHeight);
        tree.Pieces.Add(new TrunkSpan(0, bands));
        return tree;
    }
}
