using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Input;
using Beaver.Save;
using Beaver.Sim;
using Godot;

namespace Beaver;

/// <summary>
/// The single autoload. Owns the simulation, event bus, saves, console and input tracking,
/// and bridges the engine-independent core to Godot. Access via <see cref="Instance"/>.
/// </summary>
public partial class Game : Node
{
    public static Game Instance { get; private set; } = null!;

    public const string SettingsPath = "user://settings.cfg";

    public Simulation Sim { get; } = new();
    public EventBus Events { get; } = new();
    public SaveSystem Saves { get; private set; } = null!;
    public DevConsole Console => DevConsole.Instance;
    public string Version => ProjectSettings.GetSetting("application/config/version").AsString();

    /// <summary>True when the dev console is available (debug builds, or launched with --console).</summary>
    public bool ConsoleEnabled { get; private set; }

    /// <summary>True while a UI (console, menus) owns input. Gameplay code must check this.</summary>
    public bool GameplayInputBlocked => _inputBlockers.Count > 0;

    private readonly HashSet<object> _inputBlockers = new();
    private readonly List<SimEvent> _eventBuffer = new();
    private bool _mouseWantedCaptured;

    /// <summary>Mirror console output to stdout (on by default when running headless, for automated tests).</summary>
    private static readonly CVar<bool> ConsoleToStdout =
        new("con.stdout", false, "Mirror all console output to the terminal/editor output");

    private static readonly CVar<double> SimTickRate =
        new CVar<double>("sim.tickrate", 20.0, "Simulation ticks per second", CVarFlags.Cheat).WithRange(1.0, 240.0);

    public override void _EnterTree()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    public override void _Ready()
    {
        if (DisplayServer.GetName() == "headless") ConsoleToStdout.Value = true;
        DevConsole.Instance.Output += line => { if (ConsoleToStdout.Value) GD.Print(line.Text); };
        Log.Message += OnLogMessage;
        Log.MinLevel = OS.IsDebugBuild() ? LogLevel.Debug : LogLevel.Info;

        ConsoleEnabled = OS.IsDebugBuild() || OS.GetCmdlineUserArgs().Contains("--console");

        Saves = new SaveSystem(ProjectSettings.GlobalizePath("user://saves"));
        Console.FileReader = ReadScript;

        InputSetup.RegisterDefaults();
        LoadData();
        int commandCount = Console.RegisterFromAssembly(Assembly.GetExecutingAssembly());

        Sim.TickRate = SimTickRate.Value;
        SimTickRate.Changed += () => Sim.TickRate = SimTickRate.Value;

        AddChild(new InputDevices { Name = "InputDevices" });
        AddChild(new KeyBinds { Name = "KeyBinds" });
        AddChild(new DebugOverlay { Name = "DebugOverlay" });
        if (ConsoleEnabled) AddChild(new DebugConsoleUI { Name = "DebugConsole" });

        // Player settings first, then dev scripts (res:// ships with the game, user:// is per machine).
        if (ReadScript(SettingsPath) != null) Console.Execute("exec " + SettingsPath);
        if (ConsoleEnabled)
        {
            if (ReadScript("res://debug/autoexec.cfg") != null) Console.Execute("exec res://debug/autoexec.cfg");
            if (ReadScript("user://autoexec.cfg") != null) Console.Execute("exec user://autoexec.cfg");
        }

        AddChild(new AutoSave { Name = "AutoSave" });
        AutoSave.TryContinue(); // before the world scene is built, so it builds the saved map directly

        // Launch option: -- --exec="give money 100; wallet" runs commands after startup.
        foreach (var arg in OS.GetCmdlineUserArgs())
            if (arg.StartsWith("--exec="))
                CallDeferred(MethodName.RunLaunchCommands, arg["--exec=".Length..].Trim('"'));

        Log.Info($"Beaver {Version} ready. {commandCount} commands, {CVarRegistry.All.Count()} variables. " +
                 (ConsoleEnabled ? "Press ` or F1 (gamepad: Back + Start) for the console." : ""));
    }

    public override void _Process(double delta)
    {
        Profiler.EndFrame();

        using (Profiler.Measure("Sim.Advance"))
            Sim.Advance(delta);

        PumpSimEvents();
    }

    /// <summary>Publishes pending simulation events now (call after Sim.Execute for same-frame feedback).</summary>
    /// <summary>Raised right before the world is saved, so presentation-owned state (e.g. where logs lie) can be written to the sim.</summary>
    public event System.Action? BeforeSave;

    public void RaiseBeforeSave() => BeforeSave?.Invoke();

    public void PumpSimEvents()
    {
        _eventBuffer.Clear();
        Sim.DrainEvents(_eventBuffer);
        foreach (var evt in _eventBuffer) Events.Publish(evt);
    }

