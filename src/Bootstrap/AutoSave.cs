using System;
using System.Linq;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim;
using Godot;

namespace Beaver;

/// <summary>
/// Keeps the player's world saved without them thinking about it: loads it at launch ("continue"),
/// saves every few minutes, after buying an upgrade and when quitting. One world slot for now
/// (<c>save.slot</c>); the save system keeps a .bak of the previous save.
/// Test runs (launched with --exec) never load or write it, so they can't touch the player's world.
/// </summary>
public partial class AutoSave : CanvasLayer
{
    public static AutoSave? Instance { get; private set; }

    public static readonly CVar<bool> Enabled = new("save.auto", true, "Save the world automatically (every few minutes, after purchases, on quit)", CVarFlags.Archive);
    private static readonly CVar<float> Interval = new CVar<float>("save.auto_interval", 120f, "Seconds between autosaves").WithRange(10f, 3600f);
    public static readonly CVar<string> Slot = new("save.slot", "world", "Save slot of your world (loaded at launch, autosaved)");
    private static readonly CVar<bool> ContinueOnLaunch = new("save.continue", true, "Load your world at launch", CVarFlags.Archive);

    /// <summary>True when launched with --exec (automated tests): never load or write the world save.
    /// Add --real-save to test the real save path.</summary>
    public static bool TestRun { get; } = OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--exec=")) && !OS.GetCmdlineUserArgs().Contains("--real-save");

    private double _sinceSave;
    private Label _label = null!;
    private Tween? _tween;

    public DateTime? LastSavedUtc { get; private set; }

    public override void _EnterTree() => Instance = this;
    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
        Game.Instance.Events.Unsubscribe<UpgradeChanged>(OnUpgradeChanged);
    }

    public override void _Ready()
    {
        Layer = 30;
        ProcessMode = ProcessModeEnum.Pausable; // the timer stops while the pause menu is open
        _label = new Label { Text = "Saved", Modulate = new Color(1, 1, 1, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        _label.AddThemeFontSizeOverride("font_size", 18);
        _label.AddThemeConstantOverride("outline_size", 4);
        _label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.7f));
        _label.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _label.GrowHorizontal = Control.GrowDirection.Begin;
        _label.GrowVertical = Control.GrowDirection.Begin;
        _label.Position -= new Vector2(24, 20);
        AddChild(_label);
        Game.Instance.Events.Subscribe<UpgradeChanged>(OnUpgradeChanged);
    }

    /// <summary>Called by <see cref="Game"/> before the world scene exists: load the saved world, if any.</summary>
    public static void TryContinue()
    {
        var saves = Game.Instance.Saves;
        if (TestRun || !ContinueOnLaunch.Value || !saves.Exists(Slot.Value)) return;
        try
        {
            var file = saves.Load(Slot.Value);
            Game.Instance.Sim.LoadState(file.State);
            Log.Info($"Continuing your world (saved {file.SavedAtUtc.ToLocalTime():g}).");
        }
        catch (Exception ex)
        {
            // Keep the broken file for inspection; play a fresh world instead of crashing.
            Log.Error($"Could not load your world ({ex.Message}). Starting a fresh one; the old file is untouched until the next save, and a .bak of the one before it is kept.");
        }
    }

    public override void _Process(double delta)
    {
        if (!Enabled.Value || TestRun) return;
        _sinceSave += delta;
        if (_sinceSave >= Interval.Value) Save("autosave");
    }

    private void OnUpgradeChanged(UpgradeChanged e)
    {
        if (e.Level > e.Previous && e.PlayerId == Simulation.LocalPlayerId) Save("purchase");
    }

    /// <summary>Save the world now (no-op in test runs or with save.auto 0 unless forced). Returns false on failure.</summary>
    public bool Save(string reason, bool force = false)
    {
        if (TestRun || (!Enabled.Value && !force)) return false;
        _sinceSave = 0;
        try
        {
            using (Profiler.Measure("Save.World"))
            {
                Game.Instance.RaiseBeforeSave();
                Game.Instance.Saves.Save(Slot.Value, Game.Instance.Sim.State, Game.Instance.Version);
            }
            LastSavedUtc = DateTime.UtcNow;
            Log.Debug($"World saved ({reason}).");
            Flash("Saved");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Saving failed: {ex.Message}");
            Flash("Save failed!");
            return false;
        }
    }

    private void Flash(string text)
    {
        if (!IsInsideTree()) return;
        _label.Text = text;
        _tween?.Kill();
        _label.Modulate = new Color(1, 1, 1, 0.85f);
        _tween = CreateTween();
        _tween.SetPauseMode(Tween.TweenPauseMode.Process);
        _tween.TweenInterval(1.2f);
        _tween.TweenProperty(_label, "modulate:a", 0f, 0.6f);
    }

    // ------------------------------------------------------------------ console

    [ConCommand("save.now", "Save your world now (the autosave slot)")]
    private static string SaveNow()
    {
        if (TestRun) return "Test run (--exec): the world save is never written. Use 'save <slot>' instead.";
        return Instance?.Save("console", force: true) == true ? $"Saved to '{Slot.Value}'." : "Save failed (see log).";
    }

    [ConCommand("save.status", "When your world was last saved, and the autosave settings")]
    private static string Status()
    {
        var i = Instance;
        string last = i?.LastSavedUtc is { } t ? $"{(DateTime.UtcNow - t).TotalSeconds:0} s ago" : "not yet this session";
        return $"Slot '{Slot.Value}', autosave {(Enabled.Value ? "on" : "off")} every {Interval.Value:0} s, last saved {last}" +
               $"{(TestRun ? " (test run: never written)" : "")}. Exists on disk: {Game.Instance.Saves.Exists(Slot.Value)}";
    }
}
