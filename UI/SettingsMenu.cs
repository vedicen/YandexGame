using Godot;

public partial class SettingsMenu : Control
{
    [Signal] public delegate void ClosedEventHandler();
    private HSlider _drawDistance;
    private Label _drawDistanceValue;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.78f), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(shade);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(700, 420),
            Size = new Vector2(700, 420), Position = new Vector2(-350, -210) };
        panel.SetAnchorsPreset(LayoutPreset.Center);
        AddChild(panel);

        var layout = new VBoxContainer { Theme = GetTree().Root.Theme };
        layout.AddThemeConstantOverride("separation", 20);
        panel.AddChild(layout);

        var title = new Label { Text = "Настройки", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 32);
        layout.AddChild(title);

        var tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        layout.AddChild(tabs);
        var graphics = new VBoxContainer { Name = "Графика" };
        graphics.AddThemeConstantOverride("separation", 14);
        tabs.AddChild(graphics);

        var row = new HBoxContainer();
        graphics.AddChild(row);
        row.AddChild(new Label { Text = "Радиус прорисовки (чанки)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _drawDistanceValue = new Label { CustomMinimumSize = new Vector2(48, 0), HorizontalAlignment = HorizontalAlignment.Right };
        row.AddChild(_drawDistanceValue);

        _drawDistance = new HSlider { MinValue = GraphicsSettings.MinChunks, MaxValue = GraphicsSettings.MaxChunks,
            Step = 1, Value = GraphicsSettings.DrawDistanceChunks, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _drawDistance.ValueChanged += OnDrawDistanceChanged;
        graphics.AddChild(_drawDistance);
        OnDrawDistanceChanged(_drawDistance.Value);

        var back = new Button { Text = "Назад", CustomMinimumSize = new Vector2(0, 44) };
        back.Pressed += Close;
        layout.AddChild(back);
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
        EmitSignal(SignalName.Closed);
        QueueFree();
    }

    private void OnDrawDistanceChanged(double value)
    {
        int chunks = Mathf.Clamp((int)value, GraphicsSettings.MinChunks, GraphicsSettings.MaxChunks);
        _drawDistanceValue.Text = chunks.ToString();
        GraphicsSettings.DrawDistanceChunks = chunks;
    }
}
