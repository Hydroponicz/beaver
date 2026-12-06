using System.Collections.Generic;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Godot;

namespace Beaver.Trees;

/// <summary>
/// Teaches felling without words, like a forester's spray paint:
/// - aiming at an un-notched tree: a faint arrow toward you = "notch here and it falls this way";
/// - once the face notch is made: a solid arrow as long as the tree (where it will land) and a
///   blue paint line on the opposite side of the trunk = "back cut here".
/// Presentation only and per player (co-op friends each choose their own setting).
/// </summary>
public partial class FellingGuide : Node3D
{
    public static readonly CVar<int> Mode = new CVar<int>("guide.felling", 1,
        "Felling guide: 0 = off, 1 = until learned (default), 2 = always", CVarFlags.Archive).WithRange(0, 2);
    public static readonly CVar<int> Learned = new CVar<int>("guide.learned", 0,
        "Trees felled with proper technique (notch + back cut). Mode 1 hides the guide after guide.learn_target", CVarFlags.Archive).WithRange(0, 1000000);
    private static readonly CVar<int> LearnTarget = new CVar<int>("guide.learn_target", 3,
        "Directed fells before the guide turns itself off (mode 1)").WithRange(1, 100);
    private static readonly CVar<float> FocusDistance = new CVar<float>("guide.focus_distance", 10f,
        "Keep guiding a tree you've cut while you walk around it, up to this far away (m)").WithRange(1f, 100f);

    private static readonly Color ArrowColor = new("F2B544");
    private static readonly Color BackCutColor = new("6FC3FF");

    private MeshInstance3D _arrow = null!;
    private MeshInstance3D _backCut = null!;
    private StandardMaterial3D _arrowMat = null!;
    private int _focusTree = -1;
    private (int Tree, float Length) _arrowKey = (-1, 0);
    private (int Tree, float Face) _backCutKey = (-1, 0);
    private float _time;

    public static bool Enabled => Mode.Value == 2 || (Mode.Value == 1 && Learned.Value < LearnTarget.Value);

    public override void _Ready()
    {
        _arrowMat = PaintMaterial(ArrowColor);
        _arrow = new MeshInstance3D { Name = "Arrow", TopLevel = true, MaterialOverride = _arrowMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false };
        _backCut = new MeshInstance3D { Name = "BackCut", TopLevel = true, MaterialOverride = PaintMaterial(BackCutColor), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false };
        AddChild(_arrow);
        AddChild(_backCut);
        Game.Instance.Events.Subscribe<TreeHit>(OnHit);
        Game.Instance.Events.Subscribe<TreeFelled>(OnFelled);
    }

    public override void _ExitTree()
    {
        Game.Instance.Events.Unsubscribe<TreeHit>(OnHit);
        Game.Instance.Events.Unsubscribe<TreeFelled>(OnFelled);
    }

