using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Beaver.Debugging;

public enum ConsoleLevel { Info, Success, Warning, Error, Echo, Muted }

public readonly record struct ConsoleLine(string Text, ConsoleLevel Level);

public sealed class ConsoleCommand
{
    public string Name { get; }
    public string Help { get; }
    public string Usage { get; }
    /// <summary>Optional value suggestions for argument N (for autocomplete).</summary>
    public Func<int, IEnumerable<string>>? ArgSuggestions { get; init; }
    internal Func<string[], string?> Invoke { get; }

    public ConsoleCommand(string name, string help, string usage, Func<string[], string?> invoke)
    {
        Name = name;
        Help = help;
        Usage = usage;
        Invoke = invoke;
    }
}

public sealed record CompletionResult(string Completed, IReadOnlyList<string> Candidates);

/// <summary>
/// The developer console engine: command registry, execution, aliases, exec scripts,
/// and autocomplete. UI-agnostic (the Godot UI just displays <see cref="Output"/>).
/// </summary>
public sealed class DevConsole
{
    public static DevConsole Instance { get; set; } = new();

    private readonly Dictionary<string, ConsoleCommand> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private int _depth;
    private int _quietDepth;
    private const int MaxDepth = 16;

    public event Action<ConsoleLine>? Output;
    public event Action? ClearRequested;

    /// <summary>Reads a script file for "exec". Returns null if missing. Set by the host layer.</summary>
    public Func<string, string?>? FileReader { get; set; }

    public IEnumerable<ConsoleCommand> Commands => _commands.Values;
    public IReadOnlyDictionary<string, string> Aliases => _aliases;

    public DevConsole() { RegisterBuiltins(); }

    // ---------------------------------------------------------------- output

    public void Write(string text, ConsoleLevel level = ConsoleLevel.Info)
    {
        foreach (var line in text.Split('\n'))
            Output?.Invoke(new ConsoleLine(line.TrimEnd('\r'), level));
    }

    public static void Print(string text) => Instance.Write(text);
    public static void Success(string text) => Instance.Write(text, ConsoleLevel.Success);
    public static void Warn(string text) => Instance.Write(text, ConsoleLevel.Warning);
    public static void Error(string text) => Instance.Write(text, ConsoleLevel.Error);

    // ---------------------------------------------------------------- registration

    public void Register(ConsoleCommand command)
    {
        if (CVarRegistry.TryGet(command.Name, out _))
            throw new InvalidOperationException($"Command '{command.Name}' clashes with a console variable.");
        _commands[command.Name] = command;
    }

    public void Register(string name, string help, Action<string[]> handler, string usage = "") =>
        Register(new ConsoleCommand(name, help, usage, args => { handler(args); return null; }));

    public bool HasCommand(string name) => _commands.ContainsKey(name);

    /// <summary>
    /// Finds every [ConCommand] static method in the assembly and forces every static
    /// CVar field to initialize (so all cvars exist before scripts run). Returns commands added.
    /// </summary>
    public int RegisterFromAssembly(Assembly assembly)
    {
        int count = 0;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }

