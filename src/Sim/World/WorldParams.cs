using System.Text.Json;

namespace Beaver.Sim.World;

/// <summary>
/// World generation settings, loaded from data/world.json (defaults here if missing).
/// Changing these changes every map generated afterwards, so saves store the seed and the
/// map size, and a world is always rebuilt with the settings that were current when loaded.
/// </summary>
public sealed class WorldParams
{
    public static WorldParams Current { get; set; } = new();

    // ---- map
    /// <summary>Default edge length (m) of a new map. Saves keep their own size.</summary>
    public float Size { get; set; } = 2048f;
    /// <summary>Heightmap spacing (m). Also the collision and finest render resolution.</summary>
    public float Cell { get; set; } = 2f;

    // ---- log yard / valley
    public float YardX { get; set; } = 0f;
    public float YardZ { get; set; } = 14f;
    /// <summary>Ground is flat (height 0) within this radius of the yard.</summary>
    public float FlatRadius { get; set; } = 40f;
    /// <summary>The valley floor: gentle hills only, mountains start rising past this.</summary>
    public float ValleyRadius { get; set; } = 220f;

    // ---- terrain shape
    /// <summary>Overall rise from valley to map edge as a fraction of map size (0.08 × 2048 ≈ 165 m).</summary>
    public float RiseFraction { get; set; } = 0.08f;
    public float MountainHeight { get; set; } = 90f;
    public float MountainScale { get; set; } = 650f;
    public float HillHeight { get; set; } = 14f;
    public float HillScale { get; set; } = 160f;
    public float BumpHeight { get; set; } = 1.2f;
    public float BumpScale { get; set; } = 35f;
    /// <summary>A ring of high mountains along the map edge (m wide, m high), so you can't see off the map.</summary>
    public float EdgeWidth { get; set; } = 220f;
    public float EdgeHeight { get; set; } = 260f;

    // ---- forest
    public float ChunkSize { get; set; } = 64f;
    /// <summary>Candidate tree spacing (m). Max possible density is 1 / spacing².</summary>
    public float TreeSpacing { get; set; } = 3.2f;
    /// <summary>No trees within this radius of the yard (besides the practice tree).</summary>
    public float ClearRadius { get; set; } = 30f;
    /// <summary>Trees per m² near camp and far out. Density ramps between ClearRadius and DenseDistance.</summary>
    public float MinDensity { get; set; } = 0.002f;
    public float MaxDensity { get; set; } = 0.032f;
    public float DenseDistance { get; set; } = 750f;
    /// <summary>Tree size multiplier near camp and far out (ramps over BigDistance).</summary>
    public float NearScale { get; set; } = 0.85f;
    public float FarScale { get; set; } = 1.9f;
    public float BigDistance { get; set; } = 950f;
    /// <summary>Patchiness: clearings and thickets (scale in m, strength 0..1).</summary>
    public float PatchScale { get; set; } = 200f;
    public float PatchStrength { get; set; } = 0.75f;
    /// <summary>No trees on slopes steeper than this (degrees); thinning starts 10° earlier.</summary>
    public float MaxSlope { get; set; } = 42f;
    /// <summary>Birch prefers the valley; above this height pines take over.</summary>
    public float BirchLine { get; set; } = 140f;
    public int VariantsPerSpecies { get; set; } = 4;

    // ---- undergrowth: young trees and shrubs (species with role "young" / "bush")
    /// <summary>Width (m) of the forest-edge ring around the camp clearing, starting at ClearRadius.</summary>
    public float EdgeBand { get; set; } = 40f;
    /// <summary>Undergrowth per m² at a forest edge (camp ring or the border of a clearing) and inside the forest.</summary>
    public float UndergrowthEdge { get; set; } = 0.03f;
    public float UndergrowthInside { get; set; } = 0.006f;
    /// <summary>Share of undergrowth that is shrubs (the rest are young trees).</summary>
    public float BushShare { get; set; } = 0.45f;
    /// <summary>Mesh variants per undergrowth species (fewer than canopy: each variant is a draw call per chunk).</summary>
    public int UndergrowthVariants { get; set; } = 2;
    /// <summary>Clearing borders: patch thickness (0 = open clearing, 1 = normal forest, 1.6 = thicket) that counts as an edge: rises from Low, peaks at Mid, gone by High.</summary>
    public float EdgePatchLow { get; set; } = 0.1f;
    public float EdgePatchMid { get; set; } = 0.45f;
    public float EdgePatchHigh { get; set; } = 0.9f;

    public static WorldParams FromJson(string json) =>
        JsonSerializer.Deserialize<WorldParams>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new WorldParams();
}
