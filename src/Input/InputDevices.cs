using System;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Godot;

namespace Beaver.Input;

public enum InputDeviceKind { KeyboardMouse, Gamepad }

public enum GamepadFamily { Generic, Xbox, PlayStation, Nintendo, SteamDeck }

/// <summary>Raised on the EventBus when the player switches between keyboard/mouse and gamepad.</summary>
public sealed record InputDeviceChanged(InputDeviceKind Kind, GamepadFamily Family);

/// <summary>
/// Tracks which device the player is actively using so UI can show matching button
/// prompts, and handles controller connect/disconnect.
/// </summary>
public partial class InputDevices : Node
{
    public static InputDevices Instance { get; private set; } = null!;

    private static readonly CVar<bool> LogDeviceChanges =
        new("input.log_device", false, "Log every keyboard/gamepad switch");

    public InputDeviceKind Kind { get; private set; } = InputDeviceKind.KeyboardMouse;
    public GamepadFamily Family { get; private set; } = GamepadFamily.Generic;
    /// <summary>Device index of the last used gamepad (for rumble), or -1.</summary>
    public int LastGamepad { get; private set; } = -1;

    public override void _EnterTree()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
    }

    public override void _Ready()
    {
        Godot.Input.JoyConnectionChanged += OnJoyConnectionChanged;
        foreach (int device in Godot.Input.GetConnectedJoypads())
            Log.Info($"Controller found: [{device}] {Godot.Input.GetJoyName(device)} ({Classify(device)})");
    }

    public override void _ExitTree() => Godot.Input.JoyConnectionChanged -= OnJoyConnectionChanged;

    private void OnJoyConnectionChanged(long device, bool connected)
    {
        int id = (int)device;
        if (connected) Log.Info($"Controller connected: [{id}] {Godot.Input.GetJoyName(id)} ({Classify(id)})");
        else
        {
            Log.Warn($"Controller disconnected: [{id}]");
            if (id == LastGamepad) LastGamepad = -1;
        }
    }

    public override void _Input(InputEvent e)
    {
        switch (e)
        {
            case InputEventKey { Pressed: true }:
            case InputEventMouseButton { Pressed: true }:
                SetKind(InputDeviceKind.KeyboardMouse, Family);
                break;
            case InputEventMouseMotion motion when motion.Relative.LengthSquared() > 4f:
                SetKind(InputDeviceKind.KeyboardMouse, Family);
                break;
            case InputEventJoypadButton { Pressed: true } button:
                UseGamepad(button.Device);
                break;
            case InputEventJoypadMotion motion when Mathf.Abs(motion.AxisValue) > 0.5f:
                UseGamepad(motion.Device);
                break;
        }
    }

    private void UseGamepad(int device)
    {
        LastGamepad = device;
        SetKind(InputDeviceKind.Gamepad, Classify(device));
    }

    private void SetKind(InputDeviceKind kind, GamepadFamily family)
    {
        if (kind == Kind && family == Family) return;
        Kind = kind;
        Family = family;
        if (LogDeviceChanges) Log.Info($"Input device: {kind}{(kind == InputDeviceKind.Gamepad ? $" ({family})" : "")}");
        Game.Instance.Events.Publish(new InputDeviceChanged(kind, family));
    }

    public static GamepadFamily Classify(int device)
    {
        string name = Godot.Input.GetJoyName(device).ToLowerInvariant();
        if (name.Contains("steam deck")) return GamepadFamily.SteamDeck;
        if (name.Contains("ps5") || name.Contains("ps4") || name.Contains("dualsense") || name.Contains("dualshock")
            || name.Contains("playstation") || name.Contains("sony")) return GamepadFamily.PlayStation;
        if (name.Contains("xbox") || name.Contains("xinput") || name.Contains("microsoft")) return GamepadFamily.Xbox;
        if (name.Contains("nintendo") || name.Contains("switch") || name.Contains("pro controller") || name.Contains("joy-con"))
            return GamepadFamily.Nintendo;
        return GamepadFamily.Generic;
    }

    // ------------------------------------------------------------------ console

    [ConCommand("input.device", "Show the active input device")]
    private static string DeviceCmd()
    {
        var d = Instance;
        return d.Kind == InputDeviceKind.Gamepad
            ? $"Gamepad: {d.Family} [{d.LastGamepad}] {Godot.Input.GetJoyName(d.LastGamepad)}"
            : "Keyboard & mouse";
    }

    [ConCommand("input.joys", "List connected controllers")]
    private static string JoysCmd()
    {
        var pads = Godot.Input.GetConnectedJoypads();
        if (pads.Count == 0) return "No controllers connected.";
        var sb = new StringBuilder();
        foreach (int id in pads)
            sb.Append($"  [{id}] {Godot.Input.GetJoyName(id)}  family={Classify(id)}  guid={Godot.Input.GetJoyGuid(id)}\n");
        return sb.ToString().TrimEnd();
    }

    [ConCommand("input.prompts", "Show the button prompt for every action on the current device")]
    private static string PromptsCmd()
    {
        var sb = new StringBuilder();
        foreach (var action in Actions.Gameplay.Append(Actions.ConsoleToggle).Append(Actions.OverlayToggle))
            sb.Append($"  {action,-16} {InputPrompts.For(action)}\n");
        return sb.ToString().TrimEnd();
    }

    [ConCommand("input.simkey", "Simulate a key press+release (for automated tests): input.simkey <key>")]
    private static string SimKey(string key)
    {
        var code = OS.FindKeycodeFromString(key);
        if (code == Key.None) return $"Unknown key '{key}'.";
        Godot.Input.ParseInputEvent(new InputEventKey { Keycode = code, PhysicalKeycode = code, Pressed = true });
        Godot.Input.ParseInputEvent(new InputEventKey { Keycode = code, PhysicalKeycode = code, Pressed = false });
        return $"Simulated {key}";
    }

    [ConCommand("input.hold", "Hold an input action for some seconds (for automated tests): input.hold <action> <seconds>")]
    private static string Hold(string action, float seconds)
    {
        if (!InputMap.HasAction(action)) return $"Unknown action '{action}'. See input.bindings.";
        Godot.Input.ActionPress(action);
        var tree = (SceneTree)Engine.GetMainLoop();
        tree.CreateTimer(seconds, processAlways: true, processInPhysics: true).Timeout += () => Godot.Input.ActionRelease(action);
        return $"Holding {action} for {seconds}s";
    }

    [ConCommand("input.bindings", "List every binding of every action (all devices)")]
    private static string BindingsCmd()
    {
        var sb = new StringBuilder();
        foreach (var action in Actions.Gameplay.Append(Actions.ConsoleToggle).Append(Actions.OverlayToggle))
        {
            if (!InputMap.HasAction(action)) { sb.Append($"  {action,-16} (missing)\n"); continue; }
            var names = InputMap.ActionGetEvents(action).Select(ev => ev.AsText());
            sb.Append($"  {action,-16} {string.Join(", ", names)}\n");
        }
        return sb.ToString().TrimEnd();
    }
}
