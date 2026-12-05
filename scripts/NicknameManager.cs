using Godot;
using System;
using System.Globalization;
using System.Linq;
using System.Text;

public static class NicknameManager
{
    public const int MaxLength = 24;
    private const string ConfigPath = "user://nickname.cfg";
    private const string ConfigSection = "nickname";
    private const string NicknameKey = "name";
    private const string DeviceIdKey = "device_id";

    public static string CurrentNickname { get; private set; } = "";

    public static string LoadOrCreate()
    {
        var config = new ConfigFile();
        Error error = config.Load(ConfigPath);

        string deviceId = error == Error.Ok
            ? (string)config.GetValue(ConfigSection, DeviceIdKey, "")
            : "";

        if (!IsValidDeviceId(deviceId))
        {
            deviceId = GetDeviceId();
            config.SetValue(ConfigSection, DeviceIdKey, deviceId);
        }

        string nickname = error == Error.Ok
            ? (string)config.GetValue(ConfigSection, NicknameKey, "")
            : "";

        if (!IsValidNickname(nickname))
            nickname = GenerateNickname(deviceId);

        CurrentNickname = nickname;
        config.SetValue(ConfigSection, NicknameKey, nickname);
        config.Save(ConfigPath);
        return nickname;
    }

    public static bool TrySetNickname(string input, out string nickname)
    {
        nickname = Normalize(input);
        if (!IsValidNickname(nickname))
            return false;

        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue(ConfigSection, NicknameKey, nickname);
        config.Save(ConfigPath);
        CurrentNickname = nickname;
        return true;
    }

    public static bool IsValidNickname(string nickname)
    {
        string normalized = Normalize(nickname);
        return !string.IsNullOrEmpty(normalized) &&
               normalized.Length <= MaxLength &&
               normalized.All(character => !char.IsControl(character));
    }

    public static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "";

        string result = input.Trim();
        if (result.Length > MaxLength)
            result = result[..MaxLength];

        return result;
    }

    private static string GenerateNickname(string deviceId)
    {
        string hash = GenerateStableHash(deviceId);
        return $"Player_{hash[..6].ToUpperInvariant()}";
    }

    private static string GenerateStableHash(string input)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (byte value in Encoding.UTF8.GetBytes(input))
                hash = (hash ^ value) * 16777619;
            return hash.ToString("X8", CultureInfo.InvariantCulture);
        }
    }

    private static string GetDeviceId()
    {
        string uniqueId = OS.GetUniqueId();
        if (!IsValidDeviceId(uniqueId))
            uniqueId = Guid.NewGuid().ToString("N");
        return uniqueId;
    }

    private static bool IsValidDeviceId(string deviceId)
    {
        return !string.IsNullOrWhiteSpace(deviceId) && deviceId.Length <= 128 &&
               deviceId.All(character => !char.IsControl(character));
    }
}
