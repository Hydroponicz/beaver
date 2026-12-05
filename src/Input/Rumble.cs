using Beaver.Debugging;
using Godot;

namespace Beaver.Input;

/// <summary>Controller vibration with a global strength setting. Safe to call with no gamepad.</summary>
public static class Rumble
{
    public static readonly CVar<float> Strength =
        new CVar<float>("input.rumble", 1f, "Controller vibration strength (0 = off)", CVarFlags.Archive).WithRange(0f, 2f);

    /// <param name="weak">High-frequency motor 0-1 (sharp, buzzy).</param>
    /// <param name="strong">Low-frequency motor 0-1 (heavy, thuddy).</param>
    /// <param name="duration">Seconds.</param>
    public static void Play(float weak, float strong, float duration)
    {
        var devices = InputDevices.Instance;
        if (devices == null || devices.LastGamepad < 0 || Strength.Value <= 0f) return;
        float s = Strength.Value;
        Godot.Input.StartJoyVibration(devices.LastGamepad, Mathf.Clamp(weak * s, 0, 1), Mathf.Clamp(strong * s, 0, 1), duration);
    }

    [ConCommand("rumble", "Test controller vibration: rumble [weak] [strong] [seconds]")]
    private static string Test(float weak = 0.5f, float strong = 0.5f, float seconds = 0.3f)
    {
        if (InputDevices.Instance.LastGamepad < 0) return "No gamepad used yet: press any button on the controller first.";
        Play(weak, strong, seconds);
        return $"Rumble weak={weak} strong={strong} for {seconds}s";
    }
}
