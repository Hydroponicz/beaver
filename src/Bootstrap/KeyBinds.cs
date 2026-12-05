using System.Collections.Generic;
using System.Linq;
using Beaver.Debugging;
using Godot;

namespace Beaver;

/// <summary>
/// Developer key binds: run any console command from a key, e.g. bind F5 "give money 1M".
/// Saved with player settings. Not for gameplay controls (those use the Input Map).
/// </summary>
public partial class KeyBinds : Node
{
    private static readonly Dictionary<Key, string> Binds = new();

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (Binds.Count == 0 || !Game.Instance.ConsoleEnabled) return;
        if (Binds.TryGetValue(Beaver.Input.InputPrompts.ToLayoutKey(key), out var command))
        {
            DevConsole.Instance.Execute(command, echo: true);
            GetViewport().SetInputAsHandled();
        }
    }

    public static IEnumerable<string> GetArchiveLines() =>
        Binds.Select(b => $"bind {OS.GetKeycodeString(b.Key)} {ArgParser.Quote(b.Value)}");

    private static Key ParseKey(string name)
    {
        var key = OS.FindKeycodeFromString(name);
        if (key == Key.None) throw new ConsoleUsageException($"Unknown key '{name}'. Examples: F5, K, Kp1, Home.");
        return key;
    }

    [ConCommand("bind", "Bind a key to commands: bind <key> \"<commands>\"")]
    private static string? Bind(string key, string command = "")
    {
        var k = ParseKey(key);
        if (command.Length == 0)
            return Binds.TryGetValue(k, out var existing) ? $"{key} = {existing}" : $"{key} is not bound.";
        Binds[k] = command;
        return null;
    }

    [ConCommand("unbind", "Remove a key bind")]
    private static string? Unbind(string key) => Binds.Remove(ParseKey(key)) ? null : $"{key} is not bound.";

    [ConCommand("binds", "List key binds")]
    private static string ListBinds() =>
        Binds.Count == 0 ? "No binds. Example: bind F5 \"give money 1M\""
            : string.Join("\n", Binds.Select(b => $"  {OS.GetKeycodeString(b.Key),-8} {b.Value}"));
}
