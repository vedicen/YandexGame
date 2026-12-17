using Godot;

public readonly record struct AutosaveSettings(bool Enabled, int Minutes)
{
    private const string Path = "user://settings.cfg";
    public const int MaxMinutes = 120;
    public static AutosaveSettings Current { get; private set; } = Load();

    private static AutosaveSettings Load()
    {
        using var config = new ConfigFile();
        config.Load(Path);
        return new((bool)config.GetValue("game", "autosave", true),
            Mathf.Clamp((int)config.GetValue("game", "autosave_minutes", 2), 1, MaxMinutes));
    }

    public void Save()
    {
        using var config = new ConfigFile();
        config.Load(Path);
        config.SetValue("game", "autosave", Enabled);
        config.SetValue("game", "autosave_minutes", Minutes);
        if (config.Save(Path) != Error.Ok)
            GameLogger.Error("Settings", "Не удалось записать настройки автосохранения.");
        Current = this;
    }
}
