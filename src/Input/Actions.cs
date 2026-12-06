using Godot;

namespace Beaver.Input;

/// <summary>
/// Every gameplay input action name. Always reference these (never raw strings or keys)
/// so rebinding and controller support work everywhere.
/// </summary>
public static class Actions
{
    public static readonly StringName MoveForward = "move_forward";
    public static readonly StringName MoveBack = "move_back";
    public static readonly StringName MoveLeft = "move_left";
    public static readonly StringName MoveRight = "move_right";
    public static readonly StringName LookUp = "look_up";
    public static readonly StringName LookDown = "look_down";
    public static readonly StringName LookLeft = "look_left";
    public static readonly StringName LookRight = "look_right";
    public static readonly StringName Jump = "jump";
    public static readonly StringName Sprint = "sprint";
    public static readonly StringName Interact = "interact";
    /// <summary>Use tool / chop (LMB, R2).</summary>
    public static readonly StringName Primary = "primary";
    /// <summary>Aim / alternate (RMB, L2).</summary>
    public static readonly StringName Secondary = "secondary";
    public static readonly StringName ToggleView = "toggle_view";
    /// <summary>Swap between your tools (axe / chainsaw): Q or mouse wheel, Triangle/Y.</summary>
    public static readonly StringName SwitchTool = "switch_tool";
    public static readonly StringName Pause = "pause";
    /// <summary>Open the skill tree: K, D-pad up.</summary>
    public static readonly StringName Skills = "skills";
    public static readonly StringName ConsoleToggle = "console_toggle";
    public static readonly StringName OverlayToggle = "overlay_toggle";

    public static readonly StringName[] Gameplay =
    {
        MoveForward, MoveBack, MoveLeft, MoveRight, LookUp, LookDown, LookLeft, LookRight,
        Jump, Sprint, Interact, Primary, Secondary, ToggleView, SwitchTool, Pause, Skills,
    };

    public static readonly StringName[] Analog =
    {
        MoveForward, MoveBack, MoveLeft, MoveRight, LookUp, LookDown, LookLeft, LookRight,
    };
}
