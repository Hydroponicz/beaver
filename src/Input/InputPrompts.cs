using Godot;

namespace Beaver.Input;

/// <summary>
/// Converts an action into a human-readable prompt for the device the player is using
/// ("E", "LMB", "Square", "X", "Y"...). Text for now; swap for glyph icons later.
/// </summary>
public static class InputPrompts
{
    public static string For(StringName action)
    {
        var devices = InputDevices.Instance;
        bool pad = devices != null && devices.Kind == InputDeviceKind.Gamepad;
        var family = devices?.Family ?? GamepadFamily.Generic;
        if (!InputMap.HasAction(action)) return "?";

        foreach (var e in InputMap.ActionGetEvents(action))
        {
            if (!pad)
            {
                if (e is InputEventKey key) return OS.GetKeycodeString(ToLayoutKey(key));
                if (e is InputEventMouseButton mb) return MouseName(mb.ButtonIndex);
            }
            else
            {
                if (e is InputEventJoypadButton jb) return ButtonName(jb.ButtonIndex, family);
                if (e is InputEventJoypadMotion jm) return AxisName(jm.Axis, jm.AxisValue, family);
            }
        }
        if (!pad && (action == Actions.LookUp || action == Actions.LookDown || action == Actions.LookLeft || action == Actions.LookRight))
            return "Mouse";
        return "unbound";
    }

    /// <summary>
    /// The key as labeled on the player's keyboard layout (e.g. physical W shows as Z on AZERTY).
    /// </summary>
    public static Key ToLayoutKey(InputEventKey key)
    {
        if (key.PhysicalKeycode == Key.None) return key.Keycode;
        // Headless (automated tests) has no keyboard layout support.
        if (DisplayServer.GetName() == "headless") return key.PhysicalKeycode;
        var k = DisplayServer.KeyboardGetKeycodeFromPhysical(key.PhysicalKeycode);
        return k == Key.None ? key.PhysicalKeycode : k;
    }

    private static string MouseName(MouseButton b) => b switch
    {
        MouseButton.Left => "LMB",
        MouseButton.Right => "RMB",
        MouseButton.Middle => "MMB",
        MouseButton.WheelUp => "Wheel Up",
        MouseButton.WheelDown => "Wheel Down",
        _ => b.ToString(),
    };

    public static string ButtonName(JoyButton b, GamepadFamily f) => f switch
    {
        GamepadFamily.PlayStation => b switch
        {
            JoyButton.A => "Cross", JoyButton.B => "Circle", JoyButton.X => "Square", JoyButton.Y => "Triangle",
            JoyButton.LeftShoulder => "L1", JoyButton.RightShoulder => "R1",
            JoyButton.LeftStick => "L3", JoyButton.RightStick => "R3",
            JoyButton.Back => "Create", JoyButton.Start => "Options", JoyButton.Guide => "PS",
            JoyButton.Touchpad => "Touchpad", _ => DPad(b),
        },
        GamepadFamily.Nintendo => b switch
        {
            // Godot uses positional names; Nintendo labels are swapped.
            JoyButton.A => "B", JoyButton.B => "A", JoyButton.X => "Y", JoyButton.Y => "X",
            JoyButton.LeftShoulder => "L", JoyButton.RightShoulder => "R",
            JoyButton.LeftStick => "LS", JoyButton.RightStick => "RS",
            JoyButton.Back => "-", JoyButton.Start => "+", JoyButton.Guide => "Home", _ => DPad(b),
        },
        _ => b switch
        {
            JoyButton.A => "A", JoyButton.B => "B", JoyButton.X => "X", JoyButton.Y => "Y",
            JoyButton.LeftShoulder => "LB", JoyButton.RightShoulder => "RB",
            JoyButton.LeftStick => "LS", JoyButton.RightStick => "RS",
            JoyButton.Back => "View", JoyButton.Start => "Menu", JoyButton.Guide => "Guide", _ => DPad(b),
        },
    };

    private static string DPad(JoyButton b) => b switch
    {
        JoyButton.DpadUp => "D-Pad Up", JoyButton.DpadDown => "D-Pad Down",
        JoyButton.DpadLeft => "D-Pad Left", JoyButton.DpadRight => "D-Pad Right",
        _ => b.ToString(),
    };

    public static string AxisName(JoyAxis axis, float value, GamepadFamily f)
    {
        bool ps = f == GamepadFamily.PlayStation;
        bool nin = f == GamepadFamily.Nintendo;
        return axis switch
        {
            JoyAxis.TriggerLeft => ps ? "L2" : nin ? "ZL" : "LT",
            JoyAxis.TriggerRight => ps ? "R2" : nin ? "ZR" : "RT",
            JoyAxis.LeftX or JoyAxis.LeftY => "Left Stick",
            JoyAxis.RightX or JoyAxis.RightY => "Right Stick",
            _ => axis.ToString(),
        };
    }
}
