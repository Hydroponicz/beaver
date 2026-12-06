using System;
using Beaver.Debugging;

namespace Beaver.Sim;

/// <summary>A new in-game day started (wages are paid right after this).</summary>
public sealed record NewDay(int Day) : SimEvent;

/// <summary>
/// The in-game calendar: <see cref="GameState.Day"/> and the seconds into it. Days are what wages are paid by.
/// A day is 30 real minutes. There is no day/night lighting yet; the clock only drives the economy.
/// Planned (producer): 20 minutes of daylight, then 10 minutes of night, within the same 30-minute day.
/// </summary>
public sealed class DayClock : ISimSystem
{
    public static readonly CVar<float> DayLength =
        new CVar<float>("time.day_length", 1800f, "Length of an in-game day in real seconds (wages are paid every day). Later: 20 min daylight + 10 min night").WithRange(10f, 36000f);

    public string Name => "DayClock";
    public static double Length => DayLength.Value;

    /// <summary>How far through today we are (0..1).</summary>
    public static double Fraction(GameState state) => Math.Clamp(state.TimeOfDay / Length, 0, 1);
    public static double SecondsLeft(GameState state) => Math.Max(0, Length - state.TimeOfDay);

    public void Tick(SimContext ctx, double dt) => Advance(ctx, dt);

    public static void Advance(SimContext ctx, double dt)
    {
        var state = ctx.State;
        if (state.Day < 1) state.Day = 1;
        state.TimeOfDay += dt;
        while (state.TimeOfDay >= Length)
        {
            state.TimeOfDay -= Length;
            state.Day++;
            ctx.Emit(new NewDay(state.Day));
            WorkerSystem.PayDay(ctx);
        }
    }
}
