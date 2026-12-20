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
    private Tween _timeline;
    private string _prefix;

    public override void _Ready()
    {
        var veil = GetNode<ColorRect>("Veil");
        var title = GetNode<Label>("Veil/Title");
        var counter = GetNode<Label>("Veil/Countdown");
        _prefix = counter.Text;
        void Resize()
        {
            float measured = title.GetThemeFont("font").GetStringSize(Tr(title.Text), fontSize: 100).X;
            float target = 100 * TitleWidth * veil.Size.X / Mathf.Max(1, measured);
            int size = Mathf.Max(1, Mathf.RoundToInt(Mathf.Min(target, veil.Size.Y * 0.12f)));
            title.AddThemeFontSizeOverride("font_size", size);
            counter.AddThemeFontSizeOverride("font_size", Mathf.Max(14, size / 2));
        }
        veil.Resized += Resize;
        VisibilityChanged += Resize;
        Resize();
        Reset();
    }

    public void Play()
    {
        Show();
        _timeline.Play();
    }

    public void Reset()
    {
        Hide();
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
