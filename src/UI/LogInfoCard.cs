using System;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Tools;
using Beaver.Trees;
using Godot;

namespace Beaver.UI;

/// <summary>
/// "Timber card": size, weight and value of the tree or log you look at or drag, so big trees read
/// as heavy and valuable at a glance. With the axe on a log it also previews the buck cut: the two
/// pieces' weights, and a painted ring on the log where it would split. Display only (no input), so
/// it works the same on every device.
/// </summary>
public partial class LogInfoCard : Control
{
    private static readonly CVar<bool> Enabled = new("ui.log_info", true, "Show the size/weight/value card for the tree or log you aim at", CVarFlags.Archive);
    private static readonly CVar<float> InspectRange = new CVar<float>("ui.inspect_range", 9f, "How far away (m) you can read a tree or log's card").WithRange(1f, 50f);
    private static readonly CVar<bool> CutRing = new("ui.cut_ring", true, "Paint a ring on the log where the axe would buck it", CVarFlags.Archive);

    private static readonly CVar<bool> DebugBands = new("ui.log_info_debug", false, "Show band numbers on the bucking preview");

    public static readonly Color LightColor = new("7DD96A");
    public static readonly Color HeavyColor = new("F2C14E");
    public static readonly Color TooHeavyColor = new("F0604D");

    private PanelContainer _panel = null!;
    private Label _title = null!, _size = null!, _weight = null!, _weightNote = null!, _value = null!, _cut = null!, _order = null!;
    private ColorRect _barBack = null!, _barFill = null!, _tickLight = null!, _tickCap = null!;
    private MeshInstance3D? _ring;
    private StandardMaterial3D? _ringMaterial;

