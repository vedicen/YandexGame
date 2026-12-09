using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;

public partial class GameConsole : CanvasLayer
{
    private sealed class CommandEntry
    {
        public string Usage;
        public Action<string[]> Handler;
    }

    private readonly Dictionary<string, CommandEntry> _commands =
        new(StringComparer.OrdinalIgnoreCase);
    private Player _player;
    private NetworkManager _manager;
    private PanelContainer _panel;
    private RichTextLabel _output;
    private LineEdit _input;
    private bool _inputWasEnabled;

    public bool IsOpen => _panel?.Visible == true;

    public void Configure(Player player)
    {
        _player = player;
        _manager = player.GetTree().CurrentScene as NetworkManager;
        BuildInterface();
        RegisterCommand("tp", "tp [ник] [x] [y] [z]", HandleTeleport);
        _panel.Hide();
    }

    public void RegisterCommand(string name, string usage, Action<string[]> handler)
    {
        if (!string.IsNullOrWhiteSpace(name) && handler != null)
            _commands[name] = new CommandEntry { Usage = usage, Handler = handler };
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
        _input.Clear();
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
        _input = new LineEdit { PlaceholderText = "Введите команду…", ClearButtonEnabled = true };
        _input.TextSubmitted += Submit;
        _input.GuiInput += OnInputGuiInput;
        layout.AddChild(_input);
    }

    private void OnInputGuiInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            _player.GetViewport().SetInputAsHandled();
        }
    }

    private void Submit(string text)
    {
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _input.Clear();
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
