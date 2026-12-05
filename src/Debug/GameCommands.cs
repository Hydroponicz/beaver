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

    [ConCommand("newgame", "Reset the world to a fresh state (does not touch save files)")]
    private static string NewGame()
    {
        Sim.LoadState(new GameState());
        return "Started a fresh world.";
    }
}
