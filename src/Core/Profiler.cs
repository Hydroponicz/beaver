using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Beaver.Core;

/// <summary>
/// Lightweight allocation-free scope profiler. Usage:
/// <code>using (Profiler.Measure("Sim.Tick")) { ... }</code>
/// Call <see cref="EndFrame"/> once per rendered frame. Results show in the debug overlay.
/// </summary>
public static class Profiler
{
    public sealed class Entry
    {
        public string Name { get; }
        /// <summary>Total milliseconds spent in this scope during the last frame.</summary>
        public double LastMs { get; internal set; }
        /// <summary>Smoothed average milliseconds per frame.</summary>
        public double AvgMs { get; internal set; }
        /// <summary>Peak milliseconds in the current ~2 second window.</summary>
        public double PeakMs { get; internal set; }
        public int CallsLastFrame { get; internal set; }
        internal long AccumTicks;
        internal int Calls;
        internal Entry(string name) { Name = name; }
    }

    public readonly struct Scope : IDisposable
    {
        private readonly Entry? _entry;
        private readonly long _start;
        internal Scope(Entry? entry) { _entry = entry; _start = entry != null ? Stopwatch.GetTimestamp() : 0; }
        public void Dispose()
        {
            if (_entry == null) return;
            _entry.AccumTicks += Stopwatch.GetTimestamp() - _start;
            _entry.Calls++;
        }
    }

    private static readonly Dictionary<string, Entry> EntriesByName = new();
    private static readonly List<Entry> EntryList = new();
    private static int _frame;
    private const int PeakWindowFrames = 120;

    public static bool Enabled { get; set; } = true;
    public static IReadOnlyList<Entry> Entries => EntryList;

    /// <summary>
    /// Sum of all top-level scopes' smoothed averages (ms/frame). Nested scopes use a '/'
    /// in their name (e.g. "Sim.Advance/Wages") and are excluded to avoid double counting.
    /// </summary>
    public static double TotalTopLevelAvgMs
    {
        get
        {
            double total = 0;
            foreach (var e in EntryList) if (!e.Name.Contains('/')) total += e.AvgMs;
            return total;
        }
    }

    /// <summary>Use "Parent/Child" names for scopes nested inside another measured scope.</summary>
    public static Scope Measure(string name)
    {
        if (!Enabled) return default;
        if (!EntriesByName.TryGetValue(name, out var entry))
        {
            entry = new Entry(name);
            EntriesByName[name] = entry;
            EntryList.Add(entry);
        }
        return new Scope(entry);
    }

    public static void EndFrame()
    {
        _frame++;
        bool resetPeak = _frame % PeakWindowFrames == 0;
        double tickToMs = 1000.0 / Stopwatch.Frequency;
        foreach (var e in EntryList)
        {
            e.LastMs = e.AccumTicks * tickToMs;
            e.CallsLastFrame = e.Calls;
            e.AvgMs = e.AvgMs * 0.95 + e.LastMs * 0.05;
            e.PeakMs = resetPeak ? e.LastMs : Math.Max(e.PeakMs, e.LastMs);
            e.AccumTicks = 0;
            e.Calls = 0;
        }
    }

    public static void Reset()
    {
        EntriesByName.Clear();
        EntryList.Clear();
    }
}