    private static StandardMaterial3D PaintMaterial(Color c) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoColor = c,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };

    private void OnHit(TreeHit e)
    {
        if (e.PlayerId == Simulation.LocalPlayerId) _focusTree = e.TreeId;
    }

    private void OnFelled(TreeFelled e)
    {
        if (e.TreeId == _focusTree) _focusTree = -1;
        if (e.PlayerId != Simulation.LocalPlayerId || !e.Directed) return;
        bool wasShowing = Enabled;
        Learned.Value = Learned.Value + 1;
        // Never switch the guide off silently: say so, and how to bring it back.
        if (wasShowing && !Enabled) Beaver.UI.Hints.Instance?.Show("guide_off", force: true);
    }

    public override void _Process(double delta)
    {
        using var _ = Profiler.Measure("FellingGuide");
        _time += (float)delta;
        _arrow.Visible = false;
        _backCut.Visible = false;
        if (!Enabled || TreeManager.Instance is not { } trees || PlayerController.Local is not { } player) return;

        // Which tree: the one under the crosshair, else the one we've been chopping.
        var target = player.Tool.Target;
        TreeData? tree = null;
        bool aiming = false;
        if (target is { IsBranch: false } t && trees.Data(t.TreeId) is { State: TreeState.Standing } aimed)
        {
            tree = aimed;
            aiming = true;
        }
        else if (_focusTree >= 0 && trees.Data(_focusTree) is { State: TreeState.Standing } focused
                 && new Vector3(focused.X, focused.Y, focused.Z).DistanceTo(player.GlobalPosition) <= FocusDistance.Value)
            tree = focused;
        if (tree == null || trees.ViewOf(tree.Id) is not { } view) return;

        float fallAngle;
        float alpha;
        if (tree.FaceAngle is float face)
        {
            fallAngle = face;
            alpha = 0.55f;
            ShowBackCut(tree, view, face);
        }
        else if (aiming)
        {
            // Preview: notching this side makes it fall toward you.
            fallAngle = target!.Value.Angle;
            alpha = 0.16f + 0.08f * Mathf.Sin(_time * 4f);
        }
        else return;

        ShowArrow(tree, view, fallAngle, alpha);
    }

    private void ShowArrow(TreeData tree, TreeView view, float angle, float alpha)
    {
        if (_arrowKey != (tree.Id, tree.Height))
        {
            _arrow.Mesh = BuildArrow(tree.BaseRadius + 0.35f, tree.Height);
            _arrowKey = (tree.Id, tree.Height);
        }
        var localDir = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
        var dir = (view.GlobalBasis * localDir).Normalized();
        var z = dir.Cross(Vector3.Up).Normalized();
        _arrow.GlobalTransform = new Transform3D(new Basis(dir, Vector3.Up, z), view.GlobalPosition + Vector3.Up * 0.04f);
        _arrowMat.AlbedoColor = ArrowColor with { A = alpha };
        _arrow.Visible = true;
    }

    private void ShowBackCut(TreeData tree, TreeView view, float face)
    {
        if (_backCutKey != (tree.Id, face))
        {
            _backCut.Mesh = BuildBackCutLine(tree, face);
            _backCutKey = (tree.Id, face);
        }
        _backCut.GlobalTransform = view.GlobalTransform;
        _backCut.Visible = true;
    }

    /// <summary>Flat arrow on the ground along +X, from <paramref name="start"/> to <paramref name="end"/> metres.</summary>
    private static ArrayMesh BuildArrow(float start, float end)
    {
        const float shaftHalf = 0.12f, headHalf = 0.45f, headLength = 0.9f;
        float headStart = Mathf.Max(start + 0.2f, end - headLength);
        var v = new List<Vector3>
        {
            new(start, 0, -shaftHalf), new(headStart, 0, -shaftHalf), new(headStart, 0, shaftHalf),
            new(start, 0, -shaftHalf), new(headStart, 0, shaftHalf), new(start, 0, shaftHalf),
            new(headStart, 0, -headHalf), new(end, 0, 0), new(headStart, 0, headHalf),
        };
        return Surface(v);
    }

    /// <summary>A painted band around the back of the trunk, a little above the face notch.</summary>
    private static ArrayMesh BuildBackCutLine(TreeData tree, float face)
    {
        var grid = tree.GridOrPristine();
        // Find the notch height: the band cut deepest on the face side (search the lower 2 m).
        int best = 0;
        float bestDepth = -1;
        for (int b = 0; b < Mathf.Min(grid.Bands, (int)(2f / grid.BandHeight)); b++)
        {
            float d = grid.DepthAt(b, face);
            if (d > bestDepth) { bestDepth = d; best = b; }
        }
        float h = (best + 0.5f) * grid.BandHeight + 0.05f;
        float r = grid.OriginalRadiusAtHeight(h) + 0.012f;
        const float halfHeight = 0.03f;
        const int segments = 10;
        float back = face + Mathf.Pi, spread = Mathf.DegToRad(55f);
        var v = new List<Vector3>();
        for (int i = 0; i < segments; i++)
        {
            float a0 = back - spread + 2 * spread * i / segments;
            float a1 = back - spread + 2 * spread * (i + 1) / segments;
            var p0 = new Vector3(Mathf.Cos(a0) * r, 0, Mathf.Sin(a0) * r);
            var p1 = new Vector3(Mathf.Cos(a1) * r, 0, Mathf.Sin(a1) * r);
            var lo = Vector3.Up * (h - halfHeight);
            var hi = Vector3.Up * (h + halfHeight);
            v.AddRange(new[] { p0 + lo, p1 + lo, p1 + hi, p0 + lo, p1 + hi, p0 + hi });
        }
        return Surface(v);
    }

    private static ArrayMesh Surface(List<Vector3> verts)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    // ------------------------------------------------------------------ console

    [ConCommand("guide.reset", "Show the felling guide again (resets the learned counter)")]
    private static string ResetCmd()
    {
        Learned.Value = 0;
        return $"Felling guide will show until you've felled {LearnTarget.Value} trees with notch + back cut.";
    }

    [ConCommand("guide.status", "Is the felling guide showing, and why")]
    private static string StatusCmd() =>
        $"mode {Mode.Value} ({(Mode.Value == 0 ? "off" : Mode.Value == 1 ? "until learned" : "always")}), learned {Learned.Value}/{LearnTarget.Value} → {(Enabled ? "showing" : "hidden")}";
}
