using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beaver.Sim;

/// <summary>
/// A kind of vehicle, loaded from data/vehicles.json. Bought as a "tool" upgrade (<see cref="UpgradeId"/>);
/// owning it puts one at its parking spot. Driving feel lives in cvars on the display side; this holds
/// what the game rules need (where it parks, the winch).
/// </summary>
public sealed class VehicleDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The shop item that gives you one (kind "tool").</summary>
    public string UpgradeId { get; set; } = "";
    /// <summary>Parking spot relative to the log yard (m) and heading (degrees, 0 = nose toward -Z).</summary>
    public float ParkX { get; set; }
    public float ParkZ { get; set; }
    public float ParkYaw { get; set; }
    /// <summary>Longest the winch cable pays out (m) at base level (upgrade stat "winch_length" multiplies).</summary>
    public float WinchLength { get; set; } = 14f;
    /// <summary>Winch pull (N) at base level; upgrade stat "winch_pull" multiplies.</summary>
    public float WinchPull { get; set; } = 40000f;
    /// <summary>Reel speed (m/s).</summary>
    public float WinchSpeed { get; set; } = 1.6f;
}

/// <summary>A log on a vehicle's winch: which piece, and where the choker sits on it (piece-local, m).</summary>
public sealed class VehicleHook
{
    public int TreeId { get; set; }
    public int PieceStart { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

/// <summary>A vehicle in the world. Its pose is reported by whoever simulates its physics (the driver's machine, or the host).</summary>
public sealed class Vehicle
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    /// <summary>Orientation quaternion.</summary>
    public float Qx { get; set; }
    public float Qy { get; set; }
    public float Qz { get; set; }
    public float Qw { get; set; } = 1f;
    /// <summary>Player id at the wheel, or null. Not saved: nobody is driving when a game loads.</summary>
    [JsonIgnore] public int? Driver { get; set; }
    public List<VehicleHook> Hooks { get; set; } = new();
}

public static class VehicleDb
{
    private static readonly Dictionary<string, VehicleDef> ById = new(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<VehicleDef> All => ById.Values;
    public static VehicleDef? Get(string id) => ById.TryGetValue(id, out var d) ? d : null;
    public static void Clear() => ById.Clear();

    private sealed class File { public List<VehicleDef> Vehicles { get; set; } = new(); }

    /// <summary>Loads { "vehicles": [ ... ] }. Returns the count.</summary>
    public static int LoadJson(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new File();
        foreach (var v in file.Vehicles) ById[v.Id] = v;
        return file.Vehicles.Count;
    }

    public static Vehicle? Find(GameState state, int id) => state.Vehicles.Find(v => v.Id == id);

    /// <summary>The vehicle this player is driving, or null.</summary>
    public static Vehicle? DrivenBy(GameState state, int playerId) => state.Vehicles.Find(v => v.Driver == playerId);

    /// <summary>How many logs a vehicle's winch can hold at once: the "chokers" stat (its upgrade's values are counts, level 0 = 2).</summary>
    public static int Chokers(GameState state, Vehicle v) => Math.Max(1, (int)Math.Round(UpgradeDb.Stat(state, "chokers")));

    public static float WinchLength(GameState state, Vehicle v) =>
        (Get(v.Kind)?.WinchLength ?? 10f) * (float)UpgradeDb.Stat(state, "winch_length");

    public static float WinchPull(GameState state, Vehicle v) =>
        (Get(v.Kind)?.WinchPull ?? 30000f) * (float)UpgradeDb.Stat(state, "winch_pull");

    /// <summary>True if any vehicle has this log on its winch.</summary>
    public static Vehicle? HookedTo(GameState state, int treeId, int pieceStart) =>
        state.Vehicles.Find(v => v.Hooks.Any(h => h.TreeId == treeId && h.PieceStart == pieceStart));

    /// <summary>Yaw (radians) → quaternion about +Y.</summary>
    public static (float X, float Y, float Z, float W) YawQuat(float yaw) => (0f, MathF.Sin(yaw * 0.5f), 0f, MathF.Cos(yaw * 0.5f));
}

/// <summary>
/// Keeps vehicles in step with ownership (buying the skidder parks one at the camp) and drops winch
/// hooks on logs that are gone (sold, or bucked into new pieces).
/// </summary>
public sealed class VehicleSystem : ISimSystem
{
    public string Name => "Vehicles";

