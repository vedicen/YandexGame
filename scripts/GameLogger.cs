using System;
using System.Diagnostics;
using Godot;

public static class GameLogger
{
    public enum Level
    {
        Debug,
        Info,
        Warning,
        Error
    }

    public static bool DebugEnabled { get; set; } = OS.IsDebugBuild();

    [Conditional("DEBUG")]
    public static void Debug(string category, string message)
    {
        if (DebugEnabled)
            GD.Print($"[DEBUG][{NormalizeCategory(category)}] {message}");
    }

    public static void Info(string category, string message)
    {
        GD.Print($"[INFO][{NormalizeCategory(category)}] {message}");
    }

    public static void Warning(string category, string message)
    {
        GD.PushWarning($"[{NormalizeCategory(category)}] {message}");
    }

    public static void Error(string category, string message)
    {
        GD.PushError($"[{NormalizeCategory(category)}] {message}");
    }

    public static void Log(Level level, string category, string message)
    {
        switch (level)
        {
            case Level.Debug:
                Debug(category, message);
                break;
            case Level.Info:
                Info(category, message);
                break;
            case Level.Warning:
                Warning(category, message);
                break;
            case Level.Error:
                Error(category, message);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(level), level, null);
        }
    }

    private static string NormalizeCategory(string category)
    {
        return string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
    }
}
