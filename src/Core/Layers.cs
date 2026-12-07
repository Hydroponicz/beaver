namespace Beaver.Core;

/// <summary>Physics layer bit masks. Keep in sync with Project Settings → Layer Names.</summary>
public static class Layers
{
    public const uint World = 1;
    public const uint Trees = 2;
    public const uint Debris = 4;
    public const uint Player = 8;
    public const uint Vehicles = 16;
    /// <summary>Young trees and shrubs (standing). Nothing collides with them physically: vehicles, logs and players push them over or aside (BrushPusher). Tools still target them.</summary>
    public const uint Brush = 32;
    /// <summary>What the axe, saw and info card aim at.</summary>
    public const uint Choppable = Trees | Brush;
}

/// <summary>Render (visual) layer bit masks.</summary>
public static class RenderLayers
{
    public const uint Default = 1;
    /// <summary>The player's body, axe and rope. Left out of the particle ground capture so chips and leaves don't settle on the player.</summary>
    public const uint Player = 2;
    /// <summary>Tall see-from-afar markers (yard beacon). Also left out of the particle ground capture.</summary>
    public const uint Markers = 4;
    /// <summary>Terrain meshes. The only thing GPU particles collide with (the particle ground capture sees nothing else).</summary>
    public const uint Terrain = 8;
    public const uint All = 0xFFFFF;
}
