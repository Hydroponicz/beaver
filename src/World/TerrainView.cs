using System;
using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim.World;
using Godot;

namespace Beaver.World;

/// <summary>
/// Draws the generated heightmap and gives it collision.
/// Rendering: the map is cut into 256 m tiles drawn coarsely (built once). Tiles near the camera
/// are replaced by sixteen 64 m chunks whose detail drops with distance (2 m → 16 m vertex spacing).
/// Skirts (short walls hanging under each edge) hide cracks where detail levels meet.
/// Collision: one heightfield shape for the whole map at full resolution.
/// </summary>
public partial class TerrainView : Node3D
{
    public static TerrainView? Instance { get; private set; }

    private static readonly CVar<float> NearRadius = new CVar<float>("terrain.near", 420f, "Tiles within this distance (m) get detailed chunks").WithRange(64f, 4000f);
    private static readonly CVar<float> LodDistance = new CVar<float>("terrain.lod_distance", 80f, "Detail halves every this many metres from the camera").WithRange(8f, 2000f);
    private static readonly CVar<int> BuildBudget = new CVar<int>("terrain.budget", 2, "Max terrain chunks rebuilt per frame").WithRange(1, 64);
    private static readonly CVar<bool> Wireframe = new("terrain.wireframe", false, "Draw terrain as wireframe (debug LODs)");

    private const int ChunkCells = 32;   // 64 m at 2 m cells
    private const int TileChunks = 4;    // 4×4 chunks per tile
    private const int TileCells = ChunkCells * TileChunks;
    private const int FarStep = 8;       // tile vertex spacing in cells (16 m)
    private const int MaxLod = 3;        // chunk steps 1, 2, 4, 8

    private WorldMap _map = null!;
    private StandardMaterial3D _material = null!;
    private readonly Dictionary<(int, int), MeshInstance3D> _tiles = new();
    private readonly Dictionary<(int, int), (MeshInstance3D Mesh, int Lod)> _chunks = new();
    private readonly List<(float Dist, int Cx, int Cz, int Lod)> _wanted = new();
    private int _tilesPerSide, _chunksPerSide;
    private StaticBody3D _body = null!;
    private double _maxChunkMs;

