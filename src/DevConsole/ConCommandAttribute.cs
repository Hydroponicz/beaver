using System;

namespace Beaver.Debugging;

/// <summary>
/// Marks a static method as a console command. Parameters are parsed automatically
/// (bool, int, long, float, double, string, enums; default values make them optional;
/// a final string parameter receives the rest of the line).
/// A non-null return value is printed.
/// <code>[ConCommand("give", "Give money or a resource")] static void Give(string id, double amount = 1) { ... }</code>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ConCommandAttribute : Attribute
{
    public string Name { get; }
    public string Help { get; }

    public ConCommandAttribute(string name, string help = "")
    {
        Name = name;
        Help = help;
    }
}