        foreach (var type in types)
        {
            if (type.ContainsGenericParameters) continue;
            if (type.GetFields(flags).Any(f => typeof(ICVar).IsAssignableFrom(f.FieldType)))
                RuntimeHelpers.RunClassConstructor(type.TypeHandle);

            foreach (var method in type.GetMethods(flags))
                foreach (var attr in method.GetCustomAttributes<ConCommandAttribute>())
                {
                    Register(FromMethod(attr, method));
                    count++;
                }
        }
        return count;
    }

    private static ConsoleCommand FromMethod(ConCommandAttribute attr, MethodInfo method)
    {
        var parameters = method.GetParameters();
        var usage = new StringBuilder(attr.Name);
        foreach (var p in parameters)
        {
            string typeName = ArgParser.FriendlyTypeName(p.ParameterType);
            usage.Append(p.HasDefaultValue
                ? $" [{p.Name}:{typeName}={FormatDefault(p.DefaultValue)}]"
                : $" <{p.Name}:{typeName}>");
        }

        string? Invoke(string[] args)
        {
            var values = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                bool isLast = i == parameters.Length - 1;
                if (i >= args.Length)
                {
                    if (!p.HasDefaultValue) throw new ConsoleUsageException($"Missing <{p.Name}>.");
                    values[i] = p.DefaultValue;
                    continue;
                }
                string raw = isLast && p.ParameterType == typeof(string) && args.Length > parameters.Length
                    ? string.Join(' ', args.Skip(i))
                    : args[i];
                if (!ArgParser.TryConvert(raw, p.ParameterType, out values[i], out string? error))
                    throw new ConsoleUsageException($"Bad <{p.Name}>: {error}");
            }
            if (args.Length > parameters.Length && !(parameters.Length > 0 && parameters[^1].ParameterType == typeof(string)))
                throw new ConsoleUsageException("Too many arguments.");

            object? result;
            try { result = method.Invoke(null, values); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
            return result?.ToString();
        }

        return new ConsoleCommand(attr.Name, attr.Help, usage.ToString(), Invoke)
        {
            ArgSuggestions = index => index < parameters.Length ? SuggestFor(parameters[index].ParameterType) : Array.Empty<string>(),
        };
    }

    private static string FormatDefault(object? value) => value switch
    {
        null => "none",
        string s when s.Length == 0 => "\"\"",
        _ => ArgParser.ToDisplayString(value),
    };

    private static IEnumerable<string> SuggestFor(Type t) =>
        t == typeof(bool) ? new[] { "0", "1" }
        : t.IsEnum ? Enum.GetNames(t).Select(n => n.ToLowerInvariant())
        : Array.Empty<string>();

    // ---------------------------------------------------------------- execution

    /// <summary>Executes one or more ';'-separated statements.</summary>
    public void Execute(string input, bool echo = false)
    {
        if (echo) Write("> " + input, ConsoleLevel.Echo);
        if (_depth >= MaxDepth) { Error("Recursion limit hit (alias/exec loop?)."); return; }
        _depth++;
        try
        {
            foreach (var statement in ArgParser.SplitStatements(input))
                ExecuteStatement(statement);
        }
        finally { _depth--; }
    }

    private void ExecuteStatement(string statement)
    {
        var tokens = ArgParser.Tokenize(statement);
        if (tokens.Count == 0) return;
        string name = tokens[0];
        string[] args = tokens.Skip(1).ToArray();

        if (_aliases.TryGetValue(name, out var aliasBody)) { Execute(aliasBody); return; }

        if (_commands.TryGetValue(name, out var command))
        {
            try
            {
                string? result = command.Invoke(args);
                if (!string.IsNullOrEmpty(result)) Print(result);
            }
            catch (ConsoleUsageException e)
            {
                Error(e.Message);
                Write("usage: " + command.Usage, ConsoleLevel.Muted);
            }
            catch (Exception e)
            {
                Error($"{name} failed: {e.Message}");
            }
            return;
        }

        if (CVarRegistry.TryGet(name, out var cvar))
        {
            if (args.Length == 0) { DescribeCVar(cvar); return; }
            if (cvar.TrySetFromString(string.Join(' ', args), out string? error))
            {
                if (_quietDepth == 0) Write($"{cvar.Name} = {cvar.ValueString}", ConsoleLevel.Success);
            }
            else Error(error ?? "Invalid value.");
            return;
        }

        var suggestions = Suggest(name);
        Error(suggestions.Count > 0
            ? $"Unknown command '{name}'. Did you mean: {string.Join(", ", suggestions)}?"
            : $"Unknown command '{name}'. Type 'help' for a list.");
    }

    private void DescribeCVar(ICVar cvar)
    {
        Print($"{cvar.Name} = {cvar.ValueString}   (default {cvar.DefaultString}, {ArgParser.FriendlyTypeName(cvar.ValueType)})");
        if (!string.IsNullOrEmpty(cvar.Help)) Write("  " + cvar.Help, ConsoleLevel.Muted);
    }

    private IEnumerable<string> AllNames() =>
        _commands.Keys.Concat(CVarRegistry.All.Select(c => c.Name)).Concat(_aliases.Keys);

    /// <summary>Close matches for a mistyped name.</summary>
    public List<string> Suggest(string name) =>
        AllNames()
            .Select(n => (n, d: name.Length >= 3 && n.Contains(name, StringComparison.OrdinalIgnoreCase) ? 0 : Levenshtein(n.ToLowerInvariant(), name.ToLowerInvariant())))
            .Where(x => x.d <= 2)
            .OrderBy(x => x.d).ThenBy(x => x.n)
            .Take(5).Select(x => x.n).ToList();

    private static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    // ---------------------------------------------------------------- autocomplete

    /// <summary>
    /// Completes the last token of <paramref name="input"/>. Returns the completed line
    /// (extended to the longest common prefix) and all candidates.
    /// </summary>
    public CompletionResult Complete(string input)
    {
        var tokens = ArgParser.Tokenize(input);
        bool endsWithSpace = input.Length > 0 && char.IsWhiteSpace(input[^1]);
        if (endsWithSpace || tokens.Count == 0) tokens.Add("");

        string partial = tokens[^1];
        IEnumerable<string> pool;
        if (tokens.Count == 1)
        {
            pool = AllNames();
        }
        else
        {
            string head = tokens[0];
            int argIndex = tokens.Count - 2;
            if (_commands.TryGetValue(head, out var cmd) && cmd.ArgSuggestions != null)
                pool = cmd.ArgSuggestions(argIndex);
            else if (CVarRegistry.TryGet(head, out var cvar) && argIndex == 0)
                pool = SuggestFor(cvar.ValueType);
            else if ((head.Equals("help", StringComparison.OrdinalIgnoreCase)
                      || head.Equals("reset", StringComparison.OrdinalIgnoreCase)
                      || head.Equals("toggle", StringComparison.OrdinalIgnoreCase)
                      || head.Equals("set", StringComparison.OrdinalIgnoreCase)) && argIndex == 0)
                pool = AllNames();
            else
                pool = Array.Empty<string>();
        }

        var candidates = pool
            .Where(n => n.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0) return new CompletionResult(input, candidates);

        string common = candidates[0];
        foreach (var c in candidates.Skip(1))
        {
            int len = 0;
            while (len < common.Length && len < c.Length && char.ToLowerInvariant(common[len]) == char.ToLowerInvariant(c[len])) len++;
            common = common[..len];
        }
        if (common.Length < partial.Length) common = partial;

        var prefixTokens = tokens.Take(tokens.Count - 1).Select(ArgParser.Quote);
        string completed = string.Join(' ', prefixTokens.Append(common));
        if (candidates.Count == 1) completed += " ";
        return new CompletionResult(completed, candidates);
    }

    /// <summary>Short description for a name (used for live suggestions in the UI).</summary>
    public string Describe(string name)
    {
        if (_commands.TryGetValue(name, out var cmd)) return cmd.Help;
        if (CVarRegistry.TryGet(name, out var cvar)) return $"= {cvar.ValueString}  {cvar.Help}";
        if (_aliases.TryGetValue(name, out var body)) return $"alias: {body}";
        return "";
    }

    // ---------------------------------------------------------------- archive

    /// <summary>Lines to persist: changed Archive cvars as "name value".</summary>
    public IEnumerable<string> GetArchiveLines() =>
        CVarRegistry.All
            .Where(c => (c.Flags & CVarFlags.Archive) != 0 && !c.IsDefault)
            .OrderBy(c => c.Name)
            .Select(c => $"{c.Name} {ArgParser.Quote(c.ValueString)}");

    // ---------------------------------------------------------------- builtins

    private void RegisterBuiltins()
    {
        Register(new ConsoleCommand("help", "List commands, or show help for one: help [name]", "help [name]", args =>
        {
            if (args.Length > 0) return HelpFor(args[0]);
            var sb = new StringBuilder("Commands (type 'help <name>' for details, 'cvars' for variables):\n");
            foreach (var group in _commands.Values.OrderBy(c => c.Name).GroupBy(c => c.Name.Contains('.') ? c.Name[..c.Name.IndexOf('.')] : ""))
            {
                foreach (var c in group) sb.Append($"  {c.Name,-22} {c.Help}\n");
            }
            sb.Append("Tips: Tab = autocomplete, Up/Down = history, ';' chains commands.");
            return sb.ToString();
        }));

        Register(new ConsoleCommand("cvars", "List console variables: cvars [filter]", "cvars [filter]", args =>
        {
            string filter = args.Length > 0 ? args[0] : "";
            var list = CVarRegistry.All.Where(c => c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Name).ToList();
            if (list.Count == 0) return "No matching variables.";
            var sb = new StringBuilder();
            foreach (var c in list)
                sb.Append($"  {c.Name,-26} = {c.ValueString,-10} {(c.IsDefault ? "" : "*")} {c.Help}\n");
            sb.Append($"{list.Count} variable(s). * = changed from default.");
            return sb.ToString();
        }));

        Register(new ConsoleCommand("find", "Search commands and variables by name or help text: find <text>", "find <text>", args =>
        {
            if (args.Length == 0) throw new ConsoleUsageException("Missing <text>.");
            string q = string.Join(' ', args);
            var hits = _commands.Values.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Help.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(c => $"  {c.Name,-26} {c.Help}")
                .Concat(CVarRegistry.All.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Help.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Select(c => $"  {c.Name,-26} = {c.ValueString}  {c.Help}"))
                .ToList();
            return hits.Count == 0 ? $"Nothing matches '{q}'." : string.Join('\n', hits);
        }));

        Register(new ConsoleCommand("echo", "Print text", "echo <text>", args => string.Join(' ', args)));
        Register(new ConsoleCommand("clear", "Clear the console", "clear", _ => { ClearRequested?.Invoke(); return null; }));

        Register(new ConsoleCommand("set", "Set a variable: set <name> <value>", "set <name> <value>", args =>
        {
            if (args.Length < 2) throw new ConsoleUsageException("Need <name> and <value>.");
            Execute(ArgParser.Quote(args[0]) + " " + string.Join(' ', args.Skip(1).Select(ArgParser.Quote)));
            return null;
        }) { ArgSuggestions = i => i == 0 ? CVarRegistry.All.Select(c => c.Name) : Array.Empty<string>() });

        Register(new ConsoleCommand("reset", "Reset a variable to default, or 'reset all'", "reset <name|all>", args =>
        {
            if (args.Length == 0) throw new ConsoleUsageException("Missing <name>.");
            if (args[0].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var c in CVarRegistry.All) if ((c.Flags & CVarFlags.ReadOnly) == 0) c.Reset();
                return "All variables reset to defaults.";
            }
            if (!CVarRegistry.TryGet(args[0], out var cvar)) throw new ConsoleUsageException($"No variable '{args[0]}'.");
            cvar.Reset();
            return $"{cvar.Name} = {cvar.ValueString}";
        }) { ArgSuggestions = i => i == 0 ? CVarRegistry.All.Select(c => c.Name).Append("all") : Array.Empty<string>() });

        Register(new ConsoleCommand("toggle", "Flip a bool variable: toggle <name>", "toggle <name>", args =>
        {
            if (args.Length == 0) throw new ConsoleUsageException("Missing <name>.");
            if (!CVarRegistry.TryGet(args[0], out var cvar) || cvar.ValueType != typeof(bool))
                throw new ConsoleUsageException($"'{args[0]}' is not a bool variable.");
            cvar.TrySetFromString(cvar.ValueString == "1" ? "0" : "1", out _);
            return $"{cvar.Name} = {cvar.ValueString}";
        }) { ArgSuggestions = i => i == 0 ? CVarRegistry.All.Where(c => c.ValueType == typeof(bool)).Select(c => c.Name) : Array.Empty<string>() });

        Register(new ConsoleCommand("alias", "Create a shortcut: alias <name> \"<commands>\" (no body = show)", "alias [name] [\"commands\"]", args =>
        {
            if (args.Length == 0)
                return _aliases.Count == 0 ? "No aliases." : string.Join('\n', _aliases.Select(a => $"  {a.Key} = {a.Value}"));
            if (args.Length == 1)
                return _aliases.TryGetValue(args[0], out var body) ? $"{args[0]} = {body}" : $"No alias '{args[0]}'.";
            if (_commands.ContainsKey(args[0]) || CVarRegistry.TryGet(args[0], out _))
                throw new ConsoleUsageException($"'{args[0]}' is already a command or variable.");
            _aliases[args[0]] = string.Join(' ', args.Skip(1));
            return null;
        }));

        Register(new ConsoleCommand("unalias", "Remove an alias", "unalias <name>", args =>
        {
            if (args.Length == 0) throw new ConsoleUsageException("Missing <name>.");
            return _aliases.Remove(args[0]) ? null : $"No alias '{args[0]}'.";
        }) { ArgSuggestions = i => _aliases.Keys });

        Register(new ConsoleCommand("exec", "Run a script file of commands: exec <file.cfg>", "exec <file>", args =>
        {
            if (args.Length == 0) throw new ConsoleUsageException("Missing <file>.");
            if (FileReader == null) throw new InvalidOperationException("No file reader configured.");
            string? text = FileReader(args[0]);
            if (text == null) return $"Script '{args[0]}' not found.";
            _quietDepth++; // variable assignments in scripts don't echo
            try
            {
                foreach (var line in text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("//") || trimmed.StartsWith('#')) continue;
                    Execute(trimmed);
                }
            }
            finally { _quietDepth--; }
            return null;
        }));
    }

    private string HelpFor(string name)
    {
        if (_commands.TryGetValue(name, out var cmd)) return $"{cmd.Name}: {cmd.Help}\nusage: {cmd.Usage}";
        if (CVarRegistry.TryGet(name, out var cvar))
            return $"{cvar.Name} = {cvar.ValueString} (default {cvar.DefaultString}, {ArgParser.FriendlyTypeName(cvar.ValueType)})\n{cvar.Help}";
        if (_aliases.TryGetValue(name, out var body)) return $"alias {name} = {body}";
        var s = Suggest(name);
        return s.Count > 0 ? $"No '{name}'. Did you mean: {string.Join(", ", s)}?" : $"No '{name}'.";
    }
}

/// <summary>Thrown by commands for bad input; the console prints the message plus usage.</summary>
public sealed class ConsoleUsageException : Exception
{
    public ConsoleUsageException(string message) : base(message) { }
}
