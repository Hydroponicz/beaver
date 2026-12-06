using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.Sim;
using Beaver.Sim.Trees;
using Beaver.Trees;
using Godot;

namespace Beaver.World;

/// <summary>
/// The log yard: any log whose center ends up inside the marked area is sold on the spot.
/// Placeholder for M2. Later, log trucks haul logs from here to sawmills (see DESIGN.md).
/// The check runs on the host; the sale itself is a sim command, so co-op just works.
/// </summary>
public partial class SellArea : Node3D
{
    public static SellArea? Instance { get; private set; }

    private static readonly CVar<bool> Beacon = new("ui.yard_beacon", true, "Soft light column over the log yard, visible from far away (fades out up close)", CVarFlags.Archive);
    private static readonly CVar<float> BeaconNear = new CVar<float>("ui.yard_beacon_near", 30f, "The beacon is invisible within this distance and fades in over the next 40 m").WithRange(0f, 10000f);
    private MeshInstance3D _beacon = null!;
    private StandardMaterial3D _beaconMat = null!;

    private static readonly CVar<bool> Enabled = new("sell.enabled", true, "Logs dropped in the log yard are sold automatically");

    /// <summary>Size of the yard on the ground (X by Z, m).</summary>
    public Vector2 Size { get; set; } = new(8f, 6f);

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public override void _Ready()
    {
        var dirt = new StandardMaterial3D { AlbedoColor = new Color("7A6247"), Roughness = 1f };
        AddChild(new MeshInstance3D
        {
            Name = "Dirt",
            Mesh = new PlaneMesh { Size = Size },
            Position = new Vector3(0, 0.015f, 0),
            MaterialOverride = dirt,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });

        // Beacon: a soft light column to steer by from the mountains. Ignores fog so it reads at any range.
        var fade = new Gradient();
        fade.SetColor(0, new Color(1, 1, 1, 0f));   // top
        fade.SetColor(1, new Color(1, 1, 1, 1f));   // bottom
        _beaconMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true,
            AlbedoColor = new Color(1f, 0.85f, 0.4f, 0f),
            AlbedoTexture = new GradientTexture2D { Gradient = fade, FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 4, Height = 64 },
        };
        _beacon = new MeshInstance3D
        {
            Name = "Beacon",
            Mesh = new CylinderMesh { TopRadius = 1.2f, BottomRadius = 0.7f, Height = 120f, RadialSegments = 12, Rings = 1, CapTop = false, CapBottom = false },
            Position = new Vector3(0, 60f, 0),
            MaterialOverride = _beaconMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Layers = RenderLayers.Markers,
            Visible = false,
        };
        AddChild(_beacon);

