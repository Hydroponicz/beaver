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
/// The garage, past the Foreman's Office: an open-fronted shed with one parking bay per entry in
/// data/vehicles.json ("garage.bays"), and a sales office on the camp side. Walk up to the office door and
/// press Interact to open the garage counter of the <see cref="ShopMenu"/> (vehicles and their upgrades,
/// and Fetch for a vehicle that's out). Vehicles you own are stored in the bays, nose out.
/// Built in its own frame: +Z is the open front, local -X is the office side. Placeholder art (a Meshy asset later).
/// </summary>
public partial class Garage : Node3D
{
    public static Garage? Instance { get; private set; }

    private static readonly CVar<float> Range = new CVar<float>("garage.range", 2.6f, "How close to the garage office door you must be to open the vehicle shop (m)").WithRange(0.5f, 20f);

    // Shed size (m). Bays are BayHalfWidth either side of each bay's X; the back wall is BackZ, the roof ends at FrontZ.
    private const float BayHalfWidth = 2.7f, BackZ = -4.2f, FrontZ = 3.8f, WallHeight = 4.6f, Wall = 0.25f;
    private const float OfficeWidth = 4.0f, OfficeBack = -3.4f, OfficeFront = 0.8f, OfficeHeight = 3.0f;

    public bool PlayerInRange { get; private set; }

    /// <summary>Where you stand to use the office counter (in the garage's frame).</summary>
    private Vector3 _doorLocal;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree() { if (Instance == this) Instance = null; }

    public Vector3 DoorPosition => GlobalTransform * _doorLocal;