    public void Tick(SimContext ctx, double dt)
    {
        EnsureOwned(ctx);
        foreach (var v in ctx.State.Vehicles)
        {
            if (v.Hooks.Count == 0) continue;
            int removed = v.Hooks.RemoveAll(h => !PieceExists(ctx.State, h.TreeId, h.PieceStart));
            if (removed > 0) ctx.Emit(new VehicleHooksChanged(v.Id));
        }
    }

    public static bool PieceExists(GameState state, int treeId, int pieceStart) =>
        state.Trees.Find(t => t.Id == treeId)?.Pieces.Any(p => p.Start == pieceStart && !p.IsStump) == true;

    /// <summary>One vehicle per owned vehicle kind, parked at its spot.</summary>
    public static void EnsureOwned(SimContext ctx)
    {
        foreach (var def in VehicleDb.All)
        {
            if (string.IsNullOrEmpty(def.UpgradeId) || !UpgradeDb.Owns(ctx.State, def.UpgradeId)) continue;
            if (ctx.State.Vehicles.Any(v => string.Equals(v.Kind, def.Id, StringComparison.OrdinalIgnoreCase))) continue;
            Spawn(ctx, def, ParkPosition(ctx, def), def.ParkYaw * MathF.PI / 180f);
        }
    }

    public static (float X, float Y, float Z) ParkPosition(SimContext ctx, VehicleDef def)
    {
        var p = ctx.World.Params;
        float x = p.YardX + def.ParkX, z = p.YardZ + def.ParkZ;
        return (x, ctx.World.Height(x, z) + 1.2f, z);
    }

    public static Vehicle Spawn(SimContext ctx, VehicleDef def, (float X, float Y, float Z) at, float yaw)
    {
        var (qx, qy, qz, qw) = VehicleDb.YawQuat(yaw);
        var v = new Vehicle { Id = ctx.State.NextVehicleId++, Kind = def.Id, X = at.X, Y = at.Y, Z = at.Z, Qx = qx, Qy = qy, Qz = qz, Qw = qw };
        ctx.State.Vehicles.Add(v);
        ctx.Emit(new VehicleSpawned(v.Id, def.Id));
        return v;
    }
}

// ---------------------------------------------------------------- events

public sealed record VehicleSpawned(int VehicleId, string Kind) : SimEvent;
public sealed record VehicleRemoved(int VehicleId) : SimEvent;
public sealed record VehicleEntered(int VehicleId, int PlayerId) : SimEvent;
public sealed record VehicleExited(int VehicleId, int PlayerId) : SimEvent;
public sealed record VehicleRefused(int VehicleId, string Reason, int PlayerId) : SimEvent;
public sealed record VehicleHooksChanged(int VehicleId) : SimEvent;

// ---------------------------------------------------------------- commands

/// <summary>Take the wheel. Refused if someone else is driving it or you're already in another vehicle.</summary>
public sealed record EnterVehicleCommand(int VehicleId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        if (v == null) { ctx.Emit(new VehicleRefused(VehicleId, "no such vehicle", ctx.PlayerId)); return; }
        if (v.Driver == ctx.PlayerId) return;
        if (v.Driver != null) { ctx.Emit(new VehicleRefused(VehicleId, "someone else is driving", ctx.PlayerId)); return; }
        if (VehicleDb.DrivenBy(ctx.State, ctx.PlayerId) != null) { ctx.Emit(new VehicleRefused(VehicleId, "already driving", ctx.PlayerId)); return; }
        v.Driver = ctx.PlayerId;
        ctx.Emit(new VehicleEntered(v.Id, ctx.PlayerId));
    }
}

public sealed record ExitVehicleCommand(int VehicleId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        if (v == null || v.Driver != ctx.PlayerId) return;
        v.Driver = null;
        ctx.Emit(new VehicleExited(v.Id, ctx.PlayerId));
    }
}

