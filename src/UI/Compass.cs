using Beaver.Core;
using Beaver.Debugging;
using Beaver.Player;
using Beaver.World;
using Godot;

namespace Beaver.UI;

/// <summary>
/// Compass strip at the top of the screen with a marker for the log yard and the distance to it,
/// so you can always find your way back with a log. Hidden near the yard. No input needed.
/// </summary>
public partial class Compass : Control
{
    private static readonly CVar<bool> Enabled = new("ui.compass", true, "Compass strip with the log yard marker", CVarFlags.Archive);
    private static readonly CVar<float> HideNear = new CVar<float>("ui.compass_hide_near", 25f, "Hide the compass within this distance of the log yard (m, 0 = always show)").WithRange(0f, 10000f);
    private static readonly CVar<float> Span = new CVar<float>("ui.compass_span", 180f, "Degrees of view the strip covers").WithRange(60f, 360f);

    private const float Width = 520f, Height = 26f, Top = 14f;
    private static readonly Color Yard = new("F2D16B");

    private float _alpha;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public override void _Process(double delta)
    {
        bool show = Enabled.Value && YardDistance() is float d && (HideNear.Value <= 0 || d > HideNear.Value);
        _alpha = Mathf.MoveToward(_alpha, show ? 1f : 0f, (float)delta * 3f);
        Visible = _alpha > 0.01f;
        if (Visible) QueueRedraw();
    }

    private static float? YardDistance()
    {
        var p = PlayerController.Local;
        var yard = SellArea.Instance;
        if (p == null || yard == null) return null;
        return new Vector2(p.GlobalPosition.X - yard.GlobalPosition.X, p.GlobalPosition.Z - yard.GlobalPosition.Z).Length();
    }

    /// <summary>Compass bearing of a horizontal direction, in the same convention as the camera yaw (0 = north = -Z).</summary>
    private static float Bearing(Vector3 dir) => Mathf.Atan2(-dir.X, -dir.Z);

    public override void _Draw()
    {
        using var _ = Profiler.Measure("UI.Compass");
        var rig = CameraRig.Current;
        var p = PlayerController.Local;
        if (rig == null || p == null) return;
        var font = ThemeDB.FallbackFont;
        float a = _alpha;
        float cx = GetViewportRect().Size.X * 0.5f, x0 = cx - Width * 0.5f;
        float half = Mathf.DegToRad(Span.Value) * 0.5f;
        float yaw = rig.Yaw;

        DrawRect(new Rect2(x0, Top, Width, Height), new Color(0, 0, 0, 0.35f * a));
        // Screen x of a bearing (left = counter-clockwise), or null if outside the strip.
        float? X(float bearing)
        {
            float rel = Mathf.Wrap(bearing - yaw, -Mathf.Pi, Mathf.Pi);
            return Mathf.Abs(rel) > half ? null : cx - rel / half * Width * 0.5f;
        }

        // Ticks every 15°, letters on the cardinals.
        for (int deg = 0; deg < 360; deg += 15)
        {
            if (X(Mathf.DegToRad(deg)) is not float x) continue;
            string? label = deg switch { 0 => "N", 90 => "W", 180 => "S", 270 => "E", _ => null };
            if (label != null)
                DrawString(font, new Vector2(x - 20, Top + 19), label, HorizontalAlignment.Center, 40, 16, new Color(1, 1, 1, 0.9f * a));
            else
                DrawLine(new Vector2(x, Top + (deg % 45 == 0 ? 7 : 11)), new Vector2(x, Top + Height - 7), new Color(1, 1, 1, 0.45f * a), 1.5f);
        }
        DrawLine(new Vector2(cx, Top - 2), new Vector2(cx, Top + 5), new Color(1, 1, 1, 0.8f * a), 2f);

        // Log yard marker: on the strip if ahead, pinned to the edge with an arrow if behind you.
        var yard = SellArea.Instance;
        if (yard == null) return;
        var to = yard.GlobalPosition - p.GlobalPosition;
        float dist = new Vector2(to.X, to.Z).Length();
        float yardBearing = Bearing(to);
        float relYard = Mathf.Wrap(yardBearing - yaw, -Mathf.Pi, Mathf.Pi);
        bool off = Mathf.Abs(relYard) > half;
        float mx = off ? (relYard > 0 ? x0 + 10 : x0 + Width - 10) : cx - relYard / half * Width * 0.5f;
        var col = new Color(Yard, a);
        var outline = new Color(0, 0, 0, 0.6f * a);
        float my = Top + Height * 0.5f;
        if (off)
        {
            float s = relYard > 0 ? -1f : 1f; // arrow points the way to turn
            var tri = new[] { new Vector2(mx + 8 * s, my), new Vector2(mx - 6 * s, my - 8), new Vector2(mx - 6 * s, my + 8) };
            DrawColoredPolygon(tri, col);
        }
        else
        {
            var diamond = new[] { new Vector2(mx, my - 9), new Vector2(mx + 8, my), new Vector2(mx, my + 9), new Vector2(mx - 8, my) };
            DrawColoredPolygon(diamond, col);
            DrawPolyline(new[] { diamond[0], diamond[1], diamond[2], diamond[3], diamond[0] }, outline, 1.5f);
        }
        string text = $"Log yard  {(dist >= 1000 ? $"{dist / 1000f:0.0} km" : $"{dist:0} m")}";
        float tx = Mathf.Clamp(mx - 90, x0, x0 + Width - 180);
        DrawString(font, new Vector2(tx + 1, Top + Height + 18), text, HorizontalAlignment.Center, 180, 15, outline);
        DrawString(font, new Vector2(tx, Top + Height + 17), text, HorizontalAlignment.Center, 180, 15, col);
    }
}