    /// <summary>Loads data-driven content (species, later tools/machines/recipes).</summary>
    private static void LoadData()
    {
        const string trees = "res://data/trees.json";
        using var f = FileAccess.Open(trees, FileAccess.ModeFlags.Read);
        if (f == null) { Log.Error($"Missing {trees}"); return; }
        int n = Beaver.Sim.Trees.TreeSpeciesDb.LoadJson(f.GetAsText());
        Log.Debug($"Loaded {n} tree species.");

        const string world = "res://data/world.json";
        using var w = FileAccess.Open(world, FileAccess.ModeFlags.Read);
        if (w == null) Log.Warn($"Missing {world}, using built-in world settings");
        else Beaver.Sim.World.WorldParams.Current = Beaver.Sim.World.WorldParams.FromJson(w.GetAsText());

        const string upgrades = "res://data/upgrades.json";
        using var u = FileAccess.Open(upgrades, FileAccess.ModeFlags.Read);
        if (u == null) Log.Error($"Missing {upgrades}");
        else Log.Debug($"Loaded {Beaver.Sim.UpgradeDb.LoadJson(u.GetAsText())} upgrades.");

        const string challenges = "res://data/challenges.json";
        using var c = FileAccess.Open(challenges, FileAccess.ModeFlags.Read);
        if (c == null) Log.Error($"Missing {challenges}");
        else Log.Debug($"Loaded {Beaver.Sim.ChallengeDb.LoadJson(c.GetAsText())} challenges.");

        const string orders = "res://data/orders.json";
        using var o = FileAccess.Open(orders, FileAccess.ModeFlags.Read);
        if (o == null) Log.Error($"Missing {orders}");
        else Log.Debug($"Loaded {Beaver.Sim.OrderDb.LoadJson(o.GetAsText())} order templates.");

        const string skills = "res://data/skills.json";
        using var k = FileAccess.Open(skills, FileAccess.ModeFlags.Read);
        if (k == null) Log.Error($"Missing {skills}");
        else Log.Debug($"Loaded {Beaver.Sim.SkillDb.LoadJson(k.GetAsText())} skills.");

        const string workers = "res://data/workers.json";
        using var wk = FileAccess.Open(workers, FileAccess.ModeFlags.Read);
        if (wk == null) Log.Error($"Missing {workers}");
        else Log.Debug($"Loaded crew settings (max {Beaver.Sim.WorkerDb.LoadJson(wk.GetAsText())} woodcutters).");

        const string vehicles = "res://data/vehicles.json";
        using var vh = FileAccess.Open(vehicles, FileAccess.ModeFlags.Read);
        if (vh == null) Log.Error($"Missing {vehicles}");
        else Log.Debug($"Loaded {Beaver.Sim.VehicleDb.LoadJson(vh.GetAsText())} vehicles.");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) SaveOnQuit();
        else if (what == NotificationPredelete && Instance == this)
            SaveSettings();
    }

    /// <summary>Save the world and settings, then quit. Every way out of the game goes through here.</summary>
    public void Quit()
    {
        SaveOnQuit();
        GetTree().Quit();
    }

    private void SaveOnQuit()
    {
        AutoSave.Instance?.Save("quit");
        SaveSettings();
    }

    private void RunLaunchCommands(string commands) => Console.Execute(commands, echo: true);

    // ------------------------------------------------------------------ input ownership

    /// <summary>Blocks gameplay input while <paramref name="owner"/> (e.g. a menu) is open.</summary>
    public void BlockGameplayInput(object owner)
    {
        if (_inputBlockers.Count == 0)
        {
            _mouseWantedCaptured = Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Captured;
            Godot.Input.MouseMode = Godot.Input.MouseModeEnum.Visible;
        }
        _inputBlockers.Add(owner);
    }

    public void UnblockGameplayInput(object owner)
    {
        if (!_inputBlockers.Remove(owner) || _inputBlockers.Count > 0) return;
        if (_mouseWantedCaptured) Godot.Input.MouseMode = Godot.Input.MouseModeEnum.Captured;
    }

    public void SetMouseCaptured(bool captured)
    {
        if (GameplayInputBlocked) { _mouseWantedCaptured = captured; return; }
        Godot.Input.MouseMode = captured ? Godot.Input.MouseModeEnum.Captured : Godot.Input.MouseModeEnum.Visible;
    }

    // ------------------------------------------------------------------ settings & scripts

    public void SaveSettings()
    {
        var lines = new List<string> { "// Auto-generated player settings. Edit in game with the console." };
        lines.AddRange(Console.GetArchiveLines());
        lines.AddRange(KeyBinds.GetArchiveLines());
        using var file = FileAccess.Open(SettingsPath, FileAccess.ModeFlags.Write);
        if (file == null) { Log.Error($"Could not write {SettingsPath}: {FileAccess.GetOpenError()}"); return; }
        file.StoreString(string.Join("\n", lines) + "\n");
    }

    /// <summary>Resolves "name.cfg" to user://name.cfg, then res://debug/name.cfg.</summary>
    private static string? ReadScript(string path)
    {
        var candidates = path.Contains("://")
            ? new[] { path }
            : new[] { "user://" + path, "res://debug/" + path };
        foreach (var p in candidates)
        {
            if (!FileAccess.FileExists(p)) continue;
            using var f = FileAccess.Open(p, FileAccess.ModeFlags.Read);
            if (f != null) return f.GetAsText();
        }
        return null;
    }

    private static void OnLogMessage(LogLevel level, string message)
    {
        switch (level)
        {
            case LogLevel.Error: GD.PushError(message); break;
            case LogLevel.Warning: GD.PushWarning(message); break;
            default: if (!ConsoleToStdout.Value) GD.Print(message); break;
        }
        var consoleLevel = level switch
        {
            LogLevel.Error => ConsoleLevel.Error,
            LogLevel.Warning => ConsoleLevel.Warning,
            LogLevel.Debug => ConsoleLevel.Muted,
            _ => ConsoleLevel.Info,
        };
        DevConsole.Instance.Write(message, consoleLevel);
    }
}
