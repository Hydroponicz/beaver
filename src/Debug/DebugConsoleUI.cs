using System.Collections.Generic;
using System.Linq;
using Beaver.Debugging;
using Beaver.Input;
using Godot;

namespace Beaver;

/// <summary>
/// Drop-down developer console. Keyboard: ` or F1 to toggle, Tab autocomplete, Up/Down history.
/// Gamepad: hold Back/Create + press Start/Options to toggle; D-pad picks a quick command or
/// a recent command, A/Cross runs it, B/Circle closes.
/// </summary>
public partial class DebugConsoleUI : CanvasLayer
{
    private static readonly CVar<int> FontSize =
        new CVar<int>("con.font_size", 15, "Console font size", CVarFlags.Archive).WithRange(8, 40);
    private static readonly CVar<float> HeightFraction =
        new CVar<float>("con.height", 0.45f, "Console height as a fraction of the screen", CVarFlags.Archive).WithRange(0.2f, 0.95f);
    private static readonly CVar<bool> PauseWhenOpen =
        new("con.pause", false, "Pause the game while the console is open", CVarFlags.Archive);

    private const int MaxLines = 1500;
    private const int MaxHistory = 100;
    private const string HistoryPath = "user://console_history.txt";

    private PanelContainer _panel = null!;
    private RichTextLabel _output = null!;
    private LineEdit _input = null!;
    private Label _hints = null!;
    private ItemList _quick = null!;
    private Font _font = null!;

    private readonly List<string> _history = new();
    private readonly List<(string Label, string Command)> _quickCommands = new();
    private int _historyIndex = -1;
    private string _draft = "";
    private bool _wasPaused;

    public bool IsOpen => _panel.Visible;

    public override void _Ready()
    {
        Layer = 128;
        ProcessMode = ProcessModeEnum.Always;
        _font = new SystemFont { FontNames = new[] { "Consolas", "DejaVu Sans Mono", "Menlo", "Liberation Mono", "monospace" } };
        BuildUi();
        LoadHistory();
        LoadQuickCommands();

        DevConsole.Instance.Output += OnOutput;
        DevConsole.Instance.ClearRequested += () => _output.Clear();
        FontSize.Changed += ApplyStyle;
        HeightFraction.Changed += ApplyStyle;
        GetViewport().SizeChanged += ApplyStyle;
        ApplyStyle();
        _panel.Visible = false;
    }

    public override void _ExitTree()
    {
        DevConsole.Instance.Output -= OnOutput;
        SaveHistory();
    }

    // ------------------------------------------------------------------ UI construction

