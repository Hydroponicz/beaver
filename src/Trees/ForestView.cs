using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Sim.World;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// Draws the generated forest without a node per tree (engineering rule 3):
/// - Far: 256 m tiles, one MultiMesh per species with a cheap silhouette.
/// - Near: tiles close to the camera switch to 64 m chunks with the exact tree meshes
///   (one MultiMesh per species variant).
/// - Proxies: untouched trees within a few dozen metres of the player become full
///   <see cref="TreeView"/>s (collider, chopping) via <see cref="TreeManager.AddProxy"/>, and
///   their instance is hidden. The first hit claims the tree into the sim (see TreeClaims).
/// Claimed trees are drawn by TreeManager from sim data and never by the forest again.
/// </summary>
public partial class ForestView : Node3D
{
    public static ForestView? Instance { get; private set; }

    private static readonly CVar<float> NearRadius = new CVar<float>("forest.near", 140f, "Tiles within this distance (m) draw detailed trees").WithRange(0f, 2000f);
    private static readonly CVar<float> ViewDistance = new CVar<float>("forest.view", 1100f, "Trees further than this (m) are not drawn").WithRange(100f, 10000f);
    private static readonly CVar<float> ProxyRadius = new CVar<float>("forest.proxy", 32f, "Trees within this distance (m) of a player become full, choppable trees").WithRange(5f, 200f);
    private static readonly CVar<int> ProxyBudget = new CVar<int>("forest.proxy_budget", 6, "Max trees turned into full trees per frame").WithRange(1, 200);
    private static readonly CVar<float> ProxyMs = new CVar<float>("forest.proxy_ms", 1.5f, "Stop creating full trees after this many ms in a frame").WithRange(0.1f, 50f);
    private static readonly CVar<int> BuildBudget = new CVar<int>("forest.budget", 2, "Max forest tiles/chunks built per frame").WithRange(1, 64);
    private static readonly CVar<bool> FarShadows = new("forest.far_shadows", false, "Distant trees cast shadows (costly)");

    private const int TileChunks = 4;

    private sealed class Tile
    {
        public int Tx, Tz;
        public readonly Dictionary<(int, int), List<ForestTree>> Chunks = new();
        public readonly Dictionary<int, ForestTree> ById = new();
        public readonly List<MultiMeshInstance3D> Far = new();
        public readonly Dictionary<int, (MultiMesh Mm, int Index)> FarIndex = new();
        public readonly Dictionary<(int, int), NearChunk> Near = new();
        public int TreeCount;
    }

    private sealed class NearChunk
    {
        public readonly List<MultiMeshInstance3D> Meshes = new();
        public readonly Dictionary<int, (MultiMesh Mm, int Index)> Index = new();
    }

