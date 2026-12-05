using Godot;

public partial class MainMenu : Control
{
    private Button _hostButton;
    private Button _joinButton;
    private LineEdit _nicknameEdit;

    public override void _Ready()
    {
        _hostButton = GetNode<Button>("CenterContainer/VBoxContainer/CreateGameButton");
        _joinButton = GetNode<Button>("CenterContainer/VBoxContainer/JoinGameButton");
        _nicknameEdit = GetNodeOrNull<LineEdit>("CenterContainer/VBoxContainer/NicknameEdit");

        _hostButton.Pressed += OnHostPressed;
        _joinButton.Pressed += OnJoinPressed;
        if (_nicknameEdit != null)
        {
            _nicknameEdit.Text = NicknameService.GetLocalNickname();
            _nicknameEdit.TextChanged += OnNicknameChanged;
            _nicknameEdit.TextSubmitted += OnNicknameSubmitted;
        }
    }

    private void OnNicknameChanged(string text)
    {
        string nickname = NicknameService.NormalizeNickname(text);
        if (nickname != text)
            _nicknameEdit.Text = nickname;
    }

    private void OnNicknameSubmitted(string text)
    {
        NicknameService.SaveLocalNickname(text);
        _nicknameEdit.Text = NicknameService.GetLocalNickname();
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
        if (_nicknameEdit != null)
            NicknameService.SaveLocalNickname(_nicknameEdit.Text);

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
