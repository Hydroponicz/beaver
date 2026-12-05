using System;

namespace Beaver.Core;

public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>
/// Engine-agnostic logger. The Godot layer attaches sinks (editor output, dev console).
/// Pure C#: no Godot references allowed in src/Core.
/// </summary>
public static class Log
{
    public static LogLevel MinLevel { get; set; } = LogLevel.Info;

    /// <summary>Raised for every message at or above <see cref="MinLevel"/>.</summary>
    public static event Action<LogLevel, string>? Message;

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warn(string message) => Write(LogLevel.Warning, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    public static void Write(LogLevel level, string message)
    {
        if (level < MinLevel) return;
        Message?.Invoke(level, message);
    }
}
