using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Player;
using Beaver.Sim;
using Beaver.UI;
using Godot;

namespace Beaver.World;

/// <summary>
/// The bunkhouse past the tool shed: a long, low log barrack where your woodcutters live. New hires
/// walk out of its door and unpaid ones wait in front of it. A "HIRING" sign by the door opens the
/// <see cref="CrewBoard"/> (Interact). A lamp per bunk window lights up for each woodcutter you have.
/// Placeholder art (a Meshy asset later). Where it stands comes from data/workers.json (bunkhouseX/Z).
/// </summary>
public partial class Bunkhouse : Node3D
{
    public static Bunkhouse? Instance { get; private set; }

    private static readonly CVar<float> Range = new CVar<float>("crew.range", 3.0f, "How close to the bunkhouse hiring sign you must be to open it (m)").WithRange(0.5f, 20f);

    /// <summary>The hiring sign, in the bunkhouse's frame (beside the door, front faces +Z).</summary>
    private static readonly Vector3 SignLocal = new(1.9f, 0, 2.3f);

    public bool PlayerInRange { get; private set; }
    public Vector3 SignPosition => GlobalTransform * SignLocal;

    private readonly MeshInstance3D[] _windows = new MeshInstance3D[4];
    private StandardMaterial3D _lit = null!, _dark = null!;
    private int _shownCrew = -1;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public override void _Ready()
    {
        var logs = new StandardMaterial3D { AlbedoColor = new Color("80593A"), Roughness = 1f };
        var rings = new StandardMaterial3D { AlbedoColor = new Color("4E3626"), Roughness = 1f };
        var roof = new StandardMaterial3D { AlbedoColor = new Color("6B3A2E"), Roughness = 0.9f };
        var door = new StandardMaterial3D { AlbedoColor = new Color("5C3B22"), Roughness = 1f };
        var stone = new StandardMaterial3D { AlbedoColor = new Color("8C8A86"), Roughness = 1f };
        _lit = new StandardMaterial3D { AlbedoColor = new Color("F2D79B"), EmissionEnabled = true, Emission = new Color("E0A050"), EmissionEnergyMultiplier = 0.9f };
        _dark = new StandardMaterial3D { AlbedoColor = new Color("2B3138"), Roughness = 0.4f };

        // Long low barrack (solid), front faces +Z.
        const float w = 7.2f, h = 2.3f, d = 3.4f;
        var hall = new StaticBody3D { Name = "Hall", CollisionLayer = Layers.World, CollisionMask = 0 };
        hall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(w, h, d) }, Position = new Vector3(0, h / 2, 0) });
        hall.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(w, h, d) }, Position = new Vector3(0, h / 2, 0), MaterialOverride = logs });
        for (int i = 0; i < 6; i++)
            hall.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(w + 0.1f, 0.06f, d + 0.1f) }, Position = new Vector3(0, 0.22f + i * 0.38f, 0), MaterialOverride = rings });
        // Chimney at the back corner.
        hall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.7f, 4.2f, 0.7f) }, Position = new Vector3(-w / 2 + 0.7f, 2.1f, -d / 2 + 0.5f) });
        hall.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.7f, 4.2f, 0.7f) }, Position = new Vector3(-w / 2 + 0.7f, 2.1f, -d / 2 + 0.5f), MaterialOverride = stone });
        AddChild(hall);

        AddChild(new MeshInstance3D { Name = "Door", Mesh = new BoxMesh { Size = new Vector3(1.0f, 1.9f, 0.06f) }, Position = new Vector3(0.9f, 0.95f, d / 2 + 0.01f), MaterialOverride = door });
        // A row of bunk windows: one lights up per woodcutter living here.
        float[] xs = { -2.8f, -1.7f, 2.3f, 3.1f };
        for (int i = 0; i < _windows.Length; i++)
        {
            _windows[i] = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.6f, 0.5f, 0.05f) }, Position = new Vector3(xs[i], 1.45f, d / 2 + 0.01f), MaterialOverride = _dark };
            AddChild(_windows[i]);
        }
        // Low pitched roof with a deep overhang over the door (a porch).
        foreach (int side in new[] { 1, -1 })
            AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(w + 0.5f, 0.12f, side > 0 ? 2.6f : 2.1f) },
                Position = new Vector3(0, 2.6f, side > 0 ? 1.15f : -0.85f),
                RotationDegrees = new Vector3(18 * side, 0, 0),
                MaterialOverride = roof,
            });
        foreach (float x in new[] { -0.2f, 2.0f })
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.12f, 2.1f, 0.12f) }, Position = new Vector3(x, 1.05f, d / 2 + 1.05f), MaterialOverride = rings });

        // Hiring sign by the door (decorative, no collision).
        var sign = new Node3D { Name = "HiringSign", Position = SignLocal };
        AddChild(sign);
        sign.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 1.5f, 0.1f) }, Position = new Vector3(0, 0.75f, 0), MaterialOverride = rings });
        sign.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.1f, 0.5f, 0.06f) }, Position = new Vector3(0, 1.45f, 0.06f), MaterialOverride = logs });
        sign.AddChild(new Label3D
        {
            Text = "HIRING", DoubleSided = false, FontSize = 64, PixelSize = 0.004f, OutlineSize = 10, Modulate = new Color("FFF1D6"),
            Position = new Vector3(0, 1.45f, 0.1f),
        });

        foreach (int side in new[] { 1, -1 })
            AddChild(new Label3D
            {
                Text = "BUNKHOUSE", DoubleSided = false, FontSize = 96, PixelSize = 0.004f, OutlineSize = 12, Modulate = new Color("FFF1D6"),
                Position = new Vector3(0, 3.15f, (d / 2 + 0.3f) * side), RotationDegrees = new Vector3(0, side > 0 ? 0 : 180, 0),
            });
    }

    public override void _Process(double delta)
    {
        var p = PlayerController.Local;
        var sign = SignPosition;
        PlayerInRange = p != null && !p.Noclip && !p.InVehicle && !p.Knockdown.IsDown && !p.Dragger.IsDragging
            && !Game.Instance.GameplayInputBlocked
            && new Vector2(p.GlobalPosition.X - sign.X, p.GlobalPosition.Z - sign.Z).Length() <= Range.Value;
        if (PlayerInRange && Godot.Input.IsActionJustPressed(Actions.Interact) && CrewBoard.Instance?.ClosedFrame != Engine.GetProcessFrames())
            CrewBoard.Open();

        int crew = Game.Instance.Sim.State.Workers.Count;
        if (crew == _shownCrew) return;
        _shownCrew = crew;
        for (int i = 0; i < _windows.Length; i++) _windows[i].MaterialOverride = i < crew ? _lit : _dark;
    }

    [ConCommand("crew.tp", "Teleport to the bunkhouse hiring sign")]
    private static string Tp()
    {
        var p = PlayerController.Local;
        if (p == null || Instance == null) return "No player/bunkhouse.";
        var spot = Instance.GlobalTransform * (SignLocal + new Vector3(0, 0, 1.6f));
        spot.Y = Game.Instance.Sim.World.Height(spot.X, spot.Z) + 0.1f;
        p.GlobalPosition = spot;
        p.Velocity = Vector3.Zero;
        CameraRig.Current?.LookAtPoint(Instance.SignPosition + Vector3.Up * 1.4f);
        return "At the bunkhouse.";
    }
}
