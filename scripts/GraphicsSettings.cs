using Godot;
using System;

public static class GraphicsSettings
{
    public const int MinChunks = 2;
    public const int MaxChunks = 16;
    private const string ConfigPath = "user://settings.cfg";
    private const string Section = "graphics";
    private const string DrawDistanceKey = "draw_distance_chunks";
    public static event Action<int> DrawDistanceChanged;

    public static int DrawDistanceChunks
    {
        get
        {
            var config = new ConfigFile();
            config.Load(ConfigPath);
            return Mathf.Clamp((int)config.GetValue(Section, DrawDistanceKey, 10), MinChunks, MaxChunks);
        }
        set
        {
            int clamped = Mathf.Clamp(value, MinChunks, MaxChunks);
            if (DrawDistanceChunks == clamped) return;
            var config = new ConfigFile();
            config.Load(ConfigPath);
            config.SetValue(Section, DrawDistanceKey, clamped);
            config.Save(ConfigPath);
            DrawDistanceChanged?.Invoke(clamped);
        }
    }
}
