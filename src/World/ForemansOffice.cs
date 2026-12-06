using System.Collections.Generic;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.UI;
using Godot;

namespace Beaver.World;

/// <summary>
/// The Foreman's Office on the other side of the log yard from the tool shed: a small cabin with an
/// order board out front. Walk up to the board and press Interact to open the <see cref="OrderBoard"/>.
/// The paper notes pinned on the board show how many offers are up. Placeholder art (a Meshy asset later).
/// </summary>
public partial class ForemansOffice : Node3D
{
    public static ForemansOffice? Instance { get; private set; }

    private static readonly CVar<float> Range = new CVar<float>("orders.range", 3.0f, "How close to the order board you must be to open it (m)").WithRange(0.5f, 20f);

    /// <summary>Where the board stands, in the office's frame (in front of the cabin).</summary>
    private static readonly Vector3 BoardLocal = new(1.1f, 0, 2.0f);

    public bool PlayerInRange { get; private set; }

    private readonly List<MeshInstance3D> _notes = new();
    private double _noteTimer;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public Vector3 BoardPosition => GlobalTransform * BoardLocal;

    public override void _Ready()
    {
        var logs = new StandardMaterial3D { AlbedoColor = new Color("7A5634"), Roughness = 1f };
        var dark = new StandardMaterial3D { AlbedoColor = new Color("4E3626"), Roughness = 1f };
        var roof = new StandardMaterial3D { AlbedoColor = new Color("3F5A3A"), Roughness = 0.9f };
        var door = new StandardMaterial3D { AlbedoColor = new Color("5C3B22"), Roughness = 1f };
        var glass = new StandardMaterial3D { AlbedoColor = new Color("F2D79B"), EmissionEnabled = true, Emission = new Color("C99A4A"), EmissionEnergyMultiplier = 0.4f };

        // Cabin (solid), front faces +Z.
        var cabin = new StaticBody3D { Name = "Cabin", CollisionLayer = Layers.World, CollisionMask = 0 };
        cabin.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(3.4f, 2.4f, 2.6f) }, Position = new Vector3(0, 1.2f, 0) });
        cabin.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(3.4f, 2.4f, 2.6f) }, Position = new Vector3(0, 1.2f, 0), MaterialOverride = logs });
        // Log rings on the walls (stripes) so it reads as a log cabin.
        for (int i = 0; i < 6; i++)
            cabin.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(3.5f, 0.06f, 2.7f) }, Position = new Vector3(0, 0.25f + i * 0.4f, 0), MaterialOverride = dark });
        AddChild(cabin);
        AddChild(new MeshInstance3D { Name = "Door", Mesh = new BoxMesh { Size = new Vector3(0.9f, 1.9f, 0.06f) }, Position = new Vector3(-0.8f, 0.95f, 1.31f), MaterialOverride = door });
        AddChild(new MeshInstance3D { Name = "Window", Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.6f, 0.05f) }, Position = new Vector3(0.8f, 1.45f, 1.31f), MaterialOverride = glass });
        // Pitched roof: two slabs.
        foreach (int side in new[] { 1, -1 })
            AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(3.9f, 0.12f, 1.75f) },
                Position = new Vector3(0, 2.75f, 0.72f * side),
                RotationDegrees = new Vector3(28 * side, 0, 0),
                MaterialOverride = roof,
            });

        // Order board on two posts in front (decorative, no collision so dragged logs don't snag).
        var board = new Node3D { Name = "Board", Position = BoardLocal };
        AddChild(board);
        foreach (float x in new[] { -0.7f, 0.7f })
            board.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 1.9f, 0.1f) }, Position = new Vector3(x, 0.95f, 0), MaterialOverride = dark });
        board.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.6f, 0.95f, 0.06f) }, Position = new Vector3(0, 1.4f, 0.03f), MaterialOverride = logs });
        var paper = new StandardMaterial3D { AlbedoColor = new Color("F4EAD2"), Roughness = 1f };
        for (int i = 0; i < 4; i++)
        {
            var note = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.3f, 0.38f, 0.01f) },
                Position = new Vector3(-0.54f + i * 0.36f, 1.4f + (i % 2 == 0 ? 0.04f : -0.04f), 0.07f),
                RotationDegrees = new Vector3(0, 0, i % 2 == 0 ? 3 : -4),
                MaterialOverride = paper,
            };
            board.AddChild(note);
            _notes.Add(note);
        }
        board.AddChild(new Label3D
        {
            Text = "ORDERS", DoubleSided = false, FontSize = 64, PixelSize = 0.004f, OutlineSize = 10, Modulate = new Color("FFF1D6"),
            Position = new Vector3(0, 2.0f, 0.04f),
        });

        foreach (int side in new[] { 1, -1 })
            AddChild(new Label3D
            {
                Text = "FOREMAN'S OFFICE", DoubleSided = false, FontSize = 96, PixelSize = 0.004f, OutlineSize = 12, Modulate = new Color("FFF1D6"),
                Position = new Vector3(0, 3.35f, 1.0f * side), RotationDegrees = new Vector3(0, side > 0 ? 0 : 180, 0),
            });
    }

    public override void _Process(double delta)
    {
        var p = PlayerController.Local;
        var board = BoardPosition;
        PlayerInRange = p != null && !p.Noclip && !p.InVehicle && !p.Knockdown.IsDown && !p.Dragger.IsDragging
            && !Game.Instance.GameplayInputBlocked
            && new Vector2(p.GlobalPosition.X - board.X, p.GlobalPosition.Z - board.Z).Length() <= Range.Value;
        if (PlayerInRange && Godot.Input.IsActionJustPressed(Actions.Interact) && OrderBoard.Instance?.ClosedFrame != Engine.GetProcessFrames())
            OrderBoard.Open();

        _noteTimer -= delta;
        if (_noteTimer > 0) return;
        _noteTimer = 0.5;
        // One paper per offer on the board (empty board before the first visit: show a full board).
        var state = Game.Instance.Sim.State;
        int offers = state.Orders.Count == 0 ? OrderDb.Offers : Orders.Offered(state).Count();
        for (int i = 0; i < _notes.Count; i++) _notes[i].Visible = i < offers;
    }

    [ConCommand("orders.tp", "Teleport to the Foreman's Office order board")]
    private static string Tp()
    {
        var p = PlayerController.Local;
        if (p == null || Instance == null) return "No player/office.";
        var spot = Instance.GlobalTransform * (BoardLocal + new Vector3(0, 0, 1.6f));
        spot.Y = Game.Instance.Sim.World.Height(spot.X, spot.Z) + 0.1f;
        p.GlobalPosition = spot;
        p.Velocity = Vector3.Zero;
        CameraRig.Current?.LookAtPoint(Instance.BoardPosition + Vector3.Up * 1.4f);
        return "At the Foreman's Office.";
    }
}
