using System;
using System.Globalization;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Sim;
using Godot;

namespace Beaver.UI;

/// <summary>
/// Pause menu (Esc / Start): Resume, Skills, Settings, Save, New world, Save &amp; quit.
/// Pauses the scene tree and the simulation while open (single player; in co-op it will only
/// open the menu). Controller-first: focus starts on Resume, cancel goes back a page, Pause closes.
/// Settings rows are bound to console variables by name, so they always show the live values.
/// </summary>
public partial class PauseMenu : CanvasLayer
{
    public static PauseMenu? Instance { get; private set; }

    private const string PreviousSlot = "world-previous";

    private Control _root = null!;
    private VBoxContainer _main = null!, _settings = null!, _confirm = null!;
    private Label _savedInfo = null!, _footer = null!;
    private Button _resume = null!, _settingsBack = null!, _confirmCancel = null!;
    private bool _simWasPaused;

    public bool IsOpen => _root.Visible;

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        if (IsOpen) Unpause();
    }

    public override void _Ready()
    {
        Layer = 25;
        ProcessMode = ProcessModeEnum.Always;

        _root = new Control { Visible = false };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.55f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);
        var panel = UiStyle.Panel(560);
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        _main = Page(box);
        _main.AddChild(UiStyle.Label("Paused", 32, Colors.White));
        _savedInfo = UiStyle.Label("", 16, UiStyle.Dim);
        _main.AddChild(_savedInfo);
        _main.AddChild(new HSeparator());
        _resume = MenuButton(_main, "Resume", Close);
        MenuButton(_main, "Skills", () => { Close(); SkillTree.Open(); });
        MenuButton(_main, "Settings", () => Show(_settings, _settingsBack));
        MenuButton(_main, "Save now", () =>
        {
            bool ok = AutoSave.Instance?.Save("menu", force: true) == true;
            _savedInfo.Text = ok ? "Saved just now." : AutoSave.TestRun ? "Test run: the world save is not written." : "Save failed (see log).";
        });
        MenuButton(_main, "New world…", () => Show(_confirm, _confirmCancel));
        MenuButton(_main, "Save & quit", SaveAndQuit);

        _settings = Page(box);
        _settings.AddChild(UiStyle.Label("Settings", 32, Colors.White));
        _settings.AddChild(new HSeparator());
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 18);
        grid.AddThemeConstantOverride("v_separation", 10);
        _settings.AddChild(grid);
        SliderRow(grid, "Mouse sensitivity", "cam.mouse_sens", 0.02, 0.6, 0.01, "0.00");
        SliderRow(grid, "Controller look speed", "cam.stick_sens", 60, 600, 10, "0");
        SliderRow(grid, "Field of view", "cam.fov", 50, 110, 1, "0°");
        SliderRow(grid, "Camera shake", "cam.shake", 0, 2, 0.1, "0'%'", percent: true);
        ToggleRow(grid, "Invert look up/down", "cam.invert_y");
        ToggleRow(grid, "First-person view", "cam.first_person");
        ToggleRow(grid, "Tutorial hints", "hints.enabled");
        ToggleRow(grid, "Autosave", "save.auto");
        _settings.AddChild(new HSeparator());
        _settingsBack = MenuButton(_settings, "Back", () => Show(_main, _resume));

        _confirm = Page(box);
        _confirm.AddChild(UiStyle.Label("Start a new world?", 30, Colors.White));
        var text = UiStyle.Label("You start over at camp with no money or upgrades, on a new map.\n" +
                                 $"Your current world is kept as a backup (slot '{PreviousSlot}').\nTutorial hints will show again.", 17, UiStyle.Dim);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.CustomMinimumSize = new Vector2(500, 0);
        _confirm.AddChild(text);
        _confirm.AddChild(new HSeparator());
        _confirmCancel = MenuButton(_confirm, "Keep playing this world", () => Show(_main, _resume));
        var go = MenuButton(_confirm, "Start a new world", StartNewWorld);
        go.AddThemeColorOverride("font_color", UiStyle.Bad);
        go.AddThemeColorOverride("font_focus_color", UiStyle.Bad);
        go.AddThemeColorOverride("font_hover_color", UiStyle.Bad);

        box.AddChild(new HSeparator());
        _footer = UiStyle.Label("", 16, UiStyle.Dim);
        box.AddChild(_footer);
    }

    // ------------------------------------------------------------------ building blocks

    private static VBoxContainer Page(VBoxContainer parent)
    {
        var page = new VBoxContainer { Visible = false };
        page.AddThemeConstantOverride("separation", 10);
        parent.AddChild(page);
        return page;
    }

    private static Button MenuButton(Container parent, string text, Action onPressed)
    {
        var b = UiStyle.Button(text);
        b.CustomMinimumSize = new Vector2(0, 50);
        b.Pressed += onPressed;
        parent.AddChild(b);
        return b;
    }

    private static void SliderRow(GridContainer grid, string label, string cvarName, double min, double max, double step, string format, bool percent = false)
    {
        if (!CVarRegistry.TryGet(cvarName, out var cvar)) { Log.Warn($"Pause menu: no cvar {cvarName}"); return; }
        grid.AddChild(UiStyle.Label(label, 19, Colors.White));
        var slider = UiStyle.Slider(min, max, step);
        slider.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        var value = UiStyle.Label("", 18, UiStyle.Gold);
        value.CustomMinimumSize = new Vector2(64, 0);
        string Show(double v) => (percent ? v * 100 : v).ToString(format, CultureInfo.InvariantCulture);
        void Sync()
        {
            if (double.TryParse(cvar.ValueString, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) slider.SetValueNoSignal(v);
            value.Text = Show(slider.Value);
        }
        slider.ValueChanged += v =>
        {
            cvar.TrySetFromString(v.ToString(CultureInfo.InvariantCulture), out _);
            value.Text = Show(v);
        };
        slider.VisibilityChanged += Sync;
        Sync();
        grid.AddChild(slider);
        grid.AddChild(value);
    }

    private static void ToggleRow(GridContainer grid, string label, string cvarName)
    {
        if (!CVarRegistry.TryGet(cvarName, out var cvar)) { Log.Warn($"Pause menu: no cvar {cvarName}"); return; }
        grid.AddChild(UiStyle.Label(label, 19, Colors.White));
        var toggle = UiStyle.Button("");
        toggle.ToggleMode = true;
        toggle.CustomMinimumSize = new Vector2(110, 40);
        toggle.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        void Look(bool on)
        {
            toggle.Text = on ? "On" : "Off";
            var c = on ? UiStyle.Good : UiStyle.Dim;
            foreach (var key in new[] { "font_color", "font_focus_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
                toggle.AddThemeColorOverride(key, c);
        }
        void Sync() { toggle.SetPressedNoSignal(cvar.ValueString == "1"); Look(toggle.ButtonPressed); }
        toggle.Toggled += on => { cvar.TrySetFromString(on ? "1" : "0", out _); Look(on); };
        toggle.VisibilityChanged += Sync;
        Sync();
        grid.AddChild(toggle);
        grid.AddChild(new Control());
    }

    private void Show(VBoxContainer page, Control focus)
    {
        foreach (var p in new[] { _main, _settings, _confirm }) p.Visible = p == page;
        focus.CallDeferred(Control.MethodName.GrabFocus);
        if (page == _main) UpdateSavedInfo();
    }

    private void UpdateSavedInfo()
    {
        var auto = AutoSave.Instance;
        _savedInfo.Text = AutoSave.TestRun ? "Test run: your world save is not touched."
            : auto?.LastSavedUtc is { } t ? $"Your world saves automatically. Last saved {Ago(DateTime.UtcNow - t)}."
            : "Your world saves automatically.";
    }

    private static string Ago(TimeSpan span) =>
        span.TotalSeconds < 60 ? "less than a minute ago" : span.TotalMinutes < 2 ? "a minute ago" : $"{span.TotalMinutes:0} minutes ago";

    // ------------------------------------------------------------------ open / close / actions

    public static void Open()
    {
        var m = Instance;
        if (m == null || m.IsOpen) return;
        m._root.Visible = true;
        Game.Instance.BlockGameplayInput(m);
        m._simWasPaused = Game.Instance.Sim.Paused;
        Game.Instance.Sim.Paused = true;
        m.GetTree().Paused = true;
        m.Show(m._main, m._resume);
    }

    public void Close()
    {
        if (!IsOpen) return;
        _root.Visible = false;
        GetViewport().GuiReleaseFocus();
        Unpause();
        Game.Instance.UnblockGameplayInput(this);
        Game.Instance.SaveSettings(); // settings changed here persist right away
    }

    private void Unpause()
    {
        GetTree().Paused = false;
        Game.Instance.Sim.Paused = _simWasPaused;
    }

    private void SaveAndQuit()
    {
        GetTree().Paused = false;
        Game.Instance.Quit();
    }

    private void StartNewWorld()
    {
        var game = Game.Instance;
        if (!AutoSave.TestRun)
        {
            try
            {
                game.RaiseBeforeSave();
                game.Saves.Save(PreviousSlot, game.Sim.State, game.Version);
            }
            catch (Exception ex) { Log.Error($"Could not back up the old world: {ex.Message}"); }
        }
        Close();
        game.Console.Execute("hints.reset");
        game.Sim.LoadState(new GameState());
        _ = game.Sim.World; // picks a new seed; GameWorld rebuilds the scene for it
        if (!AutoSave.TestRun)
        {
            // Write the fresh world straight away, so quitting now can't bring the old one back.
            try { game.Saves.Save(AutoSave.Slot.Value, game.Sim.State, game.Version); }
            catch (Exception ex) { Log.Error($"Could not save the new world: {ex.Message}"); }
        }
        Log.Info($"Started a new world (seed {game.Sim.State.WorldSeed}). The old one is in slot '{PreviousSlot}'.");
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        string cancel = InputPrompts.For("ui_cancel"), pause = InputPrompts.For(Actions.Pause);
        _footer.Text = $"[{InputPrompts.For("ui_accept")}] Select    [{cancel}] Back" + (pause != cancel ? $"    [{pause}] Resume" : "");
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsOpen) return;
        if (e.IsActionPressed(Actions.Pause)) Close();
        else if (e.IsActionPressed("ui_cancel"))
        {
            if (_main.Visible) Close();
            else Show(_main, _resume);
        }
        else return;
        GetViewport().SetInputAsHandled();
    }

    // ------------------------------------------------------------------ console

    [ConCommand("pause.open", "Open the pause menu")]
    private static string OpenCmd() { Open(); return Instance?.IsOpen == true ? "Pause menu open." : "No pause menu."; }

    [ConCommand("pause.close", "Close the pause menu")]
    private static string CloseCmd()
    {
        bool was = Instance?.IsOpen == true;
        Instance?.Close();
        return was ? "Pause menu closed." : "Pause menu was not open.";
    }

    [ConCommand("world.new", "Start a new world like the pause menu does (old world backed up to 'world-previous', hints reset)")]
    private static string NewWorldCmd()
    {
        if (Instance == null) return "No pause menu.";
        Instance.StartNewWorld();
        return "New world started.";
    }

    [ConCommand("pause.page", "Show a pause menu page: pause.page main|settings|newworld")]
    private static string PageCmd(string page)
    {
        var m = Instance;
        if (m == null) return "No pause menu.";
        Open();
        switch (page)
        {
            case "settings": m.Show(m._settings, m._settingsBack); break;
            case "newworld": m.Show(m._confirm, m._confirmCancel); break;
            default: m.Show(m._main, m._resume); break;
        }
        return $"Showing {page}.";
    }
}
