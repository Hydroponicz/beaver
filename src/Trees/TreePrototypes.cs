using System.Collections.Generic;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// Shared meshes for drawing the forest with MultiMesh.
/// Near: the exact tree a variant grows into (same builders as a real tree), at scale 1.
/// Far: a cheap silhouette per species (a few dozen triangles) for distant tiles.
/// </summary>
public static class TreePrototypes
{
    private static readonly Dictionary<(string, int), ArrayMesh> NearMeshes = new();
    private static readonly Dictionary<string, ArrayMesh> FarMeshes = new();

    public static void Clear() { NearMeshes.Clear(); FarMeshes.Clear(); }

    public static ArrayMesh Near(string species, int variant)
    {
        if (NearMeshes.TryGetValue((species, variant), out var cached)) return cached;
        var tree = ForestGen.MakeData(new ForestTree(-1, species, variant, 0, 0, 0, 0, 1f), 0);
        var grid = tree.GridOrPristine();
        var mesh = new ArrayMesh();
        var trunk = TrunkMeshBuilder.Build(grid, 0, grid.Bands, TreeColors.For(tree.SpeciesDef), capBottom: false, capTop: false, tree.Seed);
        AddSurfaces(mesh, trunk);
        if (BranchMeshBuilder.Build(tree, tree.AllBranches()) is { } branches) AddSurfaces(mesh, branches);
        for (int i = 0; i < mesh.GetSurfaceCount(); i++) mesh.SurfaceSetMaterial(i, TrunkMeshBuilder.Material);
        return NearMeshes[(species, variant)] = mesh;
    }

    private static void AddSurfaces(ArrayMesh into, ArrayMesh from)
    {
        for (int i = 0; i < from.GetSurfaceCount(); i++)
            into.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, from.SurfaceGetArrays(i));
    }

    public static ArrayMesh Far(string species)
    {
        if (FarMeshes.TryGetValue(species, out var cached)) return cached;
        var def = TreeSpeciesDb.Get(species);
        var colors = TreeColors.For(def);
        var (h, r) = ForestGen.BaseSize(def);
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        st.SetSmoothGroup(uint.MaxValue); // flat shaded

        float crownStart = h * def.CrownStart;
        Prism(st, 0f, crownStart + h * 0.1f, r * 1.3f, r * 0.8f, 5, colors.Bark);
        var dark = colors.Crown.Darkened(0.25f);
        if (def.CrownShape == "round")
        {
            // Two lumpy blobs, like the birch's spiral clumps.
            Blob(st, new Vector3(0, h * 0.62f, 0), h * 0.2f, h * 0.17f, colors.Crown, dark);
            Blob(st, new Vector3(h * 0.04f, h * 0.84f, -h * 0.03f), h * 0.15f, h * 0.13f, colors.Crown, dark);
        }
        else
        {
            // Stacked tiers, like the pine's whorls.
            float crown = h - crownStart;
            Cone(st, crownStart, crownStart + crown * 0.55f, h * 0.24f, 7, colors.Crown, dark);
            Cone(st, crownStart + crown * 0.3f, crownStart + crown * 0.8f, h * 0.18f, 7, colors.Crown, dark);
            Cone(st, crownStart + crown * 0.6f, h * 1.02f, h * 0.11f, 7, colors.Crown, dark);
        }
        st.GenerateNormals();
        var mesh = st.Commit();
        mesh.SurfaceSetMaterial(0, TrunkMeshBuilder.Material);
        return FarMeshes[species] = mesh;
    }

    private static Vector3 Ring(float angle, float radius, float y) => new(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);

    private static void Tri(SurfaceTool st, Color c, Vector3 a, Vector3 b, Vector3 d)
    {
        st.SetColor(c); st.AddVertex(a);
        st.SetColor(c); st.AddVertex(b);
        st.SetColor(c); st.AddVertex(d);
    }

    private static void Prism(SurfaceTool st, float y0, float y1, float r0, float r1, int sides, Color c)
    {
        for (int i = 0; i < sides; i++)
        {
            float a0 = Mathf.Tau * i / sides, a1 = Mathf.Tau * (i + 1) / sides;
            Vector3 p0 = Ring(a0, r0, y0), p1 = Ring(a1, r0, y0), q0 = Ring(a0, r1, y1), q1 = Ring(a1, r1, y1);
            Tri(st, c, p0, q0, p1);
            Tri(st, c, p1, q0, q1);
        }
    }

    private static void Cone(SurfaceTool st, float y0, float y1, float radius, int sides, Color top, Color under)
    {
        var apex = new Vector3(0, y1, 0);
        var center = new Vector3(0, y0, 0);
        for (int i = 0; i < sides; i++)
        {
            float a0 = Mathf.Tau * i / sides, a1 = Mathf.Tau * (i + 1) / sides;
            Vector3 p0 = Ring(a0, radius, y0), p1 = Ring(a1, radius, y0);
            Tri(st, top, p0, apex, p1);
            Tri(st, under, p1, center, p0);
        }
    }

    private static void Blob(SurfaceTool st, Vector3 c, float rx, float ry, Color top, Color under)
    {
        const int sides = 6;
        var up = c + Vector3.Up * ry;
        var down = c + Vector3.Down * ry * 0.8f;
        for (int i = 0; i < sides; i++)
        {
            float a0 = Mathf.Tau * i / sides, a1 = Mathf.Tau * (i + 1) / sides;
            Vector3 p0 = c + Ring(a0, rx, 0), p1 = c + Ring(a1, rx, 0);
            Tri(st, top, p0, up, p1);
            Tri(st, under, p1, down, p0);
        }
    }
}
