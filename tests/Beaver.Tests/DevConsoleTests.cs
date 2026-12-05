using System.Collections.Generic;
using System.Linq;
using Beaver.Debugging;
using Xunit;

namespace Beaver.Tests;

public enum TestTool { Axe, Chainsaw }

public static class TestCommands
{
    public static double LastAmount;
    public static string LastId = "";
    public static TestTool LastTool;

    [ConCommand("t.give", "test give")]
    public static void Give(string id, double amount = 1) { LastId = id; LastAmount = amount; }

    [ConCommand("t.tool", "test enum")]
    public static string Tool(TestTool tool) { LastTool = tool; return "tool=" + tool; }

    [ConCommand("t.say", "rest of line")]
    public static string Say(int times, string text) => string.Join("|", Enumerable.Repeat(text, times));

    public static readonly CVar<float> Speed = new CVar<float>("t.speed", 1f, "test speed").WithRange(0f, 10f);
    public static readonly CVar<bool> Flag = new("t.flag", false, "test flag", CVarFlags.Archive);
}

public class DevConsoleTests
{
    private static (DevConsole con, List<ConsoleLine> lines) Make()
    {
        var con = new DevConsole();
        con.RegisterFromAssembly(typeof(TestCommands).Assembly);
        var lines = new List<ConsoleLine>();
        con.Output += lines.Add;
        DevConsole.Instance = con;
        return (con, lines);
    }

    [Fact]
    public void Tokenizes_Quotes_And_Escapes()
    {
        Assert.Equal(new[] { "alias", "x", "give money 5" }, ArgParser.Tokenize("alias x \"give money 5\""));
        Assert.Equal(new[] { "echo", "say \"hi\"" }, ArgParser.Tokenize("echo \"say \\\"hi\\\"\""));
    }

    [Fact]
    public void Splits_Statements_And_Strips_Comments()
    {
        Assert.Equal(new[] { "a 1", "b \"x;y\"" }, ArgParser.SplitStatements("a 1; b \"x;y\" // comment"));
    }

    [Fact]
    public void Urls_Are_Not_Comments()
    {
        Assert.Equal(new[] { "exec res://debug/a.cfg" }, ArgParser.SplitStatements("exec res://debug/a.cfg // run it"));
    }

    [Fact]
    public void Runs_Attribute_Command_With_Suffix_Numbers_And_Defaults()
    {
        var (con, _) = Make();
        con.Execute("t.give wood 1.5M");
        Assert.Equal("wood", TestCommands.LastId);
        Assert.Equal(1_500_000, TestCommands.LastAmount);
        con.Execute("t.give logs");
        Assert.Equal(1, TestCommands.LastAmount);
    }

    [Fact]
    public void Parses_Enums_Case_Insensitive_And_Prints_Result()
    {
        var (con, lines) = Make();
        con.Execute("t.tool CHAINSAW");
        Assert.Equal(TestTool.Chainsaw, TestCommands.LastTool);
        Assert.Contains(lines, l => l.Text == "tool=Chainsaw");
    }

    [Fact]
    public void Last_String_Param_Takes_Rest_Of_Line()
    {
        var (con, lines) = Make();
        con.Execute("t.say 2 hello world");
        Assert.Contains(lines, l => l.Text == "hello world|hello world");
    }

    [Fact]
    public void Bad_Args_Print_Error_And_Usage()
    {
        var (con, lines) = Make();
        con.Execute("t.give wood lots");
        Assert.Contains(lines, l => l.Level == ConsoleLevel.Error);
        Assert.Contains(lines, l => l.Text.StartsWith("usage: t.give"));
    }

    [Fact]
    public void CVars_Set_Clamp_Toggle_Reset()
    {
        var (con, _) = Make();
        con.Execute("t.speed 50");
        Assert.Equal(10f, TestCommands.Speed.Value);
        con.Execute("toggle t.flag");
        Assert.True(TestCommands.Flag.Value);
        Assert.Contains("t.flag 1", con.GetArchiveLines());
        con.Execute("reset t.flag; reset t.speed");
        Assert.False(TestCommands.Flag.Value);
        Assert.Equal(1f, TestCommands.Speed.Value);
    }

    [Fact]
    public void Aliases_And_Chaining()
    {
        var (con, _) = Make();
        con.Execute("alias rich \"t.give money 1k; t.speed 3\"");
        con.Execute("rich");
        Assert.Equal(1000, TestCommands.LastAmount);
        Assert.Equal(3f, TestCommands.Speed.Value);
        TestCommands.Speed.Reset();
    }

    [Fact]
    public void Alias_Recursion_Is_Stopped()
    {
        var (con, lines) = Make();
        con.Execute("alias loop loop");
        con.Execute("loop");
        Assert.Contains(lines, l => l.Text.Contains("Recursion limit"));
    }

    [Fact]
    public void Unknown_Command_Suggests()
    {
        var (con, lines) = Make();
        con.Execute("t.giv wood");
        Assert.Contains(lines, l => l.Text.Contains("Did you mean") && l.Text.Contains("t.give"));
    }

    [Fact]
    public void Autocomplete_Names_And_Enum_Args()
    {
        var (con, _) = Make();
        var r = con.Complete("t.gi");
        Assert.Equal("t.give ", r.Completed);
        var e = con.Complete("t.tool ch");
        Assert.Equal("t.tool chainsaw ", e.Completed);
        var multi = con.Complete("t.");
        Assert.True(multi.Candidates.Count > 2);
    }

    [Fact]
    public void Exec_Runs_Script()
    {
        var (con, _) = Make();
        con.FileReader = _ => "// comment\nt.give script 42\n\n";
        con.Execute("exec test.cfg");
        Assert.Equal("script", TestCommands.LastId);
        Assert.Equal(42, TestCommands.LastAmount);
    }
}
