using Godot;

public partial class MainMenu : Control
{
    private Button _hostButton;
    private Button _joinButton;
    private LineEdit _nicknameField;
    private Label _statusLabel;

    public override void _Ready()
    {
        _hostButton = GetNode<Button>("CenterContainer/VBoxContainer/CreateGameButton");
        _joinButton = GetNode<Button>("CenterContainer/VBoxContainer/JoinGameButton");
        _nicknameField = GetNodeOrNull<LineEdit>("CenterContainer/VBoxContainer/NicknameField");
        _statusLabel = GetNodeOrNull<Label>("CenterContainer/VBoxContainer/StatusLabel");

        string nickname = NicknameManager.LoadOrCreate();
        if (_nicknameField != null)
        {
            _nicknameField.MaxLength = NicknameManager.MaxLength;
            _nicknameField.Text = nickname;
            _nicknameField.TextChanged += OnNicknameChanged;
        }

        _hostButton.Pressed += OnHostPressed;
        _joinButton.Pressed += OnJoinPressed;
    }

    private void OnNicknameChanged(string value)
    {
        string nickname = NicknameManager.Normalize(value);
        if (!NicknameManager.IsValidNickname(nickname))
        {
            if (_statusLabel != null)
                _statusLabel.Text = "Введите корректный никнейм.";
            return;
        }

        NicknameManager.TrySetNickname(nickname, out _);
        if (_statusLabel != null)
            _statusLabel.Text = "";
    }

    private void OnHostPressed()
    {
        StartGame(true);
    }

    private void OnJoinPressed()
    {
        StartGame(false);
    }

    private void StartGame(bool host)
    {
        if (_nicknameField != null &&
            !NicknameManager.TrySetNickname(_nicknameField.Text, out _))
        {
            if (_statusLabel != null)
                _statusLabel.Text = "Введите корректный никнейм.";
            return;
        }

        var scene = ResourceLoader.Load<PackedScene>("res://scenes/base_scene.tscn");
        if (scene == null)
        {
            GD.PrintErr("Не найдена сцена base_scene.tscn");
            return;
        }

        var instance = scene.Instantiate<Node>();
        GetTree().Root.AddChild(instance);

        if (instance is NetworkManager networkManager)
        {
            if (host)
            {
                networkManager.HostGame();
            }
            else
            {
                networkManager.JoinGame("127.0.0.1");
            }
        }
        else
        {
            GD.PrintErr("Корневой узел сцены не является NetworkManager.");
        }

        QueueFree();
    }
}
