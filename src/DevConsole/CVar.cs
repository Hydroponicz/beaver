using System;
using System.Collections.Generic;
using System.Globalization;

namespace Beaver.Debugging;

[Flags]
public enum CVarFlags
{
    None = 0,
    /// <summary>Saved to user://settings.cfg and restored on startup (player settings).</summary>
    Archive = 1,
    /// <summary>Visible but cannot be changed from the console.</summary>
    ReadOnly = 2,
    /// <summary>Gameplay-affecting tweak. Will be host-only / disabled in co-op later.</summary>
    Cheat = 4,
}

public interface ICVar
{
    string Name { get; }
    string Help { get; }
    CVarFlags Flags { get; }
    Type ValueType { get; }
    string ValueString { get; }
    string DefaultString { get; }
    bool IsDefault { get; }
    bool TrySetFromString(string text, out string? error);
    void Reset();
    event Action? Changed;
}

/// <summary>
/// A console variable: a named, typed, live-tunable value. Declare as a static field next to
/// the code that uses it:
/// <code>static readonly CVar&lt;float&gt; HitStop = new("chop.hitstop", 0.06f, "Freeze time on hit (s)");</code>
/// Supported types: bool, int, long, float, double, string, enums.
/// </summary>
public sealed class CVar<T> : ICVar where T : notnull
{
    private T _value;
    private readonly T _default;
    private Func<T, T>? _clamp;

    public string Name { get; }
    public string Help { get; }
    public CVarFlags Flags { get; }
    public Type ValueType => typeof(T);
    public event Action? Changed;

    public CVar(string name, T defaultValue, string help = "", CVarFlags flags = CVarFlags.None)
    {
        Name = name;
        Help = help;
        Flags = flags;
        _value = _default = defaultValue;
        CVarRegistry.Register(this);
    }

    /// <summary>Clamps all future values to [min, max]. Fluent.</summary>
    public CVar<T> WithRange(T min, T max)
    {
        var cmp = Comparer<T>.Default;
        _clamp = v => cmp.Compare(v, min) < 0 ? min : cmp.Compare(v, max) > 0 ? max : v;
        _value = _clamp(_value);
        return this;
    }

    public T Value
    {
        get => _value;
        set
        {
            T v = _clamp != null ? _clamp(value) : value;
            if (EqualityComparer<T>.Default.Equals(v, _value)) return;
            _value = v;
            Changed?.Invoke();
        }
    }

    public T Default => _default;
    public bool IsDefault => EqualityComparer<T>.Default.Equals(_value, _default);
    public string ValueString => ArgParser.ToDisplayString(_value);
    public string DefaultString => ArgParser.ToDisplayString(_default);

    public bool TrySetFromString(string text, out string? error)
    {
        if ((Flags & CVarFlags.ReadOnly) != 0) { error = $"{Name} is read-only."; return false; }
        if (!ArgParser.TryConvert(text, typeof(T), out object? parsed, out error)) return false;
        Value = (T)parsed!;
        return true;
    }

    public void Reset() => Value = _default;

    public static implicit operator T(CVar<T> cvar) => cvar._value;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Name} = {ValueString}");
}

/// <summary>Global registry of every console variable.</summary>
public static class CVarRegistry
{
    private static readonly Dictionary<string, ICVar> ByName = new(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<ICVar> All => ByName.Values;

    public static void Register(ICVar cvar)
    {
        if (ByName.ContainsKey(cvar.Name))
            throw new InvalidOperationException($"Duplicate console variable '{cvar.Name}'.");
        ByName[cvar.Name] = cvar;
    }

    public static bool TryGet(string name, out ICVar cvar) => ByName.TryGetValue(name, out cvar!);
}
