using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Beaver.Sim.Trees;

/// <summary>Data-driven tree species, loaded from data/trees.json.</summary>
public sealed class TreeSpecies
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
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
