using System;
using Beaver.Debugging;
using Beaver.Player;
using Godot;

namespace Beaver.World;

/// <summary>
/// The game world: generated terrain and forest from the save's seed (see WorldMap), sky,
/// sun, the log yard in the valley, a practice tree and the player.
/// </summary>
public partial class GameWorld : Node3D
{
    private static readonly CVar<bool> Shadows = new("gfx.shadows", true, "Sun shadows", CVarFlags.Archive);
    private static readonly CVar<bool> Fog = new("gfx.fog", true, "Distance fog", CVarFlags.Archive);
    private static readonly CVar<bool> Ssao = new("gfx.ssao", false, "Ambient occlusion (costly on low-end)", CVarFlags.Archive);

    private DirectionalLight3D _sun = null!;
    private Godot.Environment _env = null!;

    public override void _Ready()
    {
        BuildEnvironment();
        var map = Game.Instance.Sim.World; // generates the map on first use
        AddChild(new TerrainView { Name = "Terrain" });
        // Lets GPU particles (wood chips, leaves) land on the terrain near the camera.
        AddChild(new GpuParticlesCollisionHeightField3D
        {
            Name = "ParticleGround", Size = new Vector3(48, 40, 48),
            Resolution = GpuParticlesCollisionHeightField3D.ResolutionEnum.Resolution256,
            FollowCameraEnabled = true,
            // Terrain only. Capturing trees made chips spawned at a trunk land on top of its crown (they were
            // "inside" the captured surface), and capturing the player made debris settle on the capsule.
            CullMask = Beaver.Core.RenderLayers.Terrain,
        });

        AddChild(new Beaver.Fx.FxManager { Name = "Fx" });
        AddChild(new Beaver.Trees.TreeManager { Name = "Trees" });
        AddChild(new Beaver.Workers.WorkerManager { Name = "Workers" });
        AddChild(new Beaver.Vehicles.VehicleManager { Name = "Vehicles" });
        AddChild(new Beaver.Trees.BrushPusher { Name = "BrushPusher" });
        AddChild(new Beaver.UI.Hud { Name = "Hud" });
        // Log yard behind the spawn: sparse start area, the forest is in front.
        var yard = new Vector3(map.Params.YardX, 0, map.Params.YardZ);
        AddChild(new SellArea { Name = "LogYard", Position = yard with { Y = map.Height(yard.X, yard.Z) } });
        // Tool shed beside the yard (on the spawn side, facing camp), with the shop menu it opens.
        var shed = new Vector3(yard.X + 8f, 0, yard.Z - 2f);
        AddChild(new ToolShed { Name = "ToolShed", Position = shed with { Y = map.Height(shed.X, shed.Z) }, RotationDegrees = new Vector3(0, 180, 0) });
        // Foreman's Office on the other side of the yard (order board out front, facing camp).
        var office = new Vector3(yard.X - 9f, 0, yard.Z - 2f);
        AddChild(new ForemansOffice { Name = "ForemansOffice", Position = office with { Y = map.Height(office.X, office.Z) }, RotationDegrees = new Vector3(0, 180, 0) });
        // Bunkhouse past the tool shed, in line with the other buildings (woodcutters live and are hired here).
        var bunk = new Vector3(yard.X + Beaver.Sim.WorkerDb.Settings.BunkhouseX, 0, yard.Z + Beaver.Sim.WorkerDb.Settings.BunkhouseZ);
        AddChild(new Bunkhouse { Name = "Bunkhouse", Position = bunk with { Y = map.Height(bunk.X, bunk.Z) }, RotationDegrees = new Vector3(0, 180, 0) });
        // Garage past the Foreman's Office: vehicle bays and the vehicle sales office (data/vehicles.json "garage").
        var gdef = Beaver.Sim.VehicleDb.Garage;
        var garage = new Vector3(yard.X + gdef.X, 0, yard.Z + gdef.Z);
        AddChild(new Garage { Name = "Garage", Position = garage with { Y = map.Height(garage.X, garage.Z) }, RotationDegrees = new Vector3(0, gdef.Yaw, 0) });
        AddChild(new Beaver.UI.ShopMenu { Name = "ShopMenu" });
        AddChild(new Beaver.UI.OrderBoard { Name = "OrderBoard" });
        AddChild(new Beaver.UI.CrewBoard { Name = "CrewBoard" });
        AddChild(new Beaver.UI.SkillTree { Name = "SkillTree" });
        AddChild(new Beaver.UI.PauseMenu { Name = "PauseMenu" });
        AddChild(new Beaver.UI.Toasts { Name = "Toasts" });
        AddChild(new Beaver.UI.UpgradeAlerts { Name = "UpgradeAlerts" });
        AddChild(new Beaver.Trees.ForestView { Name = "Forest" });
        SpawnPracticeTree();
        Game.Instance.Events.Subscribe<Beaver.Sim.StateLoaded>(OnStateLoaded);

        var spawn = new Vector3(yard.X, 0, yard.Z - 8f);
        var player = new PlayerController { Name = "Player", Position = spawn with { Y = map.Height(spawn.X, spawn.Z) + 0.1f } };
        AddChild(player);

        Shadows.Changed += ApplyGraphics;
        Fog.Changed += ApplyGraphics;
        Ssao.Changed += ApplyGraphics;
        ApplyGraphics();
    }

