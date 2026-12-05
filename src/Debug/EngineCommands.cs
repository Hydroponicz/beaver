using System;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Godot;

namespace Beaver;

/// <summary>Engine-level console commands (time, window, performance, scenes).</summary>
public static class EngineCommands
{
    public enum WindowModeArg { Windowed, Fullscreen, Borderless }

    [ConCommand("quit", "Quit the game")]
    private static void Quit()
    {
        Game.Instance.SaveSettings();
        Game.Instance.GetTree().Quit();
    }

    [ConCommand("timescale", "Game speed multiplier (1 = normal). Slow-mo is great for tuning juice.")]
    private static string TimeScale(double scale = -1)
    {
        if (scale >= 0) Engine.TimeScale = Math.Clamp(scale, 0.0, 100.0);
        return $"timescale = {Engine.TimeScale}";
    }

    [ConCommand("fps_max", "Frame rate cap (0 = unlimited)")]
    private static string FpsMax(int fps = -1)
    {
        if (fps >= 0) Engine.MaxFps = fps;
        return $"fps_max = {Engine.MaxFps}";
    }

    [ConCommand("vsync", "Toggle vertical sync")]
    private static string VSync(bool on)
    {
        DisplayServer.WindowSetVsyncMode(on ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        return $"vsync = {(on ? 1 : 0)}";
    }

    [ConCommand("window", "Window mode: windowed | fullscreen | borderless")]
    private static void Window(WindowModeArg mode)
    {
        DisplayServer.WindowSetMode(mode switch
        {
            WindowModeArg.Fullscreen => DisplayServer.WindowMode.ExclusiveFullscreen,
            WindowModeArg.Borderless => DisplayServer.WindowMode.Fullscreen,
            _ => DisplayServer.WindowMode.Windowed,
        });
    }

    [ConCommand("scene.reload", "Reload the current scene")]
    private static void ReloadScene() => Game.Instance.GetTree().ReloadCurrentScene();

    [ConCommand("perf", "Print performance stats and profiler scopes")]
    private static string Perf()
    {
        var sb = new StringBuilder();
        sb.Append($"FPS {Engine.GetFramesPerSecond()}  process {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.00}ms  " +
                  $"physics {Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.00}ms\n");
        sb.Append($"Draw calls {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame)}  " +
                  $"objects {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame)}  " +
                  $"primitives {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame)}\n");
        sb.Append($"Nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)}  " +
                  $"static mem {Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1048576.0:0.0}MB  " +
                  $"managed mem {GC.GetTotalMemory(false) / 1048576.0:0.0}MB\n");
        foreach (var e in Profiler.Entries.OrderByDescending(e => e.AvgMs))
            sb.Append($"  {e.Name,-24} avg {e.AvgMs:0.000}ms  peak {e.PeakMs:0.000}ms  calls {e.CallsLastFrame}\n");
        return sb.ToString().TrimEnd();
    }

    [ConCommand("gc", "Force a garbage collection (debug memory spikes)")]
    private static string Gc()
    {
        long before = GC.GetTotalMemory(false);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return $"Managed memory {before / 1048576.0:0.0}MB → {GC.GetTotalMemory(true) / 1048576.0:0.0}MB";
    }

    [ConCommand("log.level", "Minimum log level shown: debug | info | warning | error")]
    private static string LogLevelCmd(LogLevel level)
    {
        Log.MinLevel = level;
        return $"log.level = {level}";
    }

    [ConCommand("settings.save", "Write player settings and binds to disk now")]
    private static string SaveSettings()
    {
        Game.Instance.SaveSettings();
        return $"Saved {Game.SettingsPath}";
    }

    [ConCommand("screenshot", "Save a screenshot to user://screenshots (or a given file name)")]
    private static string Screenshot(string name = "")
    {
        DirAccess.MakeDirRecursiveAbsolute("user://screenshots");
        if (name.Length == 0) name = $"shot_{DateTime.Now:yyyyMMdd_HHmmss}";
        if (!name.EndsWith(".png")) name += ".png";
        string path = "user://screenshots/" + name;
        var image = Game.Instance.GetViewport().GetTexture().GetImage();
        var err = image.SavePng(path);
        return err == Error.Ok ? $"Saved {ProjectSettings.GlobalizePath(path)}" : $"Screenshot failed: {err}";
    }

    [ConCommand("delay", "Run commands after a delay in real seconds: delay <seconds> \"<commands>\"")]
    private static void Delay(float seconds, string commands)
    {
        var timer = Game.Instance.GetTree().CreateTimer(Math.Max(0, seconds), processAlways: true, processInPhysics: false, ignoreTimeScale: true);
        timer.Timeout += () => DevConsole.Instance.Execute(commands, echo: true);
    }

    [ConCommand("version", "Show game and engine version")]
    private static string Version() =>
        $"Beaver {Game.Instance.Version} | Godot {Engine.GetVersionInfo()["string"]} | .NET {System.Environment.Version} | {(OS.IsDebugBuild() ? "debug" : "release")}";
}
