using System;
using System.Globalization;

namespace Beaver.Core;

/// <summary>
/// Formats and parses the large numbers typical of incremental games.
/// Values are truncated (never rounded up) so the player never sees "1.00M"
/// when they actually have 999,999.
/// </summary>
public static class NumberFormat
{
    private static readonly string[] Suffixes =
        { "", "K", "M", "B", "T", "Qa", "Qi", "Sx", "Sp", "Oc", "No", "Dc" };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Money for display: "$33.62", "$1,234.56" below ten thousand (cents truncated), then "$12.3K" style.</summary>
    public static string Money(double value)
    {
        string sign = value < 0 ? "-" : "";
        double abs = Math.Abs(value);
        // Exact (with a thousands separator) up to $9,999.99, so early prices read "$1,200.00", not "$1.20K".
        if (abs < 10000) return sign + "$" + (Math.Floor(abs * 100 + 1e-9) / 100).ToString("#,0.00", Inv);
        return sign + "$" + Format(abs);
    }

    /// <summary>Formats with ~3 significant digits and a suffix: 1.23K, 45.6M, 789B.</summary>
    public static string Format(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "∞";
        if (double.IsNegativeInfinity(value)) return "-∞";

        string sign = value < 0 ? "-" : "";
        double abs = Math.Abs(value);

        if (abs < 1000)
        {
            double truncated = Math.Floor(abs * 100 + 1e-9) / 100;
            return sign + truncated.ToString("0.##", Inv);
        }

        int tier = (int)Math.Floor(Math.Log10(abs) / 3);
        double scaled = abs / Math.Pow(10, tier * 3);
        // Guard against floating point error at tier boundaries.
        if (scaled >= 1000) { tier++; scaled /= 1000; }
        else if (scaled < 1) { tier--; scaled *= 1000; }

        if (tier >= Suffixes.Length)
        {
            int exp = (int)Math.Floor(Math.Log10(abs));
            double mantissa = Truncate(abs / Math.Pow(10, exp), 2);
            return sign + mantissa.ToString("0.00", Inv) + "e" + exp.ToString(Inv);
        }

        int decimals = scaled >= 100 ? 0 : scaled >= 10 ? 1 : 2;
        double shown = Truncate(scaled, decimals);
        string fmt = decimals switch { 0 => "0", 1 => "0.0", _ => "0.00" };
        return sign + shown.ToString(fmt, Inv) + Suffixes[tier];
    }

    private static double Truncate(double v, int decimals)
    {
        double f = Math.Pow(10, decimals);
        return Math.Floor(v * f + 1e-9) / f;
    }

    /// <summary>Parses "1500", "1.5k", "2M", "3.2qa", "1e6". Case-insensitive, invariant culture.</summary>
    public static bool TryParse(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().Replace("_", "").Replace(",", "");

        if (double.TryParse(s, NumberStyles.Float, Inv, out value)) return true;

        // Longest suffix first so "qa" wins over "a"-style collisions.
        for (int tier = Suffixes.Length - 1; tier >= 1; tier--)
        {
            string suffix = Suffixes[tier];
            if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                string number = s[..^suffix.Length];
                if (double.TryParse(number, NumberStyles.Float, Inv, out double n))
                {
                    value = n * Math.Pow(10, tier * 3);
                    return true;
                }
            }
        }
        return false;
    }
}