/// <summary>Where the vehicle is now, sent by the machine simulating it (co-op: the driver's).</summary>
public sealed record SetVehiclePoseCommand(int VehicleId, float X, float Y, float Z, float Qx, float Qy, float Qz, float Qw) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        if (v == null) return;
        (v.X, v.Y, v.Z, v.Qx, v.Qy, v.Qz, v.Qw) = (X, Y, Z, Qx, Qy, Qz, Qw);
    }
}

/// <summary>Put a log on the winch (a choker at piece-local X/Y/Z). Refused if every choker is in use or the log is taken.</summary>
public sealed record HookLogCommand(int VehicleId, int TreeId, int PieceStart, float X, float Y, float Z) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        if (v == null) return;
        if (!VehicleSystem.PieceExists(ctx.State, TreeId, PieceStart)) { ctx.Emit(new VehicleRefused(VehicleId, "no such log", ctx.PlayerId)); return; }
        if (VehicleDb.HookedTo(ctx.State, TreeId, PieceStart) != null) { ctx.Emit(new VehicleRefused(VehicleId, "already on a winch", ctx.PlayerId)); return; }
        var piece = ctx.State.Trees.Find(t => t.Id == TreeId)!.Pieces.Find(p => p.Start == PieceStart)!;
        if (piece.HauledBy != 0) { ctx.Emit(new VehicleRefused(VehicleId, "a woodcutter is hauling it", ctx.PlayerId)); return; }
        int max = VehicleDb.Chokers(ctx.State, v);
        if (v.Hooks.Count >= max) { ctx.Emit(new VehicleRefused(VehicleId, $"all {max} chokers are in use", ctx.PlayerId)); return; }
        v.Hooks.Add(new VehicleHook { TreeId = TreeId, PieceStart = PieceStart, X = X, Y = Y, Z = Z });
        ctx.Emit(new VehicleHooksChanged(v.Id));
    }
}

/// <summary>Take a log off the winch, or every log when <see cref="TreeId"/> is -1.</summary>
public sealed record UnhookLogCommand(int VehicleId, int TreeId = -1, int PieceStart = -1) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        if (v == null) return;
        int n = TreeId < 0 ? v.Hooks.RemoveAll(_ => true) : v.Hooks.RemoveAll(h => h.TreeId == TreeId && h.PieceStart == PieceStart);
        if (n > 0) ctx.Emit(new VehicleHooksChanged(v.Id));
    }
}

/// <summary>Debug: put a vehicle of a kind at a spot (owned or not).</summary>
public sealed record SpawnVehicleCommand(string Kind, float X, float Y, float Z, float Yaw) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var def = VehicleDb.Get(Kind);
        if (def == null) { ctx.Emit(new VehicleRefused(-1, $"unknown vehicle '{Kind}'", ctx.PlayerId)); return; }
        VehicleSystem.Spawn(ctx, def, (X, Y, Z), Yaw);
    }
}

/// <summary>Debug: remove a vehicle.</summary>
public sealed record RemoveVehicleCommand(int VehicleId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        if (ctx.State.Vehicles.RemoveAll(v => v.Id == VehicleId) > 0) ctx.Emit(new VehicleRemoved(VehicleId));
    }
}

/// <summary>Send a vehicle back to its parking spot (stuck, flipped, lost). Logs come off the winch.</summary>
public sealed record ParkVehicleCommand(int VehicleId) : ISimCommand
{
    public void Execute(SimContext ctx)
    {
        var v = VehicleDb.Find(ctx.State, VehicleId);
        var def = v == null ? null : VehicleDb.Get(v.Kind);
        if (v == null || def == null) return;
        var (x, y, z) = VehicleSystem.ParkPosition(ctx, def);
        var (qx, qy, qz, qw) = VehicleDb.YawQuat(def.ParkYaw * MathF.PI / 180f);
        (v.X, v.Y, v.Z, v.Qx, v.Qy, v.Qz, v.Qw) = (x, y, z, qx, qy, qz, qw);
        if (v.Hooks.Count > 0) { v.Hooks.Clear(); ctx.Emit(new VehicleHooksChanged(v.Id)); }
        ctx.Emit(new VehicleParked(v.Id));
    }
}

public sealed record VehicleParked(int VehicleId) : SimEvent;