    private void BuildUi()
    {
        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        _panel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        var bg = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.07f, 0.06f, 0.92f),
            BorderColor = new Color("F2B544"),
            BorderWidthBottom = 2,
            ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 8, ContentMarginBottom = 8,
        };
        _panel.AddThemeStyleboxOverride("panel", bg);
        AddChild(_panel);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        _panel.AddChild(row);

        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddChild(left);

        _output = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            ContextMenuEnabled = true,
            FocusMode = Control.FocusModeEnum.None,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        left.AddChild(_output);

        _hints = new Label { Modulate = new Color(1, 1, 1, 0.6f), ClipText = true };
        left.AddChild(_hints);

        var inputRow = new HBoxContainer();
        left.AddChild(inputRow);
        inputRow.AddChild(new Label { Text = ">" });
        _input = new LineEdit
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            PlaceholderText = "type a command — 'help' lists everything, Tab completes",
            CaretBlink = true,
            KeepEditingOnTextSubmit = true,
            ContextMenuEnabled = false,
        };
        _input.TextSubmitted += OnSubmit;
        _input.TextChanged += OnTextChanged;
        _input.GuiInput += OnInputGuiInput;
        inputRow.AddChild(_input);

        var right = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        row.AddChild(right);
        right.AddChild(new Label { Text = "Quick commands (gamepad: D-pad + A)" });
        _quick = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, FocusMode = Control.FocusModeEnum.All };
        _quick.ItemActivated += OnQuickActivated;
        right.AddChild(_quick);
    }

    private void ApplyStyle()
    {
        if (_panel == null) return;
        var size = GetViewport().GetVisibleRect().Size;
        _panel.OffsetBottom = size.Y * HeightFraction.Value;
        foreach (var c in new Control[] { _output, _input, _hints, _quick })
        {
            c.AddThemeFontOverride(c is RichTextLabel ? "normal_font" : "font", _font);
            c.AddThemeFontSizeOverride(c is RichTextLabel ? "normal_font_size" : "font_size", FontSize.Value);
        }
        _output.AddThemeFontOverride("mono_font", _font);
    }

    // ------------------------------------------------------------------ open / close

    public override void _Input(InputEvent e)
    {
        // Gamepad chord: Back/Select/Create held + Start/Options pressed.
        if (e is InputEventJoypadButton { Pressed: true } jb)
        {
            bool chord = (jb.ButtonIndex == JoyButton.Start && Godot.Input.IsJoyButtonPressed(jb.Device, JoyButton.Back))
                      || (jb.ButtonIndex == JoyButton.Back && Godot.Input.IsJoyButtonPressed(jb.Device, JoyButton.Start));
            if (chord)
            {
                Toggle(gamepad: true);
                GetViewport().SetInputAsHandled();
                return;
            }
            if (IsOpen && jb.ButtonIndex == JoyButton.B)
            {
                Close();
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if (e.IsActionPressed(Actions.ConsoleToggle) && e is InputEventKey { Echo: false })
        {
            Toggle(gamepad: false);
            GetViewport().SetInputAsHandled(); // stop the ` character reaching the text box
            return;
        }

        if (IsOpen && e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public void Toggle(bool gamepad)
    {
        if (IsOpen) Close();
        else Open(gamepad);
    }

    public void Open(bool gamepad)
    {
        _panel.Visible = true;
        Game.Instance.BlockGameplayInput(this);
        if (PauseWhenOpen)
        {
            _wasPaused = GetTree().Paused;
            GetTree().Paused = true;
        }
        RefreshQuickList();
        if (gamepad)
        {
            _quick.GrabFocus();
            if (_quick.ItemCount > 0) _quick.Select(0);
        }
        else
        {
            _input.Clear();
            _input.GrabFocus();
            _input.Edit();
        }
        _historyIndex = -1;
    }

    public void Close()
    {
        _panel.Visible = false;
        _input.ReleaseFocus();
        _quick.ReleaseFocus();
        Game.Instance.UnblockGameplayInput(this);
        if (PauseWhenOpen) GetTree().Paused = _wasPaused;
    }

    // ------------------------------------------------------------------ input box

    private void OnSubmit(string text)
    {
        text = text.Trim();
        _input.Clear();
        _hints.Text = "";
        if (text.Length == 0) return;
        if (_history.Count == 0 || _history[^1] != text) _history.Add(text);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
        _historyIndex = -1;
        DevConsole.Instance.Execute(text, echo: true);
        if (IsOpen) _input.Edit();
    }

    private void OnInputGuiInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key) return;
        switch (key.Keycode)
        {
            case Key.Tab:
                Autocomplete();
                _input.AcceptEvent();
                break;
            case Key.Up:
                StepHistory(-1);
                _input.AcceptEvent();
                break;
            case Key.Down:
                StepHistory(1);
                _input.AcceptEvent();
                break;
            case Key.L when key.CtrlPressed:
                _output.Clear();
                _input.AcceptEvent();
                break;
        }
    }

    private void StepHistory(int direction)
    {
        if (_history.Count == 0) return;
        if (_historyIndex == -1)
        {
            if (direction > 0) return;
            _draft = _input.Text;
            _historyIndex = _history.Count - 1;
        }
        else
        {
            _historyIndex += direction;
            if (_historyIndex >= _history.Count)
            {
                _historyIndex = -1;
                SetInput(_draft);
                return;
            }
            _historyIndex = Mathf.Max(0, _historyIndex);
        }
        SetInput(_history[_historyIndex]);
    }

    private void SetInput(string text)
    {
        _input.Text = text;
        _input.CaretColumn = text.Length;
    }

    private void Autocomplete()
    {
        var result = DevConsole.Instance.Complete(_input.Text);
        if (result.Candidates.Count == 0) return;
        SetInput(result.Completed);
        if (result.Candidates.Count > 1)
            DevConsole.Instance.Write(string.Join("   ", result.Candidates.Take(40)) + (result.Candidates.Count > 40 ? "   ..." : ""), ConsoleLevel.Muted);
    }

    private void OnTextChanged(string text)
    {
        _historyIndex = -1;
        var tokens = ArgParser.Tokenize(text);
        if (tokens.Count == 0) { _hints.Text = ""; return; }
        if (tokens.Count == 1 && !text.EndsWith(' '))
        {
            var matches = DevConsole.Instance.Complete(text).Candidates.Take(6)
                .Select(n => $"{n} {Shorten(DevConsole.Instance.Describe(n), 40)}");
            _hints.Text = string.Join("  |  ", matches);
        }
        else
        {
            var cmd = DevConsole.Instance.Commands.FirstOrDefault(c => c.Name.Equals(tokens[0], System.StringComparison.OrdinalIgnoreCase));
            _hints.Text = cmd != null ? "usage: " + cmd.Usage : DevConsole.Instance.Describe(tokens[0]);
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ------------------------------------------------------------------ output

    private void OnOutput(ConsoleLine line)
    {
        string color = line.Level switch
        {
            ConsoleLevel.Success => "#8fdc6a",
            ConsoleLevel.Warning => "#f2c14e",
            ConsoleLevel.Error => "#ff6b5b",
            ConsoleLevel.Echo => "#f2b544",
            ConsoleLevel.Muted => "#9a9a9a",
            _ => "#e8e6df",
        };
        _output.AppendText($"[color={color}]{line.Text.Replace("[", "[lb]")}[/color]\n");
        while (_output.GetParagraphCount() > MaxLines) _output.RemoveParagraph(0);
    }

    // ------------------------------------------------------------------ quick commands (gamepad)

    private void LoadQuickCommands()
    {
        _quickCommands.Clear();
        foreach (var path in new[] { "res://debug/quick_commands.cfg", "user://quick_commands.cfg" })
        {
            if (!FileAccess.FileExists(path)) continue;
            using var f = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            if (f == null) continue;
            foreach (var raw in f.GetAsText().Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("//") || line.StartsWith('#')) continue;
                int bar = line.IndexOf('|');
                _quickCommands.Add(bar > 0 ? (line[..bar].Trim(), line[(bar + 1)..].Trim()) : (line, line));
            }
        }
    }

    private void RefreshQuickList()
    {
        _quick.Clear();
        foreach (var (label, command) in _quickCommands)
        {
            int i = _quick.AddItem(label);
            _quick.SetItemMetadata(i, command);
            _quick.SetItemTooltip(i, command);
        }
        foreach (var recent in _history.AsEnumerable().Reverse().Distinct().Take(10))
        {
            int i = _quick.AddItem("↻ " + recent);
            _quick.SetItemMetadata(i, recent);
        }
    }

    private void OnQuickActivated(long index)
    {
        string command = _quick.GetItemMetadata((int)index).AsString();
        DevConsole.Instance.Execute(command, echo: true);
    }

    [ConCommand("con.open", "Open the console (keyboard mode)")]
    private static void OpenCmd() => Game.Instance.GetNodeOrNull<DebugConsoleUI>("DebugConsole")?.CallDeferred(MethodName.Open, false);

    [ConCommand("con.close", "Close the console")]
    private static void CloseCmd() => Game.Instance.GetNodeOrNull<DebugConsoleUI>("DebugConsole")?.CallDeferred(MethodName.Close);

    [ConCommand("quick.reload", "Reload quick commands from debug/quick_commands.cfg and user://quick_commands.cfg")]
    private static string ReloadQuick()
    {
        var ui = Game.Instance.GetNodeOrNull<DebugConsoleUI>("DebugConsole");
        if (ui == null) return "Console UI not present.";
        ui.LoadQuickCommands();
        ui.RefreshQuickList();
        return $"{ui._quickCommands.Count} quick commands loaded.";
    }

    // ------------------------------------------------------------------ history persistence

    private void LoadHistory()
    {
        if (!FileAccess.FileExists(HistoryPath)) return;
        using var f = FileAccess.Open(HistoryPath, FileAccess.ModeFlags.Read);
        if (f == null) return;
        _history.AddRange(f.GetAsText().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(MaxHistory));
    }

    private void SaveHistory()
    {
        using var f = FileAccess.Open(HistoryPath, FileAccess.ModeFlags.Write);
        f?.StoreString(string.Join("\n", _history));
    }
}
