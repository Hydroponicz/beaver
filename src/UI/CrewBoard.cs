using Beaver.Debugging;
using Beaver.Input;
using Godot;

namespace Beaver.UI;

/// <summary>
/// The bunkhouse's hiring screen: a window around the <see cref="CrewPanel"/> (hire, hauling on/off, let go).
/// Controller-first like the order board: focus starts on Hire (or the first worker when the crew is full),
/// cancel / Interact / Pause closes.
/// </summary>
public partial class CrewBoard : CanvasLayer
{
    public static CrewBoard? Instance { get; private set; }

    private Control _root = null!;
    private CrewPanel _crew = null!;
    private Label _status = null!, _footer = null!;
    private Button _close = null!;
    private Tween? _statusTween;

    public bool IsOpen => _root.Visible;
    public ulong ClosedFrame { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        Game.Instance.UnblockGameplayInput(this);
    }

    public override void _Ready()
    {
        Layer = 20;
        ProcessMode = ProcessModeEnum.Always;

        _root = new Control { Visible = false };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = UiStyle.Panel(760);
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        var header = new HBoxContainer();
        header.AddChild(UiStyle.Label("Bunkhouse", 30, Colors.White));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var hint = UiStyle.Label("Woodcutters work while you do", 16, UiStyle.Dim);
        hint.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        header.AddChild(hint);
        box.AddChild(header);
        box.AddChild(new HSeparator());

        _crew = new CrewPanel { Status = ShowStatus };
        box.AddChild(_crew);

        box.AddChild(new HSeparator());
        _status = UiStyle.Label(" ", 18, UiStyle.Dim);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_status);
        var bottom = new HBoxContainer();
        _footer = UiStyle.Label("", 16, UiStyle.Dim);
        _footer.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        bottom.AddChild(_footer);
        bottom.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _close = UiStyle.Button("Close");
        _close.Pressed += Close;
        bottom.AddChild(_close);
        box.AddChild(bottom);
    }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.Modulate = color;
        _statusTween?.Kill();
        _statusTween = CreateTween();
        _statusTween.TweenInterval(2.5f);
        _statusTween.TweenProperty(_status, "modulate:a", 0f, 0.6f);
    }

    public static void Open()
    {
        var b = Instance;
        if (b == null || b.IsOpen) return;
        b._root.Visible = true;
        b._status.Text = " ";
        Game.Instance.BlockGameplayInput(b);
        b._crew.Opened();
        b._crew.CallDeferred(CrewPanel.MethodName.FocusBest);
        Hints.Instance?.Complete("crew_opened");
    }

    public void Close()
    {
        if (!IsOpen) return;
        _root.Visible = false;
        ClosedFrame = Engine.GetProcessFrames();
        GetViewport().GuiReleaseFocus();
        Game.Instance.UnblockGameplayInput(this);
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        _footer.Text = $"[{InputPrompts.For("ui_accept")}] Select    [{InputPrompts.For("ui_cancel")}] Close";
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsOpen) return;
        if (e.IsActionPressed("ui_cancel") || e.IsActionPressed(Actions.Interact) || e.IsActionPressed(Actions.Pause))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    [ConCommand("crew.open", "Open the bunkhouse hiring screen (anywhere)")]
    private static string OpenCmd() { Open(); return Instance?.IsOpen == true ? "Crew screen open." : "No bunkhouse."; }

    [ConCommand("crew.close", "Close the bunkhouse hiring screen")]
    private static string CloseCmd()
    {
        if (Instance?.IsOpen != true) return "It wasn't open.";
        Instance.Close();
        return "Closed.";
    }
}
