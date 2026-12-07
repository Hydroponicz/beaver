using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Beaver.Sim.Trees;

/// <summary>Data-driven tree species, loaded from data/trees.json.</summary>
public sealed class TreeSpecies
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>
    /// What the forest uses it for: "canopy" (the big trees, everywhere), "young" (small, skinny trees at forest
    /// edges and in the understory) or "bush" (undergrowth: crushed flat by vehicles, leaves no log).
    /// </summary>
    public string Role { get; set; } = "canopy";
    /// <summary>Which canopy species it grows into (young pine → "pine"); picks species by terrain. Defaults to the id.</summary>
    public string Family { get; set; } = "";
    public bool IsBush => string.Equals(Role, "bush", StringComparison.OrdinalIgnoreCase);
    public bool IsCanopy => string.Equals(Role, "canopy", StringComparison.OrdinalIgnoreCase);
    public string FamilyOrId => string.IsNullOrEmpty(Family) ? Id : Family;
    public float HeightMin { get; set; } = 8;
    public float HeightMax { get; set; } = 12;
    public float RadiusMin { get; set; } = 0.22f;
    public float RadiusMax { get; set; } = 0.32f;
    /// <summary>Top radius as a fraction of the base radius.</summary>
    public float TopRadiusFactor { get; set; } = 0.3f;
    /// <summary>Where the crown starts, as a fraction of the height.</summary>
    public float CrownStart { get; set; } = 0.35f;
    /// <summary>"cone" or "round".</summary>
    public string CrownShape { get; set; } = "cone";
    /// <summary>Higher = takes more hits. Bite is divided by this.</summary>
    public float Hardness { get; set; } = 1f;
    /// <summary>Wood density kg/m³ (falling weight).</summary>
    public float Density { get; set; } = 550f;
    /// <summary>Branch placement: "whorl" (rings, conifers) or "spiral" (broadleaf).</summary>
    public string BranchLayout { get; set; } = "whorl";
    public int BranchCountMin { get; set; } = 8;
    public int BranchCountMax { get; set; } = 10;
    /// <summary>Branches per whorl ring.</summary>
    public int WhorlSize { get; set; } = 3;
    /// <summary>Lowest / highest branch as a fraction of the height.</summary>
    public float BranchStart { get; set; } = 0.4f;
    public float BranchEnd { get; set; } = 0.85f;
    /// <summary>Degrees above horizontal (negative droops).</summary>
    public float BranchPitch { get; set; } = -10f;
    /// <summary>Longest branch as a fraction of the crown height.</summary>
    public float BranchLength { get; set; } = 0.32f;
    /// <summary>Branch wood radius as a fraction of the trunk radius where it grows.</summary>
    public float BranchThickness { get; set; } = 0.35f;
    /// <summary>Foliage tuft size as a fraction of branch length.</summary>
    public float FoliageScale { get; set; } = 0.6f;
    /// <summary>Sale price of a limbed log, per cubic metre.</summary>
    public float PricePerM3 { get; set; } = 40f;
    public string BarkColor { get; set; } = "#5A4030";
    public string WoodColor { get; set; } = "#E8C48A";
    public string HeartColor { get; set; } = "#C98F4F";
    public string CrownColor { get; set; } = "#2F5A3A";
}

public static class TreeSpeciesDb
{
    private static readonly Dictionary<string, TreeSpecies> ById = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TreeSpecies Fallback = new() { Id = "default", Name = "Tree" };

    public static IEnumerable<TreeSpecies> All => ById.Values;

    public static TreeSpecies Get(string id) => ById.TryGetValue(id, out var s) ? s : Fallback;
    public static bool Has(string id) => ById.ContainsKey(id);

    public static void Register(TreeSpecies species) => ById[species.Id] = species;

    private sealed class File { public List<TreeSpecies> Species { get; set; } = new(); }

    /// <summary>Loads species from JSON: { "species": [ { "id": "pine", ... } ] }. Returns count.</summary>
    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        foreach (var s in file.Species) Register(s);
        return file.Species.Count;
    }
}