    /// <summary>What the card describes this frame (for the console and tests).</summary>
    public static string? Current { get; private set; }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);

        _panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.08f, 0.07f, 0.72f),
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
            ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 10, ContentMarginBottom = 10,
        });
        AddChild(_panel);
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 2);
        _panel.AddChild(box);

        _title = MakeLabel(20, new Color("F4EBD9"));
        _size = MakeLabel(16, new Color(0.85f, 0.85f, 0.8f));
        box.AddChild(_title);
        box.AddChild(_size);

        var weightRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        weightRow.AddThemeConstantOverride("separation", 10);
        _weight = MakeLabel(24, Colors.White);
        _weight.CustomMinimumSize = new Vector2(92, 0);
        weightRow.AddChild(_weight);
        // Weight meter: fill = mass vs. what you can drag; ticks at "light" and "too heavy".
        _barBack = new ColorRect { Color = new Color(1, 1, 1, 0.12f), CustomMinimumSize = new Vector2(170, 12), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        _barFill = new ColorRect { MouseFilter = MouseFilterEnum.Ignore };
        _tickLight = new ColorRect { Color = new Color(1, 1, 1, 0.55f), MouseFilter = MouseFilterEnum.Ignore };
        _tickCap = new ColorRect { Color = new Color(1, 1, 1, 0.85f), MouseFilter = MouseFilterEnum.Ignore };
        _barBack.AddChild(_barFill);
        _barBack.AddChild(_tickLight);
        _barBack.AddChild(_tickCap);
        weightRow.AddChild(_barBack);
        box.AddChild(weightRow);

        _weightNote = MakeLabel(16, Colors.White);
        _value = MakeLabel(20, new Color("F2D16B"));
        _cut = MakeLabel(18, Colors.White);
        box.AddChild(_weightNote);
        box.AddChild(_value);
        _order = MakeLabel(17, UiStyle.Good);
        box.AddChild(_order);
        box.AddChild(_cut);
    }

    public override void _ExitTree()
    {
        if (_ring != null && IsInstanceValid(_ring)) _ring.QueueFree();
        Current = null;
    }

    private static Label MakeLabel(int size, Color color)
    {
        var l = new Label { MouseFilter = MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.7f));
        l.AddThemeConstantOverride("outline_size", 4);
        return l;
    }

    public static Color ColorOf(WeightClass c) => c switch
    {
        WeightClass.Light => LightColor,
        WeightClass.Heavy => HeavyColor,
        _ => TooHeavyColor,
    };

    public static string Weight(double kg) => kg < 995 ? $"{kg:0} kg" : $"{kg / 1000:0.0#} t";

    // ------------------------------------------------------------------ per frame

    public override void _Process(double delta)
    {
        using var _ = Profiler.Measure("UI.LogInfo");
        var subject = Enabled.Value && !Game.Instance.GameplayInputBlocked && Beaver.Player.PlayerController.Local?.InVehicle != true ? FindSubject() : null;
        _panel.Visible = subject != null;
        Current = null;
        bool ringShown = false;
        if (subject is { } s)
        {
            Fill(s.Tree, s.Span, s.Dragging);
            ringShown = s.Cut is { } cut && ShowCutPreview(s.Tree, s.Span, cut.Band, cut.Piece);
            if (!ringShown) _cut.Visible = false;
            Place();
        }
        if (_ring != null) _ring.Visible = ringShown && CutRing.Value;
    }

    private readonly record struct Subject(TreeData Tree, TrunkSpan Span, bool Dragging, (int Band, TreePiece Piece)? Cut);

    /// <summary>Dragged log first, then the axe target, then whatever tree/log is under the crosshair.</summary>
    private Subject? FindSubject()
    {
        var player = PlayerController.Local;
        var trees = TreeManager.Instance;
        if (player == null || trees == null) return null;

        if (player.Dragger.Dragged is { } dragged && IsInstanceValid(dragged))
            return Resolve(trees, dragged.TreeId, dragged.Span.Start, dragging: true, cut: null);

        if (player.Tool?.Target is { } t && !t.IsBranch)
        {
            (int, TreePiece)? cut = null;
            if (t.Frame is TreePiece piece && trees.Data(t.TreeId) is { } td)
                cut = (Math.Clamp((int)(t.Height / td.GridOrPristine().BandHeight), 0, td.GridOrPristine().Bands - 1), piece);
            return Resolve(trees, t.TreeId, t.PieceStart, dragging: false, cut);
        }

        // Look-at inspect: a ray from the camera into trees and logs.
        var cam = GetViewport().GetCamera3D();
        if (cam == null) return null;
        var from = cam.GlobalPosition;
        var to = from - cam.GlobalBasis.Z * (InspectRange.Value + player.GlobalPosition.DistanceTo(from));
        var query = PhysicsRayQueryParameters3D.Create(from, to, Layers.Choppable, new Godot.Collections.Array<Rid> { player.GetRid() });
        var hit = cam.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Node node) return null;
        if (((Vector3)hit["position"]).DistanceTo(player.GlobalPosition) > InspectRange.Value) return null;
        if (!node.HasMeta(TreeMeta.TreeId)) return null;
        int start = node.HasMeta(TreeMeta.PieceStart) ? node.GetMeta(TreeMeta.PieceStart).AsInt32() : 0;
        return Resolve(trees, node.GetMeta(TreeMeta.TreeId).AsInt32(), start, dragging: false, cut: null);
    }

    private static Subject? Resolve(TreeManager trees, int treeId, int pieceStart, bool dragging, (int, TreePiece)? cut)
    {
        if (trees.Data(treeId) is not { } tree) return null;
        TrunkSpan? span = tree.State == TreeState.Standing
            ? new TrunkSpan(0, tree.GridOrPristine().Bands)
            : tree.Pieces.Find(p => p.Start == pieceStart);
        if (span == null || span.IsStump) return null; // stumps are worth nothing
        return new Subject(tree, span, dragging, cut);
    }

    private void Fill(TreeData tree, TrunkSpan span, bool dragging)
    {
        var info = LogInfo.For(tree, span, SkillDb.Mult(Game.Instance.Sim.State, "log_price"));
        var cls = LogDragger.ClassOf(info.Mass);
        string species = Capitalize(string.IsNullOrEmpty(tree.SpeciesDef.Name) ? tree.Species : tree.SpeciesDef.Name);
        _title.Text = info.Standing ? $"{species} tree" : dragging ? $"{species} log (in tow)" : $"{species} log";
        _size.Text = $"{info.Length:0.0} m long  ·  Ø {info.Diameter * 100:0} cm";
        _weight.Text = (info.Standing ? "~" : "") + Weight(info.Mass);
        _weight.AddThemeColorOverride("font_color", ColorOf(cls));

        // Meter scale: the "too heavy" line sits at 80% of the bar.
        float cap = (float)LogDragger.Capacity, full = cap / 0.8f;
        float w = _barBack.CustomMinimumSize.X, h = _barBack.CustomMinimumSize.Y;
        _barFill.Color = ColorOf(cls);
        _barFill.Size = new Vector2(w * Mathf.Clamp((float)info.Mass / full, 0.03f, 1f), h);
        _tickLight.Position = new Vector2(w * (float)LogDragger.LightMass / full - 1, -2);
        _tickLight.Size = new Vector2(2, h + 4);
        _tickCap.Position = new Vector2(w * 0.8f - 1, -3);
        _tickCap.Size = new Vector2(2, h + 6);

        int speed = Mathf.RoundToInt(LogDragger.SpeedFor(info.Mass) * 100);
        _weightNote.Text = cls switch
        {
            WeightClass.Light => "Light: easy to drag, you can still sprint",
            WeightClass.Heavy => $"Heavy: drags at {speed}% walking speed{(LogDragger.SprintFor(info.Mass) < 0.05f ? ", no sprinting" : "")}",
            _ => info.Standing ? "Too heavy to drag whole: buck it after felling" : "Too heavy to drag: buck it (may slide downhill)",
        };
        _weightNote.AddThemeColorOverride("font_color", ColorOf(cls));

        _value.Text = info.Standing
            ? $"Worth ~{NumberFormat.Money(info.ValueLimbed)} as limbed logs"
            : info.Limbed
                ? $"Worth {NumberFormat.Money(info.ValueNow)}  (limbed)"
                : $"Worth {NumberFormat.Money(info.ValueNow)}  ·  {NumberFormat.Money(info.ValueLimbed)} if limbed";
        _order.Text = OrderLine(info);
        _order.Visible = _order.Text.Length > 0;
        Current = $"{_title.Text} | {_size.Text} | {_weight.Text} {cls} | {_weightNote.Text} | {_value.Text}" + (_order.Visible ? $" | {_order.Text}" : "");
    }

    /// <summary>Does this log fill one of your Foreman's Office orders (or would it, once limbed)?</summary>
    private string OrderLine(LogInfo info)
    {
        if (info.Standing) return "";
        var state = Game.Instance.Sim.State;
        if (Orders.TakenFor(state, info.Species, info.Length, info.Diameter, info.Limbed) is { } o)
        {
            _order.AddThemeColorOverride("font_color", UiStyle.Good);
            return $"Fits your {o.Client} order ({o.Delivered}/{o.Count}): sell it at the yard";
        }
        if (!info.Limbed && Orders.TakenFor(state, info.Species, info.Length, info.Diameter, true) is { } l)
        {
            _order.AddThemeColorOverride("font_color", OrderBoard.Accent);
            return $"Limb it to fit your {l.Client} order";
        }
        return "";
    }

    /// <summary>Shows where the axe would buck this log, and what the two pieces would weigh.</summary>
    private bool ShowCutPreview(TreeData tree, TrunkSpan span, int aimBand, TreePiece piece)
    {
        var grid = tree.GridOrPristine();
        int min = ChopRules.MinLogBands.Value;
        // Once a cut is started, the log splits at the deepest point, not wherever you aim next.
        int band = aimBand;
        if (tree.Grid != null && span.Length > 2 * min)
        {
            var (weak, fraction) = grid.Weakest(span.Start + min, span.End - min);
            if (weak >= 0 && fraction < 0.97f) band = weak;
        }
        _cut.Visible = true;
        if (LogInfo.SplitAt(span, band, min) is not { } split)
        {
            _cut.Text = "Too close to the end to buck here";
            _cut.AddThemeColorOverride("font_color", new Color(0.8f, 0.8f, 0.8f));
            Current += " | cut: too close to the end";
            return false;
        }
        double a = LogInfo.MassOf(tree, split.A), b = LogInfo.MassOf(tree, split.B);
        var ca = LogDragger.ClassOf(a);
        var cb = LogDragger.ClassOf(b);
        float la = split.A.Length * grid.BandHeight, lb = split.B.Length * grid.BandHeight;
        _cut.Text = $"Buck here:  {la:0.0} m · {Weight(a)}   |   {lb:0.0} m · {Weight(b)}" + (DebugBands.Value ? $"  [aim {aimBand} cut {band}]" : "");
        var worst = (WeightClass)Math.Max((int)ca, (int)cb);
        _cut.AddThemeColorOverride("font_color", ColorOf(worst));
        Current += $" | cut: {Weight(a)} {ca} / {Weight(b)} {cb} (aim band {aimBand}, cut band {band})";

        if (!CutRing.Value) return true;
        EnsureRing();
        float r = grid.OriginalRadiusAtHeight((band + 0.5f) * grid.BandHeight);
        var torus = (TorusMesh)_ring!.Mesh;
        torus.InnerRadius = r * 1.03f;
        torus.OuterRadius = r * 1.03f + Mathf.Clamp(r * 0.12f, 0.02f, 0.06f);
        _ringMaterial!.AlbedoColor = ColorOf(worst);
        var xf = piece.GlobalTransform;
        _ring.GlobalTransform = new Transform3D(xf.Basis.Orthonormalized(), xf * new Vector3(0, (band + 0.5f) * grid.BandHeight, 0));
        return true;
    }

    private void EnsureRing()
    {
        if (_ring != null && IsInstanceValid(_ring)) return;
        _ringMaterial = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = LightColor };
        _ring = new MeshInstance3D
        {
            Name = "CutRing",
            Mesh = new TorusMesh { Rings = 24, RingSegments = 6, Material = _ringMaterial },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        GetTree().CurrentScene.AddChild(_ring);
    }

    /// <summary>Next to the crosshair, low and to the right, so it never covers what you aim at.</summary>
    private void Place()
    {
        var vp = GetViewport().GetVisibleRect().Size;
        _panel.ResetSize();
        _panel.Position = new Vector2(vp.X * 0.5f + 70f, vp.Y * 0.5f + 62f); // below the button prompt
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [ConCommand("ui.log_info_now", "Print what the timber card shows right now")]
    private static string Now() => Current ?? "Nothing in view.";
}
