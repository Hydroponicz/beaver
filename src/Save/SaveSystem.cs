using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beaver.Sim;

namespace Beaver.Save;

public sealed class SaveFile
{
    public int FormatVersion { get; set; } = SaveSystem.CurrentFormatVersion;
    public string GameVersion { get; set; } = "";
    public DateTime SavedAtUtc { get; set; }
    public GameState State { get; set; } = new();
}

public sealed record SaveInfo(string Slot, DateTime SavedAtUtc, string GameVersion, long SizeBytes);

/// <summary>
/// JSON save files with atomic writes (write temp → replace) and a .bak of the previous save,
/// so a crash mid-save can never destroy the player's progress.
/// Engine-agnostic: the Godot layer passes the absolute save directory.
/// </summary>
public sealed partial class SaveSystem
{
    public const int CurrentFormatVersion = 1;
    private const string Extension = ".json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex SlotRegex();

    public string Directory { get; }

    public SaveSystem(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public static bool IsValidSlot(string slot) => SlotRegex().IsMatch(slot);

    private string PathFor(string slot)
    {
        if (!IsValidSlot(slot))
            throw new ArgumentException($"Invalid save slot '{slot}'. Use letters, digits, '-' or '_' (max 32).");
        return Path.Combine(Directory, slot + Extension);
    }

    public string Save(string slot, GameState state, string gameVersion)
    {
        string path = PathFor(slot);
        var file = new SaveFile { GameVersion = gameVersion, SavedAtUtc = DateTime.UtcNow, State = state };
        string json = JsonSerializer.Serialize(file, JsonOptions);

        string temp = path + ".tmp";
        File.WriteAllText(temp, json);
        if (File.Exists(path))
            File.Replace(temp, path, path + ".bak");
        else
            File.Move(temp, path);
        return path;
    }

    public SaveFile Load(string slot)
    {
        string path = PathFor(slot);
        if (!File.Exists(path)) throw new FileNotFoundException($"No save in slot '{slot}'.", path);
        var file = JsonSerializer.Deserialize<SaveFile>(File.ReadAllText(path), JsonOptions)
                   ?? throw new InvalidDataException($"Save slot '{slot}' is empty or corrupt.");
        if (file.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"Save slot '{slot}' is from a newer version of the game.");
        Migrate(file);
        return file;
    }

    /// <summary>Upgrades old save formats in place. Add a step here whenever the format changes.</summary>
    private static void Migrate(SaveFile file)
    {
        // Example for the future:
        // if (file.FormatVersion == 1) { ...; file.FormatVersion = 2; }
        file.State.Resources ??= new Dictionary<string, double>();
        file.State.Players ??= new Dictionary<int, PlayerPose>();
        file.State.Upgrades ??= new Dictionary<string, int>();
        file.State.Stats ??= new Dictionary<string, double>();
        file.State.Challenges ??= new Dictionary<string, ChallengeProgress>();
        file.State.Orders ??= new List<Order>();
        file.State.Skills ??= new HashSet<string>();
        file.State.Workers ??= new List<Worker>();
        file.State.Vehicles ??= new List<Vehicle>();
        foreach (var v in file.State.Vehicles) v.Hooks ??= new List<VehicleHook>();
        if (file.State.Day < 1) file.State.Day = 1;
        file.FormatVersion = CurrentFormatVersion;
    }

    public bool Exists(string slot) => IsValidSlot(slot) && File.Exists(PathFor(slot));

    public bool Delete(string slot)
    {
        if (!Exists(slot)) return false;
        File.Delete(PathFor(slot));
        return true;
    }

    public IReadOnlyList<SaveInfo> List()
    {
        var result = new List<SaveInfo>();
        foreach (var path in System.IO.Directory.GetFiles(Directory, "*" + Extension))
        {
            string slot = Path.GetFileNameWithoutExtension(path);
            try
            {
                using var stream = File.OpenRead(path);
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                result.Add(new SaveInfo(
                    slot,
                    root.TryGetProperty("SavedAtUtc", out var t) ? t.GetDateTime() : DateTime.MinValue,
                    root.TryGetProperty("GameVersion", out var v) ? v.GetString() ?? "" : "",
                    new FileInfo(path).Length));
            }
            catch (Exception)
            {
                result.Add(new SaveInfo(slot + " (corrupt)", DateTime.MinValue, "", new FileInfo(path).Length));
            }
        }
        return result.OrderByDescending(s => s.SavedAtUtc).ToList();
    }
}
