using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Beaver.Core;

namespace Beaver.Debugging;

/// <summary>Tokenizing and type conversion for console input.</summary>
public static class ArgParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Splits a line into statements on ';' (outside quotes) and strips // comments.</summary>
    public static List<string> SplitStatements(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && inQuotes && i + 1 < line.Length) { sb.Append(c).Append(line[++i]); continue; }
            if (c == '"') inQuotes = !inQuotes;
            // "//" starts a comment only at the start or after whitespace, so paths like res://x still work.
            if (!inQuotes && c == '/' && i + 1 < line.Length && line[i + 1] == '/' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) break;
            if (!inQuotes && c == ';')
            {
                if (sb.ToString().Trim().Length > 0) result.Add(sb.ToString().Trim());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        if (sb.ToString().Trim().Length > 0) result.Add(sb.ToString().Trim());
        return result;
    }

    /// <summary>Splits a statement into tokens, honoring "double quotes" and \" escapes.</summary>
    public static List<string> Tokenize(string statement)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false, hasToken = false;
        for (int i = 0; i < statement.Length; i++)
        {
            char c = statement[i];
            if (c == '\\' && inQuotes && i + 1 < statement.Length) { sb.Append(statement[++i]); continue; }
            if (c == '"') { inQuotes = !inQuotes; hasToken = true; continue; }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken) { tokens.Add(sb.ToString()); sb.Clear(); hasToken = false; }
                continue;
            }
            sb.Append(c);
            hasToken = true;
        }
        if (hasToken) tokens.Add(sb.ToString());
        return tokens;
    }

    /// <summary>Quotes a value if it contains whitespace or special characters.</summary>
    public static string Quote(string value)
    {
        bool needs = value.Length == 0;
        foreach (char c in value)
            if (char.IsWhiteSpace(c) || c == '"' || c == ';' || c == '/') { needs = true; break; }
        return needs ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : value;
    }

    public static bool TryConvert(string text, Type type, out object? value, out string? error)
    {
        value = null;
        error = null;
        if (type == typeof(string)) { value = text; return true; }

        if (type == typeof(bool))
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "on": case "yes": value = true; return true;
                case "0": case "false": case "off": case "no": value = false; return true;
            }
            error = $"'{text}' is not a bool (use 1/0, true/false, on/off).";
            return false;
        }

        if (type == typeof(double) || type == typeof(float))
        {
            if (!NumberFormat.TryParse(text, out double d)) { error = $"'{text}' is not a number."; return false; }
            value = type == typeof(float) ? (object)(float)d : d;
            return true;
        }

        if (type == typeof(int) || type == typeof(long))
        {
            if (!NumberFormat.TryParse(text, out double d) || d != Math.Floor(d))
            {
                error = $"'{text}' is not a whole number.";
                return false;
            }
            if (type == typeof(int))
            {
                if (d < int.MinValue || d > int.MaxValue) { error = $"'{text}' is out of range."; return false; }
                value = (int)d;
            }
            else value = (long)d;
            return true;
        }

        if (type.IsEnum)
        {
            foreach (var name in Enum.GetNames(type))
                if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
                {
                    value = Enum.Parse(type, name);
                    return true;
                }
            error = $"'{text}' is not one of: {string.Join(", ", Enum.GetNames(type))}.";
            return false;
        }

        error = $"Unsupported argument type {type.Name}.";
        return false;
    }

    public static string ToDisplayString(object value) => value switch
    {
        bool b => b ? "1" : "0",
        float f => f.ToString("0.#####", Inv),
        double d => d.ToString("0.#####", Inv),
        IFormattable fmt => fmt.ToString(null, Inv),
        _ => value.ToString() ?? "",
    };

    public static string FriendlyTypeName(Type t) =>
        t == typeof(int) || t == typeof(long) ? "int"
        : t == typeof(float) || t == typeof(double) ? "number"
        : t == typeof(bool) ? "bool"
        : t == typeof(string) ? "text"
        : t.IsEnum ? string.Join("|", Enum.GetNames(t))
        : t.Name;
}
