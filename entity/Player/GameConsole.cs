using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;

public partial class GameConsole : CanvasLayer
{
    private const string HistoryPath = "user://console_history.txt";
    private const int HistoryLimit = 100;

    private sealed class CommandEntry
    {
        public string Usage;
        public Action<string[]> Handler;
        public string[] Subcommands;
    }

    private readonly Dictionary<string, CommandEntry> _commands =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<Vector3, Vector3?>> _locators =
        new(StringComparer.OrdinalIgnoreCase);
    private Player _player;
    private NetworkManager _manager;
    private PanelContainer _panel;
    private RichTextLabel _output;
    private LineEdit _input;
    private RichTextLabel _hints;
    private readonly List<string> _history = new();
    private readonly List<string> _suggestions = new();
    private int _historyIndex;
    private int _selected;
    private string _draft = "";
    private bool _inputWasEnabled;

    public bool IsOpen => _panel?.Visible == true;

    public void Configure(Player player)
    {
        _player = player;
        _manager = player.GetTree().CurrentScene as NetworkManager;
        BuildInterface();
        RegisterCommand("tp", "tp [ник] [x] [y] [z]", HandleTeleport);
        RegisterCommand("give", "give <предмет>", HandleGive, new List<string>(NetworkManager.GiveItems.Keys).ToArray());
        _locators["cave"] = origin => _manager?.GetNodeOrNull<CaveManager>("CaveManager")?.NearestEntrance(origin);
        RegisterCommand("locate", "locate <имя структуры>", HandleLocate, new List<string>(_locators.Keys).ToArray());
        RegisterCommand("cavegraph", "cavegraph on|off", HandleCaveGraph, "on", "off");
        RegisterCommand("time", "time get | time set <0–2400>", HandleTime, "get", "set");
        LoadHistory();
        _panel.Hide();
    }

    public void RegisterCommand(string name, string usage, Action<string[]> handler, params string[] subcommands)
    {
        if (!string.IsNullOrWhiteSpace(name) && handler != null)
            _commands[name] = new CommandEntry { Usage = usage, Handler = handler, Subcommands = subcommands };
    }

    public void Toggle()
    {
        if (IsOpen) Close(); else Open();
    }

    public void Open()
    {
        if (_panel == null || IsOpen) return;
        _inputWasEnabled = _player.playerInputComponent.IsInputEnabled;
        _player.playerInputComponent.SetInputEnabled(false);
        _panel.Show();
        SetInput("");
        _input.GrabFocus();
    }

    public void Close()
    {
        if (!IsOpen) return;
        _panel.Hide();
        _player.playerInputComponent.SetInputEnabled(_inputWasEnabled);
        _player.GetViewport().GuiReleaseFocus();
    }

