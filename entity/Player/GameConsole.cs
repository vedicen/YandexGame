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

	public override void _Ready()
	{
		_panel = GetNode<PanelContainer>("%Panel");
		_output = GetNode<RichTextLabel>("%Output");
		_input = GetNode<LineEdit>("%CommandInput");
		_hints = GetNode<RichTextLabel>("%Hints");
		_input.TextSubmitted += Submit;
		_input.TextChanged += UpdateSuggestions;
		_panel.Hide();
	}

	public void Configure(Player player)
	{
		_player = player;
		_manager = player.GetTree().CurrentScene as NetworkManager;
		RegisterCommand("tp", "USAGE_TP", HandleTeleport);
		RegisterCommand("noclip", "HELP_NOCLIP", HandleNoClip, "on", "off");
		RegisterCommand("give", "USAGE_GIVE", HandleGive, new List<string>(NetworkManager.GiveItems.Keys).ToArray());
		RegisterCommand("skeleton", "skeleton [ready]", HandleSkeleton, "ready");
		_locators["cave"] = origin => _manager?.GetNodeOrNull<CaveManager>("CaveManager")?.NearestEntrance(origin);
		_locators["camp"] = origin => _manager?.GetNodeOrNull<DungeonManager>("DungeonManager")?.NearestCamp(origin);
		RegisterCommand("locate", "USAGE_LOCATE", HandleLocate, new List<string>(_locators.Keys).ToArray());
		RegisterCommand("cavegraph", "cavegraph on|off", HandleCaveGraph, "on", "off");
		RegisterCommand("shownavigation", "shownavigation on|off", HandleNavigation, "on", "off");
		RegisterCommand("time", "time get | time set <0–2400>", HandleTime, "get", "set");
		RegisterCommand("attribute", "HELP_ATTRIBUTE", HandleAttribute, "list", "get", "add", "remove");
		RegisterCommand("effect", "HELP_EFFECT", HandleEffect, "list", "give", "clear");
		LoadHistory();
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
			if (usage != null) _hints.AddText(Tr(usage));
			return;
		}
		for (int i = 0; i < _suggestions.Count; i++)
		{
			_hints.PushColor(i == _selected ? Colors.Gold : Colors.LightGray);
			_hints.AddText(i == _selected ? $"› {_suggestions[i]}\n" : $"  {_suggestions[i]}\n");
			_hints.Pop();
		}
		_hints.AddText(Tr("COMPLETE_HINT"));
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
		if (file == null) { Write(Tr("HISTORY_FAILED")); return; }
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
			Write(L10n.Format("UNKNOWN_COMMAND", tokens[0]));
			_input.GrabFocus();
			return;
		}
		string[] args = new string[tokens.Length - 1];
		Array.Copy(tokens, 1, args, 0, args.Length);
		try { entry.Handler(args); }
		catch (Exception exception) { Write(L10n.Format("COMMAND_ERROR", exception.Message)); }
		_input.GrabFocus();
	}

	private void HandleSkeleton(string[] args)
	{
		if (_manager == null || !Multiplayer.IsServer()) { Write("Только для хоста"); return; }
		if (args is not ([] or ["ready"])) { Write("skeleton [ready]"); return; }
		var point = _player.GlobalPosition - _player.GlobalBasis.Z * 2;
		point.Y = _manager.TerrainGenerator.Call("get_mob_floor", point).AsSingle() + 0.1f;
		var scene = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn");
		var spawner = _manager.GetNode<EntitySpawnerManager>("EntitySpawnerManager");
		if (!point.IsFinite() || spawner.CreateMob(scene, point) is not EnemySkeleton skeleton)
		{
			Write("Нет места для скелета");
			return;
		}
		if (args is ["ready"])
		{
			// Enough for the 18-piece hut plus the pocket hammer recipe.
			skeleton.Inventory.Add(GD.Load<Item>("res://inventory/items/wood.tres"), 21);
			skeleton.Inventory.Add(GD.Load<Item>("res://inventory/items/stick.tres"), 2);
			InventoryService.Instance.Publish();
		}
		Write("Скелет рядом. Нажмите E, выберите поручение колёсиком и подтвердите E.");
	}

	private void HandleGive(string[] args)
	{
		int count = 1;
		if (args.Length is < 1 or > 2 || !NetworkManager.GiveItems.ContainsKey(args[0]) ||
			(args.Length == 2 && (!int.TryParse(args[1], out count) || count <= 0)))
		{
			Write(L10n.Format("HELP_GIVE", string.Join(", ", NetworkManager.GiveItems.Keys)));
			return;
		}
		if (_manager == null) { Write(Tr("WORLD_OFFLINE")); return; }
		_manager.RequestConsoleGive(args[0], count);
	}

	private void HandleTime(string[] args)
	{
		if (_manager == null) { Write(Tr("WORLD_OFFLINE")); return; }
		if (args is ["set", var value] && int.TryParse(value, out int seconds)
			&& seconds is >= 0 and <= EnviromentManager.DayLength)
		{
			if (!_manager.Clock.SetTime(seconds))
			{
				Write(Tr("TIME_HOST"));
				return;
			}
		}
		else if (args is not ["get"])
		{
			Write(Tr("HELP_TIME"));
			return;
		}
		Write(L10n.Format("TIME_VALUE", (int)_manager.Clock.Seconds));
	}

	private void HandleLocate(string[] args)
	{
		if (args.Length != 1 || !_locators.TryGetValue(args[0], out var locate))
		{
			Write(L10n.Format("HELP_LOCATE", string.Join(", ", _locators.Keys)));
			return;
		}
		var origin = _player.GlobalPosition;
		if (locate(origin) is not Vector3 point)
		{
			Write(L10n.Format("NOT_FOUND", args[0]));
			return;
		}
		float distance = (point - origin).Slide(Vector3.Up).Length();
		Write(L10n.Format("LOCATION", args[0], point.X, point.Y, point.Z, distance));
	}

	private void HandleNoClip(string[] args)
	{
		if (args is not ["on" or "off" or "of"]) { Write(Tr("HELP_NOCLIP")); return; }
		_player.SetNoClip(args[0] == "on");
		Write(Tr(_player.NoClip ? "NOCLIP_ON" : "NOCLIP_OFF"));
	}

	private void HandleNavigation(string[] args)
	{
		if (args is not ["on" or "off"]) { Write(Tr("HELP_NAVIGATION")); return; }
		if (!Multiplayer.IsServer()) { Write(Tr("NAVIGATION_HOST")); return; }
		var navigation = _manager?.GetNodeOrNull<Node3D>("WorldNavigation");
		if (navigation == null) { Write(Tr("WORLD_OFFLINE")); return; }
		bool enabled = args[0] == "on";
		navigation.Call("show_navigation", enabled);
		Write(Tr(enabled ? "NAVIGATION_ON" : "NAVIGATION_OFF"));
	}

	private void HandleCaveGraph(string[] args)
	{
		var caves = _manager?.GetNodeOrNull<CaveManager>("CaveManager");
		if (caves == null) { Write(Tr("CAVES_OFFLINE")); return; }
		if (args is not ["on" or "off"]) { Write(Tr("HELP_GRAPH")); return; }
		caves.ShowGraphs(args[0] == "on");
		Write(Tr(caves.DebugGraph ? "GRAPH_ON" : "GRAPH_OFF"));
	}

	private void HandleTeleport(string[] args)
	{
		if (args.Length > 4) { Write(Tr("HELP_TP")); return; }
		string nickname = "me";
		int start = 0;
		if (args.Length > 0 && !LooksLikeCoordinate(args[0])) { nickname = args[0]; start = 1; }
		if (args.Length - start > 3) { Write(Tr("HELP_TP")); return; }

		string[] coordinates = { "~", "~", "~" };
		for (int i = start; i < args.Length; i++)
		{
			if (!TryParseCoordinate(args[i], out _, out _))
			{
				Write(L10n.Format("COORD_INVALID", args[i]));
				return;
			}
			coordinates[i - start] = args[i];
		}
		if (_manager == null) { Write(Tr("NETWORK_OFFLINE")); return; }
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