    private WorldMap _map = null!;
    private ForestGen _gen = null!;
    private readonly Dictionary<(int, int), Tile> _tiles = new();
    private readonly HashSet<int> _proxied = new();
    private readonly HashSet<int> _hidden = new();
    private int _tilesPerSide;
    private bool _started;
    private int _proxyWarm;
    private float _tileSize;

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        _map = Game.Instance.Sim.World;
        _gen = _map.Forest;
        _tileSize = _gen.ChunkSize * TileChunks;
        _tilesPerSide = (_gen.ChunksPerSide + TileChunks - 1) / TileChunks;
        Game.Instance.Events.Subscribe<TreeClaimed>(OnClaimed);
        Game.Instance.Events.Subscribe<StateLoaded>(OnStateLoaded);
        TreePrototypes.Clear();
        // Build every prototype up front so the first sight of a variant doesn't hitch.
        foreach (string species in _gen.Species)
        {
            if (TreeSpeciesDb.Get(species).IsCanopy) TreePrototypes.Far(species);
            for (int v = 0; v < _gen.VariantsFor(species); v++) TreePrototypes.Near(species, v);
        }
    }

    public override void _ExitTree()
    {
        Game.Instance.Events.Unsubscribe<TreeClaimed>(OnClaimed);
        Game.Instance.Events.Unsubscribe<StateLoaded>(OnStateLoaded);
        if (Instance == this) Instance = null;
    }

    private void OnStateLoaded(StateLoaded e)
    {
        // Claims changed: rebuild everything (TreeManager already dropped its proxies).
        foreach (var tile in _tiles.Values) FreeTile(tile);
        _tiles.Clear();
        _pending.Clear(); // results would be for the old claims; let them finish and drop them
        _proxied.Clear();
        _hidden.Clear();
        _started = false;
    }

    private void OnClaimed(TreeClaimed e)
    {
        _proxied.Remove(e.SourceId);
        SetHidden(e.SourceId, true); // drawn by TreeManager from now on
    }

    public override void _Process(double delta)
    {
        var cam = GetViewport().GetCamera3D();
        if (cam == null) return;
        Vector3 c = cam.GlobalPosition;
        using (Profiler.Measure("Forest.Stream")) Stream(c);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        using (Profiler.Measure("Forest.Proxies")) UpdateProxies(PlayerController.Local?.GlobalPosition ?? c);
        if (_proxyWarm > 30) _maxProxyFrameMs = Math.Max(_maxProxyFrameMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        else _proxyWarm++;
    }

    // ------------------------------------------------------------------ tiles and chunks

    private void Stream(Vector3 c)
    {
        // First frame: build everything near the spawn at once so the game never starts in an empty field.
        int budget = _started ? BuildBudget.Value : 400;
        float firstRadius = _started ? float.MaxValue : NearRadius.Value + 300f;
        bool first = !_started;
        _started = true;
        float view = ViewDistance.Value, near = NearRadius.Value;
        // Nearest tiles first so the area around you appears before the horizon.
        var order = new List<(float D, int Tx, int Tz)>();
        for (int tz = 0; tz < _tilesPerSide; tz++)
        for (int tx = 0; tx < _tilesPerSide; tx++)
            order.Add((DistanceToRect(c.X, c.Z, _map.Origin + tx * _tileSize, _map.Origin + tz * _tileSize, _tileSize), tx, tz));
        order.Sort((a, b) => a.D.CompareTo(b.D));

        foreach (var (d, tx, tz) in order)
        {
            _tiles.TryGetValue((tx, tz), out var tile);
            if (d > view + 64f)
            {
                if (tile != null) { FreeTile(tile); _tiles.Remove((tx, tz)); }
                continue;
            }
            if (tile == null)
            {
                if (budget <= 0 || d > firstRadius) continue;
                Dictionary<(int, int), List<ForestTree>>? generated;
                if (!first)
                {
                    // Placement runs on a worker thread; only the MultiMesh upload happens here.
                    if (!_pending.TryGetValue((tx, tz), out var task))
                    {
                        if (_pending.Count < MaxPending)
                        {
                            int ptx = tx, ptz = tz;
                            _pending[(tx, tz)] = Task.Run(() => GenerateTile(ptx, ptz));
                        }
                        continue;
                    }
                    if (!task.IsCompleted) continue;
                    _pending.Remove((tx, tz));
                    generated = task.Result;
                }
                else generated = GenerateTile(tx, tz);
                tile = BuildTile(tx, tz, generated);
                _tiles[(tx, tz)] = tile;
                budget--;
            }
            bool wantNear = d < near;
            if (wantNear)
            {
                foreach (var (key, trees) in tile.Chunks)
                {
                    if (tile.Near.ContainsKey(key)) continue;
                    if (budget <= 0) break;
                    tile.Near[key] = BuildNearChunk(trees);
                    budget--;
                }
                bool ready = tile.Near.Count == tile.Chunks.Count;
                foreach (var f in tile.Far) f.Visible = !ready;
            }
            else
            {
                if (tile.Near.Count > 0) { foreach (var n in tile.Near.Values) FreeNear(n); tile.Near.Clear(); }
                foreach (var f in tile.Far) f.Visible = true;
            }
        }
    }

    private double _maxTileMs, _maxChunkMs, _maxProxyFrameMs;

    private const int MaxPending = 4;
    private readonly Dictionary<(int, int), Task<Dictionary<(int, int), List<ForestTree>>>> _pending = new();

    /// <summary>Tree placement for a tile. Pure and thread-safe (runs on a worker thread).</summary>
    private Dictionary<(int, int), List<ForestTree>> GenerateTile(int tx, int tz)
    {
        var chunks = new Dictionary<(int, int), List<ForestTree>>();
        for (int j = 0; j < TileChunks; j++)
        for (int i = 0; i < TileChunks; i++)
        {
            int cx = tx * TileChunks + i, cz = tz * TileChunks + j;
            if (_gen.ValidChunk(cx, cz)) chunks[(cx, cz)] = _gen.TreesInChunk(cx, cz);
        }
        return chunks;
    }

    private Tile BuildTile(int tx, int tz, Dictionary<(int, int), List<ForestTree>> generated)
    {
        using var _ = Profiler.Measure("Forest.BuildTile");
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return BuildTileInner(tx, tz, generated); }
        finally { if (_started) _maxTileMs = Math.Max(_maxTileMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds); }
    }

    private Tile BuildTileInner(int tx, int tz, Dictionary<(int, int), List<ForestTree>> generated)
    {
        var tile = new Tile { Tx = tx, Tz = tz };
        var claimed = Game.Instance.Sim.State.ClaimedSources;
        var bySpecies = new Dictionary<string, List<ForestTree>>();
        foreach (var ((cx, cz), trees) in generated)
        {
            trees.RemoveAll(t => claimed.Contains(t.SourceId));
            tile.Chunks[(cx, cz)] = trees;
            foreach (var t in trees)
            {
                tile.ById[t.SourceId] = t;
                // Young trees and shrubs are too small to see from the far ranges: near chunks only (saves draw calls).
                if (!TreeSpeciesDb.Get(t.Species).IsCanopy) continue;
                if (!bySpecies.TryGetValue(t.Species, out var list)) bySpecies[t.Species] = list = new();
                list.Add(t);
            }
        }
        foreach (var (species, list) in bySpecies)
        {
            var mm = MakeMultiMesh(TreePrototypes.Far(species), list, tile.FarIndex);
            var mi = new MultiMeshInstance3D
            {
                Name = $"Far{tx}_{tz}_{species}", Multimesh = mm,
                CastShadow = FarShadows.Value ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
            };
            AddChild(mi);
            tile.Far.Add(mi);
        }
        tile.TreeCount = tile.ById.Count;
        return tile;
    }

    private NearChunk BuildNearChunk(List<ForestTree> trees)
    {
        using var _ = Profiler.Measure("Forest.BuildChunk");
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return BuildNearChunkInner(trees); }
        finally { _maxChunkMs = Math.Max(_maxChunkMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds); }
    }

    private NearChunk BuildNearChunkInner(List<ForestTree> trees)
    {
        var chunk = new NearChunk();
        foreach (var group in trees.GroupBy(t => (t.Species, t.Variant)))
        {
            var mm = MakeMultiMesh(TreePrototypes.Near(group.Key.Species, group.Key.Variant), group.ToList(), chunk.Index);
            var mi = new MultiMeshInstance3D { Multimesh = mm };
            AddChild(mi);
            chunk.Meshes.Add(mi);
        }
        return chunk;
    }

    private MultiMesh MakeMultiMesh(Mesh mesh, List<ForestTree> trees, Dictionary<int, (MultiMesh, int)> index)
    {
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = trees.Count };
        var buffer = new float[trees.Count * 12];
        for (int i = 0; i < trees.Count; i++)
        {
            var t = trees[i];
            var xf = _hidden.Contains(t.SourceId) ? Hidden : TransformOf(t);
            WriteTransform(buffer, i, xf);
            index[t.SourceId] = (mm, i);
        }
        mm.Buffer = buffer;
        return mm;
    }

    private static readonly Transform3D Hidden = new(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), new Vector3(0, -10000, 0));

    private static Transform3D TransformOf(ForestTree t) =>
        new(new Basis(Vector3.Up, t.Yaw).Scaled(Vector3.One * t.Scale), new Vector3(t.X, t.Y, t.Z));

    private static void WriteTransform(float[] b, int i, Transform3D t)
    {
        int o = i * 12;
        b[o + 0] = t.Basis.X.X; b[o + 1] = t.Basis.Y.X; b[o + 2] = t.Basis.Z.X; b[o + 3] = t.Origin.X;
        b[o + 4] = t.Basis.X.Y; b[o + 5] = t.Basis.Y.Y; b[o + 6] = t.Basis.Z.Y; b[o + 7] = t.Origin.Y;
        b[o + 8] = t.Basis.X.Z; b[o + 9] = t.Basis.Y.Z; b[o + 10] = t.Basis.Z.Z; b[o + 11] = t.Origin.Z;
    }

    private static void FreeNear(NearChunk n) { foreach (var m in n.Meshes) m.QueueFree(); }

    private static void FreeTile(Tile tile)
    {
        foreach (var f in tile.Far) f.QueueFree();
        foreach (var n in tile.Near.Values) FreeNear(n);
    }

    private Tile? TileOf(int sourceId)
    {
        if (_gen.Get(sourceId) is not { } t) return null;
        var (cx, cz) = _gen.ChunkAt(t.X, t.Z);
        return _tiles.GetValueOrDefault((cx / TileChunks, cz / TileChunks));
    }

    /// <summary>Hide/show one generated tree's instance (it's a proxy or has been claimed).</summary>
    private void SetHidden(int sourceId, bool hidden)
    {
        if (hidden) _hidden.Add(sourceId); else _hidden.Remove(sourceId);
        var tile = TileOf(sourceId);
        if (tile == null || !tile.ById.TryGetValue(sourceId, out var tree)) return;
        var xf = hidden ? Hidden : TransformOf(tree);
        if (tile.FarIndex.TryGetValue(sourceId, out var f)) f.Mm.SetInstanceTransform(f.Index, xf);
        foreach (var n in tile.Near.Values)
            if (n.Index.TryGetValue(sourceId, out var e)) e.Mm.SetInstanceTransform(e.Index, xf);
    }

    // ------------------------------------------------------------------ proxies

    private void UpdateProxies(Vector3 p)
    {
        var trees = TreeManager.Instance;
        if (trees == null) return;
        float radius = ProxyRadius.Value, keep = radius + 6f;
        var claimed = Game.Instance.Sim.State.ClaimedSources;

        // Release proxies we walked away from.
        List<int>? release = null;
        foreach (int id in _proxied)
            if (_gen.Get(id) is not { } t || Flat(t, p) > keep) (release ??= new()).Add(id);
        if (release != null)
            foreach (int id in release)
            {
                _proxied.Remove(id);
                trees.RemoveProxy(id);
                if (!claimed.Contains(id)) SetHidden(id, false);
            }

        // Promote the nearest untouched trees, a few per frame.
        var (pcx, pcz) = _gen.ChunkAt(p.X, p.Z);
        int span = (int)MathF.Ceiling(radius / _gen.ChunkSize);
        var candidates = new List<(float D, ForestTree T)>();
        for (int cz = pcz - span; cz <= pcz + span; cz++)
        for (int cx = pcx - span; cx <= pcx + span; cx++)
        {
            if (!_tiles.TryGetValue((cx / TileChunks, cz / TileChunks), out var tile) || cx < 0 || cz < 0) continue;
            if (!tile.Chunks.TryGetValue((cx, cz), out var list)) continue;
            foreach (var t in list)
            {
                if (_proxied.Contains(t.SourceId) || claimed.Contains(t.SourceId)) continue;
                float d = Flat(t, p);
                if (d <= radius) candidates.Add((d, t));
            }
        }
        candidates.Sort((a, b) => a.D.CompareTo(b.D));
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < Math.Min(ProxyBudget.Value, candidates.Count); i++)
        {
            // Time budget too: full trees are expensive, and a frame hitch is worse than a late tree.
            if (i > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds > ProxyMs.Value) break;
            var t = candidates[i].T;
            _proxied.Add(t.SourceId);
            trees.AddProxy(t);
            SetHidden(t.SourceId, true);
        }
    }

    private static float Flat(ForestTree t, Vector3 p) => MathF.Sqrt((t.X - p.X) * (t.X - p.X) + (t.Z - p.Z) * (t.Z - p.Z));

    private static float DistanceToRect(float px, float pz, float x0, float z0, float size)
    {
        float dx = MathF.Max(0, MathF.Max(x0 - px, px - (x0 + size)));
        float dz = MathF.Max(0, MathF.Max(z0 - pz, pz - (z0 + size)));
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ------------------------------------------------------------------ console

    [ConCommand("forest.info", "Forest streaming stats")]
    private static string Info()
    {
        var f = Instance;
        if (f == null) return "No forest.";
        int trees = f._tiles.Values.Sum(t => t.TreeCount);
        int nearChunks = f._tiles.Values.Sum(t => t.Near.Count);
        int meshes = f._tiles.Values.Sum(t => t.Far.Count(m => m.Visible) + t.Near.Values.Sum(n => n.Meshes.Count));
        string slowest = $"Slowest: tile {f._maxTileMs:0.00} ms, near chunk {f._maxChunkMs:0.00} ms, proxy frame {f._maxProxyFrameMs:0.00} ms (since last forest.info)";
        f._maxTileMs = f._maxChunkMs = f._maxProxyFrameMs = 0;
        return $"Tiles loaded {f._tiles.Count}/{f._tilesPerSide * f._tilesPerSide} ({trees} trees), near chunks {nearChunks}, " +
               $"multimesh draws {meshes}, full trees (proxies) {f._proxied.Count}, claimed {Game.Instance.Sim.State.ClaimedSources.Count}\n" + slowest;
    }

    [ConCommand("forest.count", "Count every generated tree on the map (slow on big maps)")]
    private static string Count()
    {
        var gen = Game.Instance.Sim.World.Forest;
        int total = 0;
        var perSpecies = new Dictionary<string, int>();
        for (int cz = 0; cz < gen.ChunksPerSide; cz++)
        for (int cx = 0; cx < gen.ChunksPerSide; cx++)
            foreach (var t in gen.TreesInChunk(cx, cz))
            {
                total++;
                perSpecies[t.Species] = perSpecies.GetValueOrDefault(t.Species) + 1;
            }
        return $"{total} trees: " + string.Join(", ", perSpecies.Select(kv => $"{kv.Key} {kv.Value}"));
    }
}