    private void BuildInterface()
    {
        _panel = new PanelContainer
        {
            Position = new Vector2(24, 24),
            CustomMinimumSize = new Vector2(620, 280),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        AddChild(_panel);
        var layout = new VBoxContainer();
        _panel.AddChild(layout);
        layout.AddChild(new Label { Text = "Консоль" });
        _output = new RichTextLabel
        {
            CustomMinimumSize = new Vector2(580, 200),
            ScrollFollowing = true,
            BbcodeEnabled = false,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        layout.AddChild(_output);
        _input = new LineEdit
        {
            PlaceholderText = "Введите команду…",
            ClearButtonEnabled = true,
            KeepEditingOnTextSubmit = true
        };
        _input.TextSubmitted += Submit;
        _input.TextChanged += UpdateSuggestions;
        layout.AddChild(_input);
        _hints = new RichTextLabel
        {
            FitContent = true, ScrollActive = false, Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        layout.AddChild(_hints);
    }

    public override void _Input(InputEvent inputEvent)
    {
        if (!IsOpen || !_input.HasFocus()) return;
        if (inputEvent is InputEventKey { Pressed: true, Keycode: Key.Escape })
            Close();
        else if (inputEvent is InputEventKey { Pressed: true, Keycode: Key.Tab } tab)
        {
            if (!tab.Echo && _suggestions.Count > 0)
            {
                int start = _input.Text.LastIndexOf(' ') + 1;
                SetInput(_input.Text[..start] + _suggestions[_selected] + " ");
            }
        }
        else if (inputEvent.IsActionPressed("ui_up", true))
            Navigate(-1);
        else if (inputEvent.IsActionPressed("ui_down", true))
            Navigate(1);
        else return;
        GetViewport().SetInputAsHandled();
    }

    private void SetInput(string text)
    {
        _input.Text = text;
        _input.CaretColumn = text.Length;
        UpdateSuggestions(text);
    }

    private void UpdateSuggestions(string text)
    {
        _historyIndex = _history.Count;
        _selected = 0;
        _suggestions.Clear();
        text = text.TrimStart();
        int separator = text.IndexOf(' ');
        CommandEntry entry = null;
        if (separator < 0 && text.Length > 0)
        {
            foreach (string command in _commands.Keys)
                if (command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    _suggestions.Add(command);
        }
        else if (separator >= 0 && _commands.TryGetValue(text[..separator], out entry))
        {
            string prefix = text[(separator + 1)..].TrimStart();
            foreach (string option in entry.Subcommands)
                if (option.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    _suggestions.Add(option);
        }
        ShowHints(entry?.Usage);
    }

    private void ShowHints(string usage = null)
    {
        _hints.Clear();
        _hints.Visible = _suggestions.Count > 0 || usage != null;
        if (_suggestions.Count == 0)
        {
            if (usage != null) _hints.AddText(usage);
            return;
        }
        for (int i = 0; i < _suggestions.Count; i++)
        {
            _hints.PushColor(i == _selected ? Colors.Gold : Colors.LightGray);
            _hints.AddText(i == _selected ? $"› {_suggestions[i]}\n" : $"  {_suggestions[i]}\n");
            _hints.Pop();
        }
        _hints.AddText("↑/↓ — выбрать · Tab — дополнить");
    }

    private void Navigate(int direction)
    {
        if (_suggestions.Count > 0)
        {
            _selected = (_selected + direction + _suggestions.Count) % _suggestions.Count;
            ShowHints();
            return;
        }
        if (_historyIndex == _history.Count) _draft = _input.Text;
        int next = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        if (next == _historyIndex) return;
        _historyIndex = next;
        // Browsing must not activate completion and steal the next arrow press.
        _input.Text = next == _history.Count ? _draft : _history[next];
        _input.CaretColumn = _input.Text.Length;
        _hints.Hide();
    }

    private void LoadHistory()
    {
        if (!FileAccess.FileExists(HistoryPath)) return;
        using var file = FileAccess.Open(HistoryPath, FileAccess.ModeFlags.Read);
        if (file == null) return;
        while (!file.EofReached())
        {
            string line = file.GetLine();
            if (!string.IsNullOrWhiteSpace(line)) _history.Add(line);
        }
        if (_history.Count > HistoryLimit) _history.RemoveRange(0, _history.Count - HistoryLimit);
    }

    private void Remember(string text)
    {
        if (_history.Count > 0 && _history[^1] == text) return;
        _history.Add(text);
        if (_history.Count > HistoryLimit) _history.RemoveAt(0);
        using var file = FileAccess.Open(HistoryPath, FileAccess.ModeFlags.Write);
        if (file == null) { Write("Не удалось сохранить историю команд."); return; }
        foreach (string command in _history) file.StoreLine(command);
    }

    private void Submit(string text)
    {
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 0) Remember(text.Trim());
        SetInput("");
        if (tokens.Length == 0) { _input.GrabFocus(); return; }
        Write($"> {text}");
        if (!_commands.TryGetValue(tokens[0], out CommandEntry entry))
        {
            Write($"Неизвестная команда: {tokens[0]}");
            _input.GrabFocus();
            return;
        }
        string[] args = new string[tokens.Length - 1];
        Array.Copy(tokens, 1, args, 0, args.Length);
        try { entry.Handler(args); }
        catch (Exception exception) { Write($"Ошибка: {exception.Message}"); }
        _input.GrabFocus();
    }

    private void HandleGive(string[] args)
    {
        if (args.Length != 1 || !NetworkManager.GiveItems.ContainsKey(args[0]))
        {
            Write($"Использование: give <предмет>. Доступно: {string.Join(", ", NetworkManager.GiveItems.Keys)}.");
            return;
        }
        if (_manager == null) { Write("Мир недоступен."); return; }
        _manager.RequestConsoleGive(args[0]);
    }

    private void HandleTime(string[] args)
    {
        if (_manager == null) { Write("Мир недоступен."); return; }
        if (args is ["set", var value] && int.TryParse(value, out int seconds)
            && seconds is >= 0 and <= EnviromentManager.DayLength)
        {
            if (!_manager.Clock.SetTime(seconds))
            {
                Write("Только хост может менять время.");
                return;
            }
        }
        else if (args is not ["get"])
        {
            Write("Использование: time get | time set <0–2400>");
            return;
        }
        Write($"Время: {(int)_manager.Clock.Seconds} с");
    }

    private void HandleLocate(string[] args)
    {
        if (args.Length != 1 || !_locators.TryGetValue(args[0], out var locate))
        {
            Write($"Использование: locate <имя структуры>. Доступно: {string.Join(", ", _locators.Keys)}.");
            return;
        }
        var origin = _player.GlobalPosition;
        if (locate(origin) is not Vector3 point)
        {
            Write($"Структура «{args[0]}» не найдена.");
            return;
        }
        float distance = (point - origin).Slide(Vector3.Up).Length();
        Write($"{args[0]}: X {point.X:F0}, Y {point.Y:F1}, Z {point.Z:F0} — {distance:F0} м.");
    }

    private void HandleCaveGraph(string[] args)
    {
        var caves = _manager?.GetNodeOrNull<CaveManager>("CaveManager");
        if (caves == null) { Write("Пещеры недоступны."); return; }
        if (args is not ["on" or "off"]) { Write("Использование: cavegraph on|off"); return; }
        caves.ShowGraphs(args[0] == "on");
        Write(caves.DebugGraph ? "Граф пещер включён." : "Граф пещер выключен.");
    }

    private void HandleTeleport(string[] args)
    {
        if (args.Length > 4) { Write("Использование: tp [ник] [x] [y] [z]"); return; }
        string nickname = "me";
        int start = 0;
        if (args.Length > 0 && !LooksLikeCoordinate(args[0])) { nickname = args[0]; start = 1; }
        if (args.Length - start > 3) { Write("Использование: tp [ник] [x] [y] [z]"); return; }

        string[] coordinates = { "~", "~", "~" };
        for (int i = start; i < args.Length; i++)
        {
            if (!TryParseCoordinate(args[i], out _, out _))
            {
                Write($"Некорректная координата: {args[i]}");
                return;
            }
            coordinates[i - start] = args[i];
        }
        if (_manager == null) { Write("Сетевая сцена недоступна."); return; }
        _manager.RequestConsoleTeleport(nickname, coordinates);
    }

    private static bool LooksLikeCoordinate(string value) =>
        value.StartsWith("~", StringComparison.Ordinal) ||
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    public static bool TryParseCoordinate(string value, out bool relative, out float amount)
    {
        relative = value.StartsWith("~", StringComparison.Ordinal);
        amount = 0f;
        if (relative)
        {
            string offset = value.Substring(1);
            return offset.Length == 0 || float.TryParse(offset, NumberStyles.Float, CultureInfo.InvariantCulture, out amount);
        }
        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount);
    }

    public void Write(string message) => _output?.AppendText(message + "\n");
}
