using Godot;

public static class AudioSettings
{
    private const string Path = "user://settings.cfg";

    public static void Load()
    {
        using var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok) return;
        for (int i = 0; i < AudioServer.BusCount; i++)
        {
            string name = AudioServer.GetBusName(i);
            if (config.HasSectionKey("audio", name))
                Apply(i, (int)config.GetValue("audio", name));
        }
    }

    public static int Percent(int bus) => AudioServer.IsBusMute(bus) ? 0
        : Mathf.RoundToInt(AudioServer.GetBusVolumeLinear(bus) * 100f);

    public static void Apply(int bus, int percent)
    {
        AudioServer.SetBusMute(bus, percent <= 0);
        if (percent > 0)
            AudioServer.SetBusVolumeLinear(bus, Mathf.Min(percent, 100) / 100f);
    }

    public static void Save(int bus)
    {
        using var config = new ConfigFile();
        config.Load(Path);
        config.SetValue("audio", AudioServer.GetBusName(bus), Percent(bus));
        if (config.Save(Path) != Error.Ok)
            GameLogger.Error("Settings", "Не удалось сохранить громкость.");
    }
}
