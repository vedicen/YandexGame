using Godot;

public partial class SettingsMenu : Control
{
    [Signal] public delegate void ClosedEventHandler();
    private HSlider _drawDistance;
    private Label _drawDistanceValue;
    private OptionButton _rendererOption;
    private Label _rendererStatus;
    private bool _rendererChanged;
    private Button _restartButton;
    private bool _drawDistanceDragging;
    private SpinBox _autosaveMinutes;

    public override void _Ready()
    {
        _drawDistance = GetNode<HSlider>("Center/Panel/Margin/Content/Tabs/Графика/DrawDistance");
        _drawDistanceValue = GetNode<Label>("Center/Panel/Margin/Content/Tabs/Графика/DrawDistanceRow/DrawDistanceValue");
        _rendererOption = GetNode<OptionButton>("Center/Panel/Margin/Content/Tabs/Графика/RendererRow/RendererOption");
        _rendererStatus = GetNode<Label>("Center/Panel/Margin/Content/Tabs/Графика/RendererStatus");
        _restartButton = GetNode<Button>("Center/Panel/Margin/Content/Tabs/Графика/RestartButton");

        var auto = GraphicsSettings.RenderingMethod.Auto;
        _rendererOption.AddItem(GraphicsSettings.GetRendererName(auto), (int)auto);
        foreach (var method in System.Enum.GetValues<GraphicsSettings.RenderingMethod>())
            if (method != GraphicsSettings.RenderingMethod.Auto && GraphicsSettings.IsAvailable(method))
                _rendererOption.AddItem(GraphicsSettings.GetRendererName(method), (int)method);
        var renderer = GraphicsSettings.Renderer;
        _rendererOption.Select(_rendererOption.GetItemIndex((int)renderer));
        _rendererChanged = renderer != GraphicsSettings.StartupRenderer;
        _rendererOption.ItemSelected += OnRendererSelected;
        UpdateRendererStatus();
        _restartButton.Pressed += RestartGame;
        _drawDistance.MinValue = GraphicsSettings.MinChunks;
        _drawDistance.MaxValue = GraphicsSettings.MaxChunks;
        _drawDistance.Value = GraphicsSettings.DrawDistanceChunks;
        _drawDistance.ValueChanged += OnDrawDistanceChanged;
        _drawDistance.DragStarted += OnDrawDistanceDragStarted;
        _drawDistance.DragEnded += OnDrawDistanceDragEnded;
        OnDrawDistanceChanged(_drawDistance.Value);
        var fog = GetNode<CheckButton>("Center/Panel/Margin/Content/Tabs/Графика/Fog");
        fog.ButtonPressed = GraphicsSettings.FogEnabled;
        fog.Toggled += enabled => GraphicsSettings.FogEnabled = enabled;

        var game = GetNode<Control>("Center/Panel/Margin/Content/Tabs/Игра");
        var autosave = game.GetNode<CheckButton>("Autosave");
        var row = game.GetNode<Control>("IntervalRow");
        _autosaveMinutes = row.GetNode<SpinBox>("Minutes");
        _autosaveMinutes.MaxValue = AutosaveSettings.MaxMinutes;
        _autosaveMinutes.Value = AutosaveSettings.Current.Minutes;
        autosave.ButtonPressed = row.Visible = AutosaveSettings.Current.Enabled;
        autosave.Toggled += enabled =>
        {
            row.Visible = enabled;
            new AutosaveSettings(enabled, (int)_autosaveMinutes.Value).Save();
        };
        _autosaveMinutes.ValueChanged += value =>
            new AutosaveSettings(autosave.ButtonPressed, (int)value).Save();
        GetNode<Button>("Center/Panel/Margin/Content/BackButton").Pressed += Close;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Keycode: Key.Escape })
            return;

        GetViewport().SetInputAsHandled();
        Close();
    }

    public void CloseFromOwner() => Close();

    private void Close()
    {
        _autosaveMinutes.Apply();
        EmitSignal(SignalName.Closed);
        QueueFree();
    }

    private void OnDrawDistanceChanged(double value)
    {
        int chunks = Mathf.Clamp((int)value, GraphicsSettings.MinChunks, GraphicsSettings.MaxChunks);
        _drawDistanceValue.Text = chunks.ToString();
        if (!_drawDistanceDragging)
            GraphicsSettings.DrawDistanceChunks = chunks;
    }

    private void OnDrawDistanceDragStarted() => _drawDistanceDragging = true;

    private void OnDrawDistanceDragEnded(bool _)
    {
        _drawDistanceDragging = false;
        int chunks = Mathf.Clamp((int)_drawDistance.Value, GraphicsSettings.MinChunks, GraphicsSettings.MaxChunks);
        GraphicsSettings.DrawDistanceChunks = chunks;
    }

    private void OnRendererSelected(long index)
    {
        var method = (GraphicsSettings.RenderingMethod)_rendererOption.GetItemId((int)index);
        if (GraphicsSettings.SaveRenderer(method) != Error.Ok)
        {
            _rendererOption.Select(_rendererOption.GetItemIndex((int)GraphicsSettings.Renderer));
            _rendererStatus.Text = "Не удалось сохранить графический API.";
            return;
        }
        _rendererChanged = method != GraphicsSettings.StartupRenderer;
        UpdateRendererStatus();
    }

    private void UpdateRendererStatus()
    {
        if (_rendererStatus == null) return;
        _rendererStatus.Text = $"Сейчас: {GraphicsSettings.ActiveRendererName}.";
        if (_rendererChanged)
            _rendererStatus.Text += " Для применения перезапустите игру. Мир хоста будет сохранён.";
        else if (GraphicsSettings.StartupRenderer == GraphicsSettings.RenderingMethod.Auto)
            _rendererStatus.Text += " Игра выбирает совместимый API при запуске.";
        _restartButton?.SetDisabled(!_rendererChanged);
    }

    private async void RestartGame()
    {
        _restartButton.Disabled = true;
        _rendererStatus.Text = "Перезапуск игры…";
        if (GetTree().CurrentScene is NetworkManager manager &&
            Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer() &&
            WorldSaveStore.ActiveSlot > 0)
        {
            _rendererStatus.Text = "Сохранение мира…";
            Hide();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!await manager.SaveActiveWorld())
            {
                Show();
                _rendererStatus.Text = "Не удалось сохранить мир; перезапуск отменён.";
                _restartButton.Disabled = false;
                return;
            }
        }

        long processId = GraphicsSettings.RestartGame(GetTree());
        if (processId <= 0)
        {
            Show();
            _rendererStatus.Text = "Не удалось запустить новую копию игры. Закройте её и запустите снова вручную.";
            _restartButton.Disabled = false;
            return;
        }
        _rendererStatus.Text = "Перезапуск игры…";
    }
}
