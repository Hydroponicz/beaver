using System;
using System.Linq;
using System.Text;
using Beaver.Core;
using Beaver.Debugging;
using Beaver.Sim;

namespace Beaver;

/// <summary>Console commands for the simulation, economy and saves.</summary>
public static class GameCommands
{
    private static Simulation Sim => Game.Instance.Sim;

    [ConCommand("give", "Give money or a resource (negative removes): give <money|wood|...> [amount]. Supports 1.5k, 2M, 1e9.")]
    private static void Give(string resource, double amount = 1)
    {
        Sim.Submit(new GiveCommand(resource.ToLowerInvariant(), amount, "console"));
        Sim.ApplyPendingCommands();
    }

    [ConCommand("setres", "Set money or a resource to an exact amount")]
    private static void SetResource(string resource, double amount)
    {
        Sim.Submit(new SetResourceCommand(resource.ToLowerInvariant(), amount));
        Sim.ApplyPendingCommands();
    }

    [ConCommand("wallet", "Show money and all resources")]
    private static string Wallet()
    {
        var s = Sim.State;
        var sb = new StringBuilder($"Money: ${NumberFormat.Format(s.Money)}  (lifetime ${NumberFormat.Format(s.LifetimeEarnings)})");
        foreach (var (id, amount) in s.Resources.OrderBy(r => r.Key))
            sb.Append($"\n  {id,-12} {NumberFormat.Format(amount)}");
        return sb.ToString();
    }

    [ConCommand("sim.info", "Simulation status")]
    private static string Info() =>
        $"tick {Sim.State.Tick}  rate {Sim.TickRate}/s  paused {Sim.Paused}  systems: " +
        (Sim.Systems.Count == 0 ? "none" : string.Join(", ", Sim.Systems.Select(s => s.Name)));

    [ConCommand("sim.pause", "Pause/resume the simulation (commands still apply)")]
    private static string Pause(bool paused)
    {
        Sim.Paused = paused;
        return $"sim paused = {paused}";
    }

    [ConCommand("sim.step", "Run N simulation ticks immediately (use while paused)")]
    private static string Step(int ticks = 1)
    {
        for (int i = 0; i < Math.Clamp(ticks, 1, 100000); i++) Sim.Step(1.0 / Sim.TickRate);
        return $"Stepped {ticks} tick(s). Now at tick {Sim.State.Tick}.";
    }

    [ConCommand("save", "Save the game: save [slot]")]
    private static string Save(string slot = "quick")
    {
        Game.Instance.RaiseBeforeSave();
        string path = Game.Instance.Saves.Save(slot, Sim.State, Game.Instance.Version);
        return $"Saved slot '{slot}' → {path}";
    }

    [ConCommand("load", "Load a saved game: load [slot]")]
    private static string Load(string slot = "quick")
    {
        var file = Game.Instance.Saves.Load(slot);
        Sim.LoadState(file.State);
        return $"Loaded slot '{slot}' (saved {file.SavedAtUtc:u}, version {file.GameVersion}).";
    }

    [ConCommand("saves", "List save slots")]
    private static string Saves()
    {
        var list = Game.Instance.Saves.List();
        if (list.Count == 0) return $"No saves in {Game.Instance.Saves.Directory}";
        return string.Join("\n", list.Select(s => $"  {s.Slot,-16} {s.SavedAtUtc:u}  v{s.GameVersion}  {s.SizeBytes / 1024.0:0.0}KB"))
               + $"\nFolder: {Game.Instance.Saves.Directory}";
    }

    [ConCommand("save.delete", "Delete a save slot")]
    private static string DeleteSave(string slot) =>
        Game.Instance.Saves.Delete(slot) ? $"Deleted '{slot}'." : $"No save '{slot}'.";

    [ConCommand("newgame", "Start a fresh world (does not touch save files): newgame [seed] [size m]. No seed = random")]
    private static string NewGame(int seed = 0, float size = 0)
    {
        Sim.LoadState(new GameState { WorldSeed = seed, WorldSize = size });
        var world = Sim.World; // picks a random seed if 0 and generates
        return $"Started a fresh world: seed {world.Seed}, {world.Size:0} m.";
    }

    [ConCommand("world.info", "Seed, size and height range of the generated map, and the ground under you")]
    private static string WorldInfo()
    {
        var w = Sim.World;
        var p = Beaver.Player.PlayerController.Local?.GlobalPosition ?? Godot.Vector3.Zero;
        return $"Seed {w.Seed}, {w.Size:0} × {w.Size:0} m, cell {w.Cell} m, heights {w.MinHeight:0}..{w.MaxHeight:0} m\n" +
               $"You: {p.X:0}, {p.Y:0.0}, {p.Z:0}  ground {w.Height(p.X, p.Z):0.0} m, slope {w.Slope(p.X, p.Z):0}°, " +
               $"{w.DistanceToYard(p.X, p.Z):0} m from the yard, forest density {w.Forest.Density(p.X, p.Z) * 1000:0.0}/1000 m²";
    }

    [ConCommand("world.stats", "How steep and how high the map is (share of ground per slope band)")]
    private static string WorldStats()
    {
        var w = Sim.World;
        int[] bands = new int[5]; // <15, 15-25, 25-35, 35-45, 45+
        int n = 0;
        for (float z = w.Origin; z <= -w.Origin; z += 8f)
        for (float x = w.Origin; x <= -w.Origin; x += 8f)
        {
            float s = w.Slope(x, z);
            bands[s < 15 ? 0 : s < 25 ? 1 : s < 35 ? 2 : s < 45 ? 3 : 4]++;
            n++;
        }
        string Pct(int i) => $"{100f * bands[i] / n:0}%";
        return $"Slopes: <15° {Pct(0)}, 15-25° {Pct(1)}, 25-35° {Pct(2)}, 35-45° {Pct(3)}, 45°+ {Pct(4)} (walkable up to {Godot.Mathf.RoundToInt(46)}°)\n" +
               $"Heights {w.MinHeight:0}..{w.MaxHeight:0} m";
    }

    [ConCommand("world.tp", "Teleport onto the ground: world.tp <x> <z>")]
    private static string WorldTp(float x, float z)
    {
        var player = Beaver.Player.PlayerController.Local;
        if (player == null) return "No player.";
        player.GlobalPosition = new Godot.Vector3(x, Sim.World.Height(x, z) + 0.2f, z);
        player.Velocity = Godot.Vector3.Zero;
        return $"Teleported to {x:0}, {z:0} (ground {Sim.World.Height(x, z):0.0} m).";
    }
}