    /// <summary>A fresh world gets one practice tree right in front of the spawn (the forest starts further out).</summary>
    private static void SpawnPracticeTree()
    {
        var state = Game.Instance.Sim.State;
        if (state.Trees.Count > 0 || state.ClaimedSources.Count > 0) return;
        var p = Game.Instance.Sim.World.Params;
        float x = p.YardX, z = p.YardZ - 11.4f;
        Game.Instance.Sim.Execute(new Beaver.Sim.Trees.SpawnTreeCommand("pine", x, Game.Instance.Sim.World.Height(x, z), z, 0.4f, 11f, 0.24f, 42));
        Game.Instance.PumpSimEvents();
    }

    private void OnStateLoaded(Beaver.Sim.StateLoaded e)
    {
        // A different seed means a different map: rebuild the whole scene.
        if (GetNodeOrNull<TerrainView>("Terrain") is { } t && t.Seed != Game.Instance.Sim.State.WorldSeed)
            CallDeferred(MethodName.ReloadScene);
        else SpawnPracticeTree();
    }

    private void ReloadScene() => GetTree().ReloadCurrentScene();

    public override void _ExitTree()
    {
        Game.Instance.Events.Unsubscribe<Beaver.Sim.StateLoaded>(OnStateLoaded);
        Shadows.Changed -= ApplyGraphics;
        Fog.Changed -= ApplyGraphics;
        Ssao.Changed -= ApplyGraphics;
    }

    private void ApplyGraphics()
    {
        _sun.ShadowEnabled = Shadows.Value;
        _env.FogEnabled = Fog.Value;
        _env.SsaoEnabled = Ssao.Value;
    }

    private void BuildEnvironment()
    {
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color("3F6FA8"),
            SkyHorizonColor = new Color("A9C1D3"),
            GroundBottomColor = new Color("2B2A22"),
            GroundHorizonColor = new Color("8E9A86"),
            SunAngleMax = 20f,
        };
        _env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = sky },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.7f,
            TonemapMode = Godot.Environment.ToneMapper.Agx,
            FogLightColor = new Color("A9C1D3"),
            FogDensity = 0.0025f,
            FogSkyAffect = 0.3f,
        };
        AddChild(new WorldEnvironment { Environment = _env });

        _sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-50, -35, 0),
            LightColor = new Color("FFF1D6"),
            LightEnergy = 1.0f,
            DirectionalShadowMaxDistance = 90f,
        };
        AddChild(_sun);
    }
}