        // Corner posts and a painted border so the edge reads from a distance.
        var post = new StandardMaterial3D { AlbedoColor = new Color("D9A441"), Roughness = 0.9f };
        var paint = new StandardMaterial3D { AlbedoColor = new Color("E8D9A8"), Roughness = 1f };
        float hx = Size.X * 0.5f, hz = Size.Y * 0.5f;
        foreach (var (x, z) in new[] { (-hx, -hz), (hx, -hz), (-hx, hz), (hx, hz) })
        {
            // Decorative only: solid posts snag logs being dragged in.
            AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.08f, BottomRadius = 0.1f, Height = 1f }, Position = new Vector3(x, 0.5f, z), MaterialOverride = post });
        }
        foreach (var (pos, size) in new[]
                 {
                     (new Vector3(0, 0.02f, -hz), new Vector2(Size.X, 0.12f)), (new Vector3(0, 0.02f, hz), new Vector2(Size.X, 0.12f)),
                     (new Vector3(-hx, 0.02f, 0), new Vector2(0.12f, Size.Y)), (new Vector3(hx, 0.02f, 0), new Vector2(0.12f, Size.Y)),
                 })
            AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = size }, Position = pos, MaterialOverride = paint, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });

        // Sign on two posts at the far edge.
        var board = new StandardMaterial3D { AlbedoColor = new Color("8A5A34"), Roughness = 1f };
        var sign = new Node3D { Name = "Sign", Position = new Vector3(0, 0, -hz - 0.4f) };
        AddChild(sign);
        sign.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(3.0f, 0.8f, 0.08f) }, Position = new Vector3(0, 1.7f, 0), MaterialOverride = board });
        foreach (float x in new[] { -1.2f, 1.2f })
            sign.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 1.7f, 0.1f) }, Position = new Vector3(x, 0.85f, 0), MaterialOverride = post });
        foreach (float side in new[] { 1f, -1f })
        {
            var rot = new Vector3(0, side > 0 ? 0 : 180, 0);
            sign.AddChild(new Label3D { Text = "LOG YARD", FontSize = 96, PixelSize = 0.004f, OutlineSize = 12, Modulate = new Color("FFF1D6"), Position = new Vector3(0, 1.84f, 0.05f * side), RotationDegrees = rot });
            sign.AddChild(new Label3D { Text = "logs left here are sold", FontSize = 48, PixelSize = 0.004f, OutlineSize = 8, Modulate = new Color("F2D16B"), Position = new Vector3(0, 1.56f, 0.05f * side), RotationDegrees = rot });
        }
    }

    /// <summary>True if a world point is inside the yard (on the ground, up to 4 m high).</summary>
    public bool Contains(Vector3 world)
    {
        var local = ToLocal(world);
        return Mathf.Abs(local.X) <= Size.X * 0.5f && Mathf.Abs(local.Z) <= Size.Y * 0.5f && local.Y < 4f;
    }

    public override void _Process(double delta)
    {
        // Fade the beacon in with distance: nothing at the yard, full strength out in the forest.
        var cam = GetViewport().GetCamera3D();
        float a = 0f;
        if (Beacon.Value && cam != null)
        {
            float d = new Vector2(cam.GlobalPosition.X - GlobalPosition.X, cam.GlobalPosition.Z - GlobalPosition.Z).Length();
            a = Mathf.Clamp((d - BeaconNear.Value) / 40f, 0f, 1f) * 0.8f;
            float w = Mathf.Max(1f, d / 90f); // keeps a readable width from the far mountains
            _beacon.Scale = new Vector3(w, 1f, w);
        }
        _beacon.Visible = a > 0.01f;
        _beaconMat.AlbedoColor = _beaconMat.AlbedoColor with { A = a };
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!Enabled.Value || TreeManager.Instance == null) return;
        using var _ = Profiler.Measure("SellArea");
        System.Collections.Generic.List<TreePiece>? sold = null;
        foreach (var piece in TreeManager.Instance.Pieces)
        {
            if (!IsInstanceValid(piece) || piece.Joint != null) continue;
            if (Contains(piece.ToGlobal(piece.CenterOfMass))) (sold ??= new()).Add(piece);
        }
        if (sold == null) return;
        foreach (var piece in sold)
            Game.Instance.Sim.Execute(new SellLogCommand(piece.TreeId, piece.Span.Start), Simulation.WorldPlayerId);
        Game.Instance.PumpSimEvents();
    }

    [ConCommand("sell.tp", "Teleport to the log yard")]
    private static string Teleport()
    {
        if (Instance == null || PlayerController.Local == null) return "No yard/player.";
        PlayerController.Local.GlobalPosition = Instance.GlobalPosition + Instance.GlobalBasis * new Vector3(0, 0.1f, Instance.Size.Y * 0.5f + 2f);
        return "Teleported to the log yard.";
    }

    [ConCommand("sell.all", "Sell every lying log right now, wherever it is (cheat)")]
    private static string SellAll()
    {
        if (TreeManager.Instance == null) return "No trees.";
        var list = new System.Collections.Generic.List<TreePiece>();
        foreach (var p in TreeManager.Instance.Pieces) if (IsInstanceValid(p) && p.Joint == null) list.Add(p);
        double before = Game.Instance.Sim.State.Money;
        foreach (var p in list) Game.Instance.Sim.Execute(new SellLogCommand(p.TreeId, p.Span.Start));
        Game.Instance.PumpSimEvents();
        return $"Sold {list.Count} logs for {NumberFormat.Money(Game.Instance.Sim.State.Money - before)}.";
    }

    [ConCommand("sell.prices", "What every lying log is worth right now")]
    private static string Prices()
    {
        if (TreeManager.Instance == null) return "No trees.";
        var sb = new System.Text.StringBuilder();
        double total = 0;
        foreach (var p in TreeManager.Instance.Pieces)
        {
            var tree = TreeManager.Instance.Data(p.TreeId);
            var span = tree?.Pieces.Find(s => s.Start == p.Span.Start && !s.IsStump);
            if (tree == null || span == null) continue;
            double v = LogPricing.Value(tree, span, SkillDb.Mult(Game.Instance.Sim.State, "log_price"));
            total += v;
            sb.AppendLine($"{p.Name}: {tree.Species} {LogPricing.Volume(tree, span):0.00} m³, {(tree.IsLimbed(span) ? "limbed" : "unlimbed")} → {NumberFormat.Money(v)}");
        }
        sb.Append($"Total: {NumberFormat.Money(total)}");
        return sb.ToString();
    }
}
