using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.UI;
using Godot;

namespace Beaver.World;

/// <summary>
/// The tool shed next to the log yard: a workbench under a little roof. Walk up and press Interact
/// to open the upgrade shop (<see cref="ShopMenu"/>). Placeholder art until a Meshy asset replaces it.
/// </summary>
public partial class ToolShed : Node3D
{
    public static ToolShed? Instance { get; private set; }

    private static readonly CVar<float> Range = new CVar<float>("shop.range", 3.0f, "How close to the tool shed you must be to open the shop (m)").WithRange(0.5f, 20f);

    /// <summary>True when the local player is close enough to open the shop (and free to do so).</summary>
    public bool PlayerInRange { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public override void _Ready()
    {
        var wood = new StandardMaterial3D { AlbedoColor = new Color("8A6440"), Roughness = 1f };
        var dark = new StandardMaterial3D { AlbedoColor = new Color("5C4030"), Roughness = 1f };
        var roof = new StandardMaterial3D { AlbedoColor = new Color("A8452F"), Roughness = 0.9f };
        var steel = new StandardMaterial3D { AlbedoColor = new Color("8E959C"), Roughness = 0.4f, Metallic = 0.6f };

        // Workbench (solid) with an axe and a coil of rope on it.
        var bench = new StaticBody3D { Name = "Bench", CollisionLayer = Layers.World, CollisionMask = 0 };
        bench.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(2.2f, 0.95f, 0.9f) }, Position = new Vector3(0, 0.475f, 0) });
        bench.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2.2f, 0.12f, 0.9f) }, Position = new Vector3(0, 0.9f, 0), MaterialOverride = wood });
        foreach (var (x, z) in new[] { (-1f, -0.35f), (1f, -0.35f), (-1f, 0.35f), (1f, 0.35f) })
            bench.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 0.85f, 0.1f) }, Position = new Vector3(x, 0.42f, z), MaterialOverride = dark });
        AddChild(bench);
        var axe = new Node3D { Name = "Axe", Position = new Vector3(-0.4f, 0.98f, 0.05f), RotationDegrees = new Vector3(0, 25, 0) };
        axe.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.04f, 0.04f) }, MaterialOverride = wood });
        axe.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.05f, 0.16f) }, Position = new Vector3(0.38f, 0, 0.02f), MaterialOverride = steel });
        AddChild(axe);
        AddChild(new MeshInstance3D { Name = "Rope", Mesh = new TorusMesh { InnerRadius = 0.12f, OuterRadius = 0.2f }, Position = new Vector3(0.55f, 0.99f, 0), MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("C9A86A"), Roughness = 1f } });

        // Roof on four posts (decorative: no collision, so dragged logs don't snag).
        foreach (var (x, z) in new[] { (-1.4f, -0.9f), (1.4f, -0.9f), (-1.4f, 0.9f), (1.4f, 0.9f) })
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.12f, 2.6f, 0.12f) }, Position = new Vector3(x, 1.3f, z), MaterialOverride = dark });
        AddChild(new MeshInstance3D { Name = "Roof", Mesh = new BoxMesh { Size = new Vector3(3.3f, 0.12f, 2.4f) }, Position = new Vector3(0, 2.65f, 0), RotationDegrees = new Vector3(-8, 0, 0), MaterialOverride = roof });

        // Sign on the roof edge, readable from both sides.
        foreach (int side in new[] { 1, -1 })
            AddChild(new Label3D
            {
                Text = "TOOL SHED", DoubleSided = false, FontSize = 96, PixelSize = 0.004f, OutlineSize = 12, Modulate = new Color("FFF1D6"),
                Position = new Vector3(0, 3.0f, 1.25f * side), RotationDegrees = new Vector3(0, side > 0 ? 0 : 180, 0),
            });
    }

    public override void _Process(double delta)
    {
        var p = PlayerController.Local;
        PlayerInRange = p != null && !p.Noclip && !p.InVehicle && !p.Knockdown.IsDown && !p.Dragger.IsDragging
            && !Game.Instance.GameplayInputBlocked
            && new Vector2(p.GlobalPosition.X - GlobalPosition.X, p.GlobalPosition.Z - GlobalPosition.Z).Length() <= Range.Value;
        if (PlayerInRange && Godot.Input.IsActionJustPressed(Actions.Interact) && ShopMenu.Instance?.ClosedFrame != Engine.GetProcessFrames())
            ShopMenu.Open();
    }

    [ConCommand("shop.tp", "Teleport to the tool shed")]
    private static string Tp()
    {
        var p = PlayerController.Local;
        if (p == null || Instance == null) return "No player/shop.";
        var spot = Instance.GlobalPosition + Instance.GlobalBasis * new Vector3(0, 0, 1.8f);
        spot.Y = Game.Instance.Sim.World.Height(spot.X, spot.Z) + 0.1f;
        p.GlobalPosition = spot;
        p.Velocity = Vector3.Zero;
        return "At the tool shed.";
    }
}
