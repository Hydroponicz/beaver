using System;
using Beaver.Debugging;
using Beaver.Player;
using Godot;

namespace Beaver.World;

/// <summary>
/// Test map built in code: ground, sky, sun, crates, a forest of choppable trees and the player.
/// Placeholder only: real levels will be authored scenes, and the forest moves to MultiMesh in M2.
/// </summary>
public partial class TestWorld : Node3D
{
    private static readonly CVar<bool> Shadows = new("gfx.shadows", true, "Sun shadows", CVarFlags.Archive);
    private static readonly CVar<bool> Fog = new("gfx.fog", true, "Distance fog", CVarFlags.Archive);
    private static readonly CVar<bool> Ssao = new("gfx.ssao", false, "Ambient occlusion (costly on low-end)", CVarFlags.Archive);

    private static readonly Vector3 YardPosition = new(0, 0, 14);

    private DirectionalLight3D _sun = null!;
    private Godot.Environment _env = null!;

    public override void _Ready()
    {
        BuildEnvironment();
        BuildGround();
        BuildPlaceholders();

        AddChild(new Beaver.Fx.FxManager { Name = "Fx" });
        AddChild(new Beaver.Trees.TreeManager { Name = "Trees" });
        AddChild(new Beaver.UI.Hud { Name = "Hud" });
        // Log yard behind the spawn: sparse start area, the forest is in front.
        AddChild(new SellArea { Name = "LogYard", Position = YardPosition });
        if (Game.Instance.Sim.State.Trees.Count == 0)
        {
            // A practice tree right in front of the spawn, plus a small forest around it.
            Game.Instance.Sim.Execute(new Beaver.Sim.Trees.SpawnTreeCommand("pine", 0, 0, 2.6f, 0.4f, 11f, 0.24f, 42));
            Beaver.Trees.TreeManager.SpawnForest(new Vector3(0, 0, 4), 18, 26f, new Random(7), clearRadius: 6f,
                avoid: new Vector2(YardPosition.X, YardPosition.Z), avoidRadius: 7f);
            Game.Instance.PumpSimEvents();
        }

        var player = new PlayerController { Name = "Player", Position = new Vector3(0, 0.1f, 6) };
        AddChild(player);

        Shadows.Changed += ApplyGraphics;
        Fog.Changed += ApplyGraphics;
        Ssao.Changed += ApplyGraphics;
        ApplyGraphics();
    }

    public override void _ExitTree()
    {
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
            FogDensity = 0.006f,
            FogSkyAffect = 0.3f,
        };
        AddChild(new WorldEnvironment { Environment = _env });

        _sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-50, -35, 0),
            LightColor = new Color("FFF1D6"),
            LightEnergy = 1.0f,
            DirectionalShadowMaxDistance = 80f,
        };
        AddChild(_sun);
    }

    private void BuildGround()
    {
        var ground = new StaticBody3D { Name = "Ground" };
        ground.CollisionLayer = Beaver.Core.Layers.World;
        ground.AddToGroup("ground");
        ground.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
        // Lets GPU particles (wood chips, leaves) land on the ground instead of falling through.
        AddChild(new GpuParticlesCollisionBox3D { Size = new Vector3(400, 2, 400), Position = new Vector3(0, -1, 0) });
        ground.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(400, 400) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("5F7F3E"), Roughness = 1f },
        });
        AddChild(ground);
    }

    private void BuildPlaceholders()
    {
        var crate = new StandardMaterial3D { AlbedoColor = new Color("E8C48A"), Roughness = 1f };

        // 1 m crates for a sense of scale and something to jump on.
        for (int i = 0; i < 4; i++)
        {
            var box = new StaticBody3D { Position = new Vector3(-6 + i * 1.5f, 0.5f + (i == 3 ? 1f : 0f), 4) };
            box.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One } });
            box.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One }, MaterialOverride = crate });
            AddChild(box);
        }
    }
}
