using Beaver.Core;
using Beaver.Debugging;
using Godot;

namespace Beaver.Input;

/// <summary>
/// Registers default bindings for keyboard/mouse and gamepad. Gamepad buttons use
/// position-based names (A = bottom face button: Cross on PlayStation, A on Xbox,
/// B on Nintendo), so one binding works on every controller.
/// If an action already exists in Project Settings → Input Map, that definition wins.
/// </summary>
public static class InputSetup
{
    private const int AllDevices = -1;

    public static readonly CVar<float> StickDeadzone =
        new CVar<float>("input.deadzone", 0.2f, "Analog stick deadzone (0-0.9)", CVarFlags.Archive).WithRange(0f, 0.9f);

    public static void RegisterDefaults()
    {
        Add(Actions.MoveForward, Key(Godot.Key.W), Axis(JoyAxis.LeftY, -1));
        Add(Actions.MoveBack, Key(Godot.Key.S), Axis(JoyAxis.LeftY, 1));
        Add(Actions.MoveLeft, Key(Godot.Key.A), Axis(JoyAxis.LeftX, -1));
        Add(Actions.MoveRight, Key(Godot.Key.D), Axis(JoyAxis.LeftX, 1));

        Add(Actions.LookUp, Axis(JoyAxis.RightY, -1));
        Add(Actions.LookDown, Axis(JoyAxis.RightY, 1));
        Add(Actions.LookLeft, Axis(JoyAxis.RightX, -1));
        Add(Actions.LookRight, Axis(JoyAxis.RightX, 1));

        Add(Actions.Jump, Key(Godot.Key.Space), Button(JoyButton.A));
        Add(Actions.Sprint, Key(Godot.Key.Shift), Button(JoyButton.LeftStick));
        Add(Actions.Interact, Key(Godot.Key.E), Button(JoyButton.X));
        Add(Actions.Primary, Mouse(MouseButton.Left), Axis(JoyAxis.TriggerRight, 1));
        Add(Actions.Secondary, Mouse(MouseButton.Right), Axis(JoyAxis.TriggerLeft, 1));
        Add(Actions.ToggleView, Key(Godot.Key.V), Button(JoyButton.RightStick));
        Add(Actions.SwitchTool, Key(Godot.Key.Q), Mouse(MouseButton.WheelUp), Mouse(MouseButton.WheelDown), Button(JoyButton.Y));
        Add(Actions.Pause, Key(Godot.Key.Escape), Button(JoyButton.Start));
        Add(Actions.Skills, Key(Godot.Key.K), Button(JoyButton.DpadUp));

        // Vehicles. Same keys as walking on the keyboard; triggers + left stick on a gamepad.
        Add(Actions.Throttle, Key(Godot.Key.W), Key(Godot.Key.Up), Axis(JoyAxis.TriggerRight, 1));
        Add(Actions.Brake, Key(Godot.Key.S), Key(Godot.Key.Down), Axis(JoyAxis.TriggerLeft, 1));
        Add(Actions.SteerLeft, Key(Godot.Key.A), Key(Godot.Key.Left), Axis(JoyAxis.LeftX, -1));
        Add(Actions.SteerRight, Key(Godot.Key.D), Key(Godot.Key.Right), Axis(JoyAxis.LeftX, 1));
        Add(Actions.Handbrake, Key(Godot.Key.Space), Button(JoyButton.A));
        Add(Actions.WinchIn, Key(Godot.Key.R), Button(JoyButton.RightShoulder));
        Add(Actions.WinchOut, Key(Godot.Key.F), Button(JoyButton.LeftShoulder));
        Add(Actions.WinchRelease, Key(Godot.Key.G), Button(JoyButton.DpadDown));
        Add(Actions.Hook, Key(Godot.Key.F), Button(JoyButton.B));

        // Console: backtick or F1. Gamepad: hold Back/Select/Create + press Start/Options (handled in the console UI).
        Add(Actions.ConsoleToggle, Key(Godot.Key.Quoteleft), Key(Godot.Key.F1));
        Add(Actions.OverlayToggle, Key(Godot.Key.F3));

        ApplyDeadzone();
        StickDeadzone.Changed += ApplyDeadzone;
    }

    private static void ApplyDeadzone()
    {
        foreach (var action in Actions.Analog)
            if (InputMap.HasAction(action)) InputMap.ActionSetDeadzone(action, StickDeadzone.Value);
    }

    private static void Add(StringName action, params InputEvent[] events)
    {
        if (InputMap.HasAction(action))
        {
            Log.Debug($"Input action '{action}' defined in project settings; keeping it.");
            return;
        }
        InputMap.AddAction(action, 0.5f);
        foreach (var e in events) InputMap.ActionAddEvent(action, e);
    }

    private static InputEventKey Key(Key key) => new() { PhysicalKeycode = key, Device = AllDevices };
    private static InputEventMouseButton Mouse(MouseButton b) => new() { ButtonIndex = b, Device = AllDevices };
    private static InputEventJoypadButton Button(JoyButton b) => new() { ButtonIndex = b, Device = AllDevices };
    private static InputEventJoypadMotion Axis(JoyAxis axis, float value) => new() { Axis = axis, AxisValue = value, Device = AllDevices };
}