    public int Seed => _map.Seed;
    public int ChunkCount => _chunks.Count;
    public int TileCount => _tiles.Count;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        Wireframe.Changed -= ApplyWireframe;
    }

    public override void _Ready()
    {
        _map = Game.Instance.Sim.World;
        // Culling off: skirts face both ways and it saves worrying about winding at chunk edges.
        _material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        Wireframe.Changed += ApplyWireframe;
        int cells = _map.Samples - 1;
        _chunksPerSide = (cells + ChunkCells - 1) / ChunkCells;
        _tilesPerSide = (_chunksPerSide + TileChunks - 1) / TileChunks;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (Profiler.Measure("Terrain.Build"))
        {
            for (int tz = 0; tz < _tilesPerSide; tz++)
            for (int tx = 0; tx < _tilesPerSide; tx++)
            {
                var mi = new MeshInstance3D { Name = $"Tile{tx}_{tz}", Mesh = BuildMesh(tx * TileCells, tz * TileCells, TileCells, FarStep), MaterialOverride = _material, Layers = RenderLayers.Default | RenderLayers.Terrain };
                AddChild(mi);
                _tiles[(tx, tz)] = mi;
            }
            BuildCollision();
            BuildOutside();
        }
        Log.Info($"Terrain: {_tiles.Count} tiles + collision built in {sw.ElapsedMilliseconds} ms");
    }

    private void ApplyWireframe()
    {
        foreach (var t in _tiles.Values) t.MaterialOverride = Wireframe.Value ? null : _material;
        foreach (var c in _chunks.Values) c.Mesh.MaterialOverride = Wireframe.Value ? null : _material;
        GetViewport().DebugDraw = Wireframe.Value ? Viewport.DebugDrawEnum.Wireframe : Viewport.DebugDrawEnum.Disabled;
    }

    /// <summary>Ground beyond the map edge so high viewpoints don't look into the void (no collision; the edge mountains stop you).</summary>
    private void BuildOutside()
    {
        // A frame of flat ground around (not under) the map, tucked below the edge mountains' feet.
        float half = _map.Size * 0.5f, reach = _map.Size * 2.5f;
        float y = _map.Height(-half, 0) * 0.5f;
        var material = new StandardMaterial3D { AlbedoColor = Grass.Lerp(Rock, 0.35f), Roughness = 1f };
        foreach (var (center, size) in new[]
                 {
                     (new Vector3(0, y, -half - reach * 0.5f), new Vector2(_map.Size + 2 * reach, reach)),
                     (new Vector3(0, y, half + reach * 0.5f), new Vector2(_map.Size + 2 * reach, reach)),
                     (new Vector3(-half - reach * 0.5f, y, 0), new Vector2(reach, _map.Size)),
                     (new Vector3(half + reach * 0.5f, y, 0), new Vector2(reach, _map.Size)),
                 })
            AddChild(new MeshInstance3D
            {
                Name = "Outside", Mesh = new PlaneMesh { Size = size }, Position = center,
                MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
    }

    private void BuildCollision()
    {
        int n = _map.Samples;
        var data = new float[n * n];
        float inv = 1f / _map.Cell;
        for (int i = 0; i < data.Length; i++) data[i] = _map.Heights[i] * inv;
        var shape = new HeightMapShape3D { MapWidth = n, MapDepth = n, MapData = data };
        _body = new StaticBody3D { Name = "Ground", CollisionLayer = Layers.World, CollisionMask = 0 };
        _body.AddToGroup("ground");
        _body.PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1f };
        // Uniform scale by the cell size (heights were divided by it). The shape is centered, like the map.
        _body.AddChild(new CollisionShape3D { Shape = shape, Scale = Vector3.One * _map.Cell });
        AddChild(_body);
    }

    public override void _Process(double delta)
    {
        var cam = GetViewport().GetCamera3D();
        if (cam == null) return;
        using var _ = Profiler.Measure("Terrain.Stream");
        Vector3 p = cam.GlobalPosition;
        float tileSize = TileCells * _map.Cell, chunkSize = ChunkCells * _map.Cell;
        float near = NearRadius.Value;
        _wanted.Clear();
        var keep = new HashSet<(int, int)>();

        for (int tz = 0; tz < _tilesPerSide; tz++)
        for (int tx = 0; tx < _tilesPerSide; tx++)
        {
            float x0 = _map.Origin + tx * tileSize, z0 = _map.Origin + tz * tileSize;
            bool detailed = DistanceToRect(p.X, p.Z, x0, z0, tileSize) < near;
            bool chunksReady = true;
            if (detailed)
            {
                for (int j = 0; j < TileChunks; j++)
                for (int i = 0; i < TileChunks; i++)
                {
                    int cx = tx * TileChunks + i, cz = tz * TileChunks + j;
                    if (cx >= _chunksPerSide || cz >= _chunksPerSide) continue;
                    float d = DistanceToRect(p.X, p.Z, _map.Origin + cx * chunkSize, _map.Origin + cz * chunkSize, chunkSize);
                    int lod = Math.Min(MaxLod, (int)MathF.Floor(MathF.Log2(1f + d / LodDistance.Value)));
                    keep.Add((cx, cz));
                    if (!_chunks.TryGetValue((cx, cz), out var c)) { chunksReady = false; _wanted.Add((d, cx, cz, lod)); }
                    else if (c.Lod != lod) _wanted.Add((d, cx, cz, lod));
                }
            }
            // Keep the coarse tile until all of its chunks exist, so nothing flickers open.
            _tiles[(tx, tz)].Visible = !detailed || !chunksReady;
        }

        // Drop chunks that are no longer needed.
        List<(int, int)>? drop = null;
        foreach (var key in _chunks.Keys) if (!keep.Contains(key)) (drop ??= new()).Add(key);
        if (drop != null)
            foreach (var key in drop) { _chunks[key].Mesh.QueueFree(); _chunks.Remove(key); }

        // Build the nearest missing / wrong-detail chunks first, a few per frame.
        _wanted.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        for (int i = 0; i < Math.Min(BuildBudget.Value, _wanted.Count); i++)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var (_, cx, cz, lod) = _wanted[i];
            var mesh = BuildMesh(cx * ChunkCells, cz * ChunkCells, ChunkCells, 1 << lod);
            if (_chunks.TryGetValue((cx, cz), out var existing)) { existing.Mesh.Mesh = mesh; _chunks[(cx, cz)] = (existing.Mesh, lod); }
            else
            {
                var mi = new MeshInstance3D { Name = $"Chunk{cx}_{cz}", Mesh = mesh, MaterialOverride = Wireframe.Value ? null : _material, Layers = RenderLayers.Default | RenderLayers.Terrain };
                AddChild(mi);
                _chunks[(cx, cz)] = (mi, lod);
            }
            _maxChunkMs = Math.Max(_maxChunkMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        }
    }

    private static float DistanceToRect(float px, float pz, float x0, float z0, float size)
    {
        float dx = MathF.Max(0, MathF.Max(x0 - px, px - (x0 + size)));
        float dz = MathF.Max(0, MathF.Max(z0 - pz, pz - (z0 + size)));
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ------------------------------------------------------------------ mesh building

    private float H(int gx, int gz)
    {
        int n = _map.Samples;
        return _map.Heights[Math.Clamp(gz, 0, n - 1) * n + Math.Clamp(gx, 0, n - 1)];
    }

    private Vector3 NormalAt(int gx, int gz, int step)
    {
        float cell = _map.Cell * step;
        float dx = H(gx + step, gz) - H(gx - step, gz);
        float dz = H(gx, gz + step) - H(gx, gz - step);
        return new Vector3(-dx, 2f * cell, -dz).Normalized();
    }

    private static readonly Color Grass = new("557A36"), GrassDark = new("41632B"), Dry = new("6F7C40"), Rock = new("6E6A60"), Snow = new("E8ECEF");

    private Color ColorAt(float x, float z, float h, Vector3 normal)
    {
        float slope = Mathf.RadToDeg(Mathf.Acos(Mathf.Clamp(normal.Y, -1f, 1f)));
        // Cheap deterministic variation so the grass isn't one flat color.
        float v = Mathf.Sin(x * 0.045f + Mathf.Sin(z * 0.03f) * 2f) * Mathf.Cos(z * 0.05f - x * 0.01f);
        Color c = Grass.Lerp(GrassDark, 0.5f + 0.5f * v);
        float high = Mathf.Clamp((h - _map.MaxHeight * 0.55f) / (_map.MaxHeight * 0.3f), 0f, 1f);
        c = c.Lerp(Dry, high * 0.6f);
        c = c.Lerp(Rock, Mathf.SmoothStep(30f, 40f, slope));
        float snow = Mathf.Clamp((h - _map.MaxHeight * 0.88f) / (_map.MaxHeight * 0.08f), 0f, 1f) * (1f - Mathf.SmoothStep(35f, 50f, slope));
        return c.Lerp(Snow, snow);
    }

    /// <summary>A square patch of <paramref name="cells"/> grid cells starting at (gx0, gz0), one vertex every <paramref name="step"/> cells, with skirts.</summary>
    private ArrayMesh BuildMesh(int gx0, int gz0, int cells, int step)
    {
        int maxCell = _map.Samples - 1;
        int n = cells / step + 1;
        var verts = new List<Vector3>(n * n + 4 * n * 2);
        var normals = new List<Vector3>(verts.Capacity);
        var colors = new List<Color>(verts.Capacity);
        var indices = new List<int>((n - 1) * (n - 1) * 6 + 4 * (n - 1) * 6);

        for (int j = 0; j < n; j++)
        for (int i = 0; i < n; i++)
        {
            int gx = Math.Min(gx0 + i * step, maxCell), gz = Math.Min(gz0 + j * step, maxCell);
            float x = _map.Origin + gx * _map.Cell, z = _map.Origin + gz * _map.Cell, h = H(gx, gz);
            var normal = NormalAt(gx, gz, Math.Min(step, 2));
            verts.Add(new Vector3(x, h, z));
            normals.Add(normal);
            colors.Add(ColorAt(x, z, h, normal));
        }
        for (int j = 0; j < n - 1; j++)
        for (int i = 0; i < n - 1; i++)
        {
            int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
            indices.Add(a); indices.Add(b); indices.Add(c);
            indices.Add(b); indices.Add(d); indices.Add(c);
        }

        // Skirts: a strip hanging down from each edge hides cracks between detail levels.
        float depth = 1.5f + step * _map.Cell * 0.75f;
        void Skirt(Func<int, int> edgeIndex, bool flip)
        {
            int start = verts.Count;
            for (int k = 0; k < n; k++)
            {
                int e = edgeIndex(k);
                verts.Add(verts[e] + Vector3.Down * depth);
                normals.Add(normals[e]);
                colors.Add(colors[e]);
            }
            for (int k = 0; k < n - 1; k++)
            {
                int top0 = edgeIndex(k), top1 = edgeIndex(k + 1), bot0 = start + k, bot1 = start + k + 1;
                if (flip) { indices.Add(top0); indices.Add(bot0); indices.Add(top1); indices.Add(top1); indices.Add(bot0); indices.Add(bot1); }
                else { indices.Add(top0); indices.Add(top1); indices.Add(bot0); indices.Add(top1); indices.Add(bot1); indices.Add(bot0); }
            }
        }
        Skirt(k => k, false);                 // north edge (j = 0)
        Skirt(k => (n - 1) * n + k, true);    // south edge
        Skirt(k => k * n, true);              // west edge (i = 0)
        Skirt(k => k * n + n - 1, false);     // east edge

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    [ConCommand("terrain.info", "Terrain streaming stats and the ground under you")]
    private static string Info()
    {
        var t = Instance;
        if (t == null) return "No terrain.";
        var cam = t.GetViewport().GetCamera3D();
        var p = cam?.GlobalPosition ?? Vector3.Zero;
        int visibleTiles = 0;
        foreach (var tile in t._tiles.Values) if (tile.Visible) visibleTiles++;
        var lods = new int[MaxLod + 1];
        foreach (var c in t._chunks.Values) lods[c.Lod]++;
        return $"Map {t._map.Size:0} m, cell {t._map.Cell} m, heights {t._map.MinHeight:0}..{t._map.MaxHeight:0} m\n" +
               $"Tiles {visibleTiles}/{t._tiles.Count} visible, chunks {t._chunks.Count} (LOD0..{MaxLod}: {string.Join("/", lods)})\n" +
               $"Slowest chunk build {t._maxChunkMs:0.00} ms\n" +
               $"Ground at camera: {t._map.Height(p.X, p.Z):0.0} m, slope {t._map.Slope(p.X, p.Z):0}°";
    }
}
