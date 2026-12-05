using System;
using Beaver.Debugging;
using Beaver.Player;
using Godot;

namespace Beaver.World;

/// <summary>
/// M0 test map built in code: ground, sky, sun, a few scale-reference props and the player.
/// Placeholder only. Real levels will be authored scenes, and real trees are procedural
/// and MultiMesh-rendered (M1/M2).
/// </summary>
public partial class TestWorld : Node3D
{
    private static readonly CVar<bool> Shadows = new("gfx.shadows", true, "Sun shadows", CVarFlags.Archive);
    private static readonly CVar<bool> Fog = new("gfx.fog", true, "Distance fog", CVarFlags.Archive);
    private static readonly CVar<bool> Ssao = new("gfx.ssao", false, "Ambient occlusion (costly on low-end)", CVarFlags.Archive);

    private DirectionalLight3D _sun = null!;
    private Godot.Environment _env = null!;

    public override void _Ready()
    {
        BuildEnvironment();
        BuildGround();
        BuildPlaceholders();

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
        ground.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
        ground.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(400, 400) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("5F7F3E"), Roughness = 1f },
        });
        AddChild(ground);
    }

    private void BuildPlaceholders()
    {
        var bark = new StandardMaterial3D { AlbedoColor = new Color("7A5A40"), Roughness = 1f };
        var leaves = new StandardMaterial3D { AlbedoColor = new Color("2F5A3A"), Roughness = 1f };
        var crate = new StandardMaterial3D { AlbedoColor = new Color("E8C48A"), Roughness = 1f };
        var rng = new Random(1234);

        // Placeholder "trees" for scale and camera-collision testing. Not the real tree system.
        for (int i = 0; i < 24; i++)
        {
            float angle = (float)(rng.NextDouble() * Math.Tau);
            float dist = 10f + (float)rng.NextDouble() * 30f;
            float height = 6f + (float)rng.NextDouble() * 6f;
            float radius = 0.25f + (float)rng.NextDouble() * 0.2f;
            var pos = new Vector3(Mathf.Cos(angle) * dist, 0, Mathf.Sin(angle) * dist);

            var body = new StaticBody3D { Name = $"PlaceholderTree{i}", Position = pos };
            body.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Radius = radius, Height = height }, Position = new Vector3(0, height / 2, 0) });
            body.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = radius * 0.7f, BottomRadius = radius, Height = height, RadialSegments = 7 }, Position = new Vector3(0, height / 2, 0), MaterialOverride = bark });
            body.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = radius * 6f, Height = height * 0.6f, RadialSegments = 7 }, Position = new Vector3(0, height * 0.75f, 0), MaterialOverride = leaves });
            AddChild(body);
        }

        // 1 m crates for a sense of scale and something to jump on.
        for (int i = 0; i < 4; i++)
        {
            var box = new StaticBody3D { Position = new Vector3(-3 + i * 1.5f, 0.5f + (i == 3 ? 1f : 0f), 0) };
            box.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One } });
            box.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One }, MaterialOverride = crate });
            AddChild(box);
        }
    }
}