    public override void _Ready()
    {
        var planks = new StandardMaterial3D { AlbedoColor = new Color("7E6A55"), Roughness = 1f };
        var trim = new StandardMaterial3D { AlbedoColor = new Color("4A3A2C"), Roughness = 1f };
        var tin = new StandardMaterial3D { AlbedoColor = new Color("6F7A80"), Roughness = 0.55f, Metallic = 0.5f };
        var concrete = new StandardMaterial3D { AlbedoColor = new Color("8F8C86"), Roughness = 1f };
        var paint = new StandardMaterial3D { AlbedoColor = new Color("E8C54A"), Roughness = 0.9f };
        var officeWall = new StandardMaterial3D { AlbedoColor = new Color("B5532F"), Roughness = 1f };
        var door = new StandardMaterial3D { AlbedoColor = new Color("5C3B22"), Roughness = 1f };
        var glass = new StandardMaterial3D { AlbedoColor = new Color("F2D79B"), EmissionEnabled = true, Emission = new Color("C99A4A"), EmissionEnergyMultiplier = 0.4f };

        var bays = VehicleDb.Garage.Bays;
        float minX = (bays.Count == 0 ? 0 : bays.Min(b => b.X)) - BayHalfWidth;
        float maxX = (bays.Count == 0 ? 0 : bays.Max(b => b.X)) + BayHalfWidth;
        float width = maxX - minX, midX = (minX + maxX) * 0.5f, depth = FrontZ - BackZ, midZ = (FrontZ + BackZ) * 0.5f;

        var shed = new StaticBody3D { Name = "Shed", CollisionLayer = Layers.World, CollisionMask = 0 };
        AddChild(shed);
        void Solid(string name, Vector3 size, Vector3 pos, Material mat, bool collide = true)
        {
            shed.AddChild(new MeshInstance3D { Name = name, Mesh = new BoxMesh { Size = size }, Position = pos, MaterialOverride = mat });
            if (collide) shed.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = pos });
        }

        // Floor: a concrete pad with an apron out front. Visual only (the ground is flat at camp), so nothing trips on its edge.
        AddChild(new MeshInstance3D
        {
            Name = "Floor", Mesh = new BoxMesh { Size = new Vector3(width + 0.4f, 0.1f, depth + 3.2f) },
            Position = new Vector3(midX, 0.0f, midZ + 1.4f), MaterialOverride = concrete,
        });
        // Bay lines and numbers (painted on the floor and on the back wall).
        for (int i = 0; i < bays.Count; i++)
        {
            float x = bays[i].X;
            foreach (float side in new[] { -1f, 1f })
                AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.02f, depth - 0.6f) }, Position = new Vector3(x + side * (BayHalfWidth - 0.35f), 0.06f, midZ + 0.3f), MaterialOverride = paint });
            AddChild(new Label3D
            {
                Text = (i + 1).ToString(), FontSize = 160, PixelSize = 0.006f, OutlineSize = 0, Modulate = new Color("E8C54A"),
                Position = new Vector3(x, 0.07f, FrontZ + 0.6f), RotationDegrees = new Vector3(-90, 0, 0), DoubleSided = false,
            });
            AddChild(new Label3D
            {
                Text = $"BAY {i + 1}", FontSize = 72, PixelSize = 0.005f, OutlineSize = 8, Modulate = new Color("FFF1D6"),
                Position = new Vector3(x, 3.9f, BackZ + Wall * 0.5f + 0.02f), DoubleSided = false,
            });
        }

        // A lamp over each bay so a parked vehicle reads under the roof (no shadows: cheap).
        var bulb = new StandardMaterial3D { AlbedoColor = new Color("FFE7B0"), EmissionEnabled = true, Emission = new Color("FFD58A"), EmissionEnergyMultiplier = 2f };
        foreach (var b in bays)
        {
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.9f, 0.08f, 0.25f) }, Position = new Vector3(b.X, WallHeight - 0.15f, midZ), MaterialOverride = bulb });
            AddChild(new OmniLight3D { Position = new Vector3(b.X, WallHeight - 0.4f, midZ + 0.5f), OmniRange = 7f, LightEnergy = 1.2f, LightColor = new Color("FFE2B0"), ShadowEnabled = false });
        }

        // Walls: back and both ends. The office end is still a wall: the office sits against it outside.
        Solid("BackWall", new Vector3(width, WallHeight, Wall), new Vector3(midX, WallHeight * 0.5f, BackZ + Wall * 0.5f), planks);
        foreach (float x in new[] { minX + Wall * 0.5f, maxX - Wall * 0.5f })
            Solid("EndWall", new Vector3(Wall, WallHeight, depth), new Vector3(x, WallHeight * 0.5f, midZ), planks);
        // Board-and-batten strips so the walls read as wood.
        for (float x = minX + 0.6f; x < maxX - 0.3f; x += 0.9f)
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, WallHeight, 0.04f) }, Position = new Vector3(x, WallHeight * 0.5f, BackZ + Wall + 0.02f), MaterialOverride = trim });
        // Posts between bays and at the open front corners, with a header beam across the front.
        for (int i = 0; i + 1 < bays.Count; i++)
            Solid("Post", new Vector3(0.3f, WallHeight, 0.3f), new Vector3((bays[i].X + bays[i + 1].X) * 0.5f, WallHeight * 0.5f, FrontZ - 0.2f), trim);
        Solid("Header", new Vector3(width, 0.4f, 0.3f), new Vector3(midX, WallHeight - 0.2f, FrontZ - 0.2f), trim);
        // Tin roof, sloping down to the back, with an overhang.
        var roof = new MeshInstance3D
        {
            Name = "Roof", Mesh = new BoxMesh { Size = new Vector3(width + 0.8f, 0.12f, depth + 1.0f) },
            Position = new Vector3(midX, WallHeight + 0.25f, midZ + 0.2f), RotationDegrees = new Vector3(-4, 0, 0), MaterialOverride = tin,
        };
        AddChild(roof);
        shed.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(width + 0.8f, 0.12f, depth + 1.0f) }, Position = roof.Position, RotationDegrees = roof.RotationDegrees });
        foreach (int side in new[] { 1, -1 })
            AddChild(new Label3D
            {
                Text = "GARAGE", DoubleSided = false, FontSize = 128, PixelSize = 0.005f, OutlineSize = 14, Modulate = new Color("FFF1D6"),
                Position = new Vector3(midX, WallHeight - 0.2f, side > 0 ? FrontZ - 0.03f : BackZ - 0.02f), RotationDegrees = new Vector3(0, side > 0 ? 0 : 180, 0),
            });

        // Sales office against the camp-side end wall (local -X): solid cabin, door and window on the front.
        float ox = minX - OfficeWidth * 0.5f, oz = (OfficeBack + OfficeFront) * 0.5f, od = OfficeFront - OfficeBack;
        Solid("Office", new Vector3(OfficeWidth, OfficeHeight, od), new Vector3(ox, OfficeHeight * 0.5f, oz), officeWall);
        for (int i = 0; i < 6; i++)
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(OfficeWidth + 0.04f, 0.05f, od + 0.04f) }, Position = new Vector3(ox, 0.3f + i * 0.48f, oz), MaterialOverride = trim });
        AddChild(new MeshInstance3D { Name = "OfficeRoof", Mesh = new BoxMesh { Size = new Vector3(OfficeWidth + 0.6f, 0.12f, od + 1.2f) }, Position = new Vector3(ox - 0.1f, OfficeHeight + 0.12f, oz + 0.3f), RotationDegrees = new Vector3(-6, 0, 0), MaterialOverride = tin });
        AddChild(new MeshInstance3D { Name = "Door", Mesh = new BoxMesh { Size = new Vector3(0.95f, 2.0f, 0.06f) }, Position = new Vector3(ox + 0.9f, 1.0f, OfficeFront + 0.02f), MaterialOverride = door });
        AddChild(new MeshInstance3D { Name = "Window", Mesh = new BoxMesh { Size = new Vector3(1.5f, 0.8f, 0.05f) }, Position = new Vector3(ox - 0.7f, 1.55f, OfficeFront + 0.02f), MaterialOverride = glass });
        AddChild(new MeshInstance3D { Name = "Sill", Mesh = new BoxMesh { Size = new Vector3(1.7f, 0.08f, 0.2f) }, Position = new Vector3(ox - 0.7f, 1.12f, OfficeFront + 0.08f), MaterialOverride = trim });
        AddChild(new Label3D
        {
            Text = "VEHICLE SALES", DoubleSided = false, FontSize = 72, PixelSize = 0.004f, OutlineSize = 10, Modulate = new Color("FFF1D6"),
            Position = new Vector3(ox, 2.55f, OfficeFront + 0.05f),
        });
        _doorLocal = new Vector3(ox + 0.6f, 0, OfficeFront + 1.1f);
    }

    public override void _Process(double delta)
    {
        var p = PlayerController.Local;
        var door = DoorPosition;
        PlayerInRange = p != null && !p.Noclip && !p.InVehicle && !p.Knockdown.IsDown && !p.Dragger.IsDragging
            && !Game.Instance.GameplayInputBlocked
            && Beaver.Vehicles.VehicleManager.Instance?.EnterCandidate == null // getting into a parked vehicle wins
            && new Vector2(p.GlobalPosition.X - door.X, p.GlobalPosition.Z - door.Z).Length() <= Range.Value;
        if (PlayerInRange && Godot.Input.IsActionJustPressed(Actions.Interact) && ShopMenu.Instance?.ClosedFrame != Engine.GetProcessFrames())
            ShopMenu.Open("garage");
    }

    [ConCommand("garage.tp", "Teleport to the garage office door")]
    private static string Tp()
    {
        var p = PlayerController.Local;
        if (p == null || Instance == null) return "No player/garage.";
        var spot = Instance.GlobalTransform * (Instance._doorLocal + new Vector3(0, 0, 1.2f));
        spot.Y = Game.Instance.Sim.World.Height(spot.X, spot.Z) + 0.1f;
        if (p.InVehicle) Beaver.Vehicles.VehicleManager.Instance?.GetOut(p, p.Vehicle!);
        p.GlobalPosition = spot;
        p.Velocity = Vector3.Zero;
        CameraRig.Current?.LookAtPoint(Instance.GlobalTransform * new Vector3(0, 1.5f, 0));
        return "At the garage.";
    }

    [ConCommand("garage.info", "Garage bays and what's parked in them")]
    private static string Info()
    {
        var state = Game.Instance.Sim.State;
        var g = VehicleDb.Garage;
        var sb = new System.Text.StringBuilder($"Garage at yard {g.X:+0.#;-0.#}, {g.Z:+0.#;-0.#} (yaw {g.Yaw:0}), {g.Bays.Count} bays:");
        for (int i = 0; i < g.Bays.Count; i++)
        {
            var v = state.Vehicles.Find(x => x.Bay == i);
            var home = VehicleSystem.ParkPosition(Game.Instance.Sim.World, i);
            string what = v == null ? "empty"
                : $"#{v.Id} {v.Kind}, {(new Vector2(v.X - home.X, v.Z - home.Z).Length() is var d && d < 2.5f ? "parked" : $"out ({d:0} m away)")}";
            sb.Append($"\n  bay {i + 1}: {what}");
        }
        return sb.ToString();
    }
}
