using Godot;
using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public static class NicknameService
{
    public const int MaxLength = 24;
    private const string ConfigPath = "user://nickname.cfg";
    private static readonly Regex InvalidCharacters = new(@"[^\p{L}\p{N}_ -]");

    public static string NormalizeNickname(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return "";

        string normalized = nickname.Trim();
        normalized = InvalidCharacters.Replace(normalized, "");
        normalized = normalized.Trim();
        if (normalized.Length > MaxLength)
            normalized = normalized[..MaxLength];
        return normalized;
    }

    public static bool IsValidNickname(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return false;
        string normalized = NormalizeNickname(nickname);
        return normalized.Length > 0 && normalized == nickname.Trim();
    }

    public static string GetLocalNickname()
    {
        var config = new ConfigFile();
        if (config.Load(ConfigPath) == Error.Ok)
        {
            string saved = config.GetValue("player", "nickname", "").ToString();
            if (IsValidNickname(saved))
                return saved;
        }

        string nickname = $"Player_{GetDeviceId().Substring(0, 6).ToUpperInvariant()}";
        SaveLocalNickname(nickname);
        return nickname;
    }

    public static void SaveLocalNickname(string nickname)
    {
        string normalized = NormalizeNickname(nickname);
        if (string.IsNullOrEmpty(normalized))
            normalized = $"Player_{GetDeviceId().Substring(0, 6).ToUpperInvariant()}";

        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue("player", "nickname", normalized);
        config.SetValue("device", "device_id", GetDeviceId());
        config.Save(ConfigPath);
    }

    public static string GetDeviceId()
    {
        var config = new ConfigFile();
        if (config.Load(ConfigPath) == Error.Ok)
        {
            string saved = config.GetValue("device", "device_id", "").ToString();
            if (!string.IsNullOrEmpty(saved))
                return saved;
        }

        string osId = OS.GetUniqueId();
        if (string.IsNullOrWhiteSpace(osId))
            osId = Guid.NewGuid().ToString("N");

        string deviceId;
        using (SHA256 sha = SHA256.Create())
            deviceId = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(osId)));
        deviceId = deviceId[..32];
        return deviceId;
    }
}
