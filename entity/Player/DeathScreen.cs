using Godot;
using System;

public partial class DeathScreen : CanvasLayer
{
    private const int MessageDelay = 2;
    private const int Countdown = Player.RespawnDelay - MessageDelay;
    private const int Blackout = 2;
    [Export] public Color FinalTextColor { get; set; } = new("ad65ff");
    [Export(PropertyHint.Range, "0.1,1,0.01")] public float TitleWidth { get; set; } = 0.5f;
    public event Action BlackedOut;
    public event Action RespawnRequested;
    private Control _instant;
    private ProgressBar _bar;
    private Label _health;
    private Tween _reveal;
    private Tween _timeline;
    private string _prefix;

    public override void _Ready()
    {
        var veil = GetNode<ColorRect>("Veil");
        var title = GetNode<Label>("Veil/Title");
        var counter = GetNode<Label>("Veil/Countdown");
        _instant = veil.GetNode<Control>("Instant");
        _bar = _instant.GetNode<ProgressBar>("Bar");
        _health = _instant.GetNode<Label>("Health");
        var hint = _instant.GetNode<Label>("Hint");
        _prefix = counter.Text;
        void Resize()
        {
            float measured = title.GetThemeFont("font").GetStringSize(Tr(title.Text), fontSize: 100).X;
            float target = 100 * TitleWidth * veil.Size.X / Mathf.Max(1, measured);
            int size = Mathf.Max(1, Mathf.RoundToInt(Mathf.Min(target, veil.Size.Y * 0.12f)));
            title.AddThemeFontSizeOverride("font_size", size);
            counter.AddThemeFontSizeOverride("font_size", Mathf.Max(14, size / 2));
            float width = hint.GetThemeFont("font").GetStringSize(Tr(hint.Text), fontSize: 100).X;
            int hintSize = Mathf.Clamp((int)Mathf.Min(size * 0.36f, 85 * veil.Size.X / Mathf.Max(width, 1)), 12, 32);
            hint.AddThemeFontSizeOverride("font_size", hintSize);
            _health.AddThemeFontSizeOverride("font_size", hintSize);
        }
        veil.Resized += Resize;
        VisibilityChanged += Resize;
        Resize();
        Reset();
    }

    public void Play()
    {
        Show();
        SetProcessInput(true);
        _timeline.Play();
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (!_instant.Visible)
        {
            _instant.Show();
            _instant.Modulate = Colors.Transparent;
            _reveal = CreateTween();
            _reveal.TweenProperty(_instant, "modulate", Colors.White, 0.18);
            SetProcess(true);
        }
        else if (key.Keycode == Key.Space || key.PhysicalKeycode == Key.Space)
        {
            SetProcessInput(false);
            GetViewport().SetInputAsHandled();
            RespawnRequested?.Invoke();
        }
    }

    public override void _Process(double delta)
    {
        float percent = 100f * Player.RespawnFraction(_timeline.GetTotalElapsedTime());
        if ((int)_bar.Value != (int)percent) _health.Text = $"{(int)percent}% HP";
        _bar.Value = percent;
    }

    public void Reset()
    {
        Hide();
        SetProcessInput(false);
        SetProcess(false);
        _reveal?.Kill();
        _instant.Hide();
        _timeline?.Kill();
        var veil = GetNode<ColorRect>("Veil");
        var title = GetNode<Label>("Veil/Title");
        var counter = GetNode<Label>("Veil/Countdown");
        veil.Color = new Color(veil.Color, 0f);
        title.Modulate = counter.Modulate = Colors.White;
        counter.Hide();
        var tween = _timeline = CreateTween();
        tween.Pause();
        tween.TweenInterval(MessageDelay);
        tween.TweenCallback(Callable.From(counter.Show));
        tween.SetEase(Tween.EaseType.InOut).SetTrans(Tween.TransitionType.Sine);
        tween.TweenProperty(veil, "color:a", 1f, Countdown - Blackout);
        tween.Parallel().TweenProperty(title, "modulate", FinalTextColor, Countdown - Blackout);
        tween.Parallel().TweenProperty(counter, "modulate", FinalTextColor, Countdown - Blackout);
        tween.Parallel().TweenCallback(Callable.From(() => BlackedOut?.Invoke())).SetDelay(Countdown - Blackout);
        for (int i = Countdown; i > 0; i--)
        {
            int seconds = i;
            tween.Parallel().TweenCallback(Callable.From(() => counter.Text = $"{Tr(_prefix)} {seconds}")).SetDelay(Countdown - i);
        }
    }
}
