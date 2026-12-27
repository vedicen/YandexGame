using Godot;

public partial class ResourceBar : Control
{
    [Export] public string FillColor { get; set; } = "health";
    private float _filled;
    private float _preview;
    private int _segments = 1;

    public void UpdateBar(float value, float maximum, float recovery, int segments = 1)
    {
        if (maximum <= 0) return;
        float filled = Mathf.Clamp(value / maximum, 0, 1);
        float preview = Mathf.Clamp((value + recovery) / maximum, filled, 1);
        if (_filled == filled && _preview == preview && _segments == segments) return;
        _filled = filled;
        _preview = preview;
        _segments = segments;
        QueueRedraw();
    }

    public override void _Draw()
    {
        const string style = "ResourceBar";
        DrawStyleBox(GetThemeStylebox("track", style), new Rect2(Vector2.Zero, Size));
        float inset = GetThemeConstant("inset", style);
        float gap = GetThemeConstant("gap", style);
        float width = Size.X - inset * 2;
        float height = Size.Y - inset * 2;
        float segment = (width - gap * (_segments - 1)) / _segments;
        Color fill = GetThemeColor(FillColor, style);
        Color preview = GetThemeColor("recovery", style);
        Color divider = GetThemeColor("divider", style);
        for (int i = 0; i < _segments; i++)
        {
            float x = inset + i * (segment + gap);
            float ready = segment * Mathf.Clamp(_filled * _segments - i, 0, 1);
            float next = segment * Mathf.Clamp(_preview * _segments - i, 0, 1);
            if (i > 0) DrawRect(new Rect2(x - gap, inset, gap, height), divider);
            if (ready > 0) DrawRect(new Rect2(x, inset, ready, height), fill);
            if (next > ready) DrawRect(new Rect2(x + ready, inset, next - ready, height), preview);
        }
    }
}
