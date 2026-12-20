using Godot;

public static class L10n
{
    private const string SettingsPath = "user://settings.cfg";

    public static void Initialize()
    {
        using var config = new ConfigFile();
        config.Load(SettingsPath);
        string locale = config.GetValue("game", "language", "").AsString();
        if (locale is not ("ru" or "en"))
            locale = OS.GetLocaleLanguage() == "ru" ? "ru" : "en";
        TranslationServer.SetLocale(locale);
    }

    public static bool SetLanguage(string locale)
    {
        using var config = new ConfigFile();
        Error error = config.Load(SettingsPath);
        if (error is not (Error.Ok or Error.FileNotFound))
            return false;
        config.SetValue("game", "language", locale);
        if (config.Save(SettingsPath) != Error.Ok)
            return false;
        TranslationServer.SetLocale(locale);
        return true;
    }

    public static string Text(string key) =>
        string.IsNullOrEmpty(key) ? "" : TranslationServer.Translate(key).ToString();

    public static string Format(string key, params object[] args) =>
        string.Format(Text(key), args);
}
