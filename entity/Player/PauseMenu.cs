using Godot;

public partial class PauseMenu : Control
{
    private Player _player;
    private bool _isHost;
    private bool _inputWasEnabled;

    public bool IsOpen => Visible;

    public void Configure(Player player, bool isHost)
    {
        _player = player;
        _isHost = isHost;
    }

    public override void _Ready()
    {
        GetNode<Button>("Sidebar/Margin/VBox/ContinueButton").Pressed += CloseMenu;
        GetNode<Button>("Sidebar/Margin/VBox/ExitButton").Text =
            _isHost ? "Сохранить и выйти" : "Выйти";
        Hide();
    }

    public void Toggle()
    {
        if (IsOpen)
            CloseMenu();
        else
            OpenMenu();
    }

    private void OpenMenu()
    {
        if (_player?.playerInputComponent == null)
            return;

        _inputWasEnabled = _player.playerInputComponent.IsInputEnabled;
        _player.playerInputComponent.SetInputEnabled(false);
        Show();
        GetNode<Button>("Sidebar/Margin/VBox/ContinueButton").GrabFocus();
    }

    private void CloseMenu()
    {
        Hide();
        if (GodotObject.IsInstanceValid(_player?.playerInputComponent))
            _player.playerInputComponent.SetInputEnabled(_inputWasEnabled);
    }
}
