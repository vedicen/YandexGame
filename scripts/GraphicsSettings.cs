using Godot;
using System;
using System.Collections.Generic;

public static class GraphicsSettings
{
    public const int MinChunks = 1;
    public const int MaxChunks = 16;
    private const string ConfigPath = "user://settings.cfg";
    private const string Section = "graphics";
    private const string DrawDistanceKey = "draw_distance_chunks";
    private const string FogKey = "fog_enabled";
    private const string HideOutOfViewKey = "hide_out_of_view";
    private const string RenderingMethodKey = "rendering_method";
    private const string RendererPath = "user://renderer_override.cfg";
    public static event Action<int> DrawDistanceChanged;
    public static event Action<bool> FogChanged;
    public static event Action<bool> VolumetricCloudsChanged;
    public static event Action<bool> HideOutOfViewChanged;

    public static bool HideOutOfView
    {
        get
        {
            using var config = new ConfigFile();
            config.Load(ConfigPath);
            return (bool)config.GetValue(Section, HideOutOfViewKey, false);
        }
        set
        {
            using var config = new ConfigFile();
            config.Load(ConfigPath);
            config.SetValue(Section, HideOutOfViewKey, value);
            config.Save(ConfigPath);
            HideOutOfViewChanged?.Invoke(value);
        }
    }

    public static bool VolumetricClouds
    {
        get
        {
            using var config = new ConfigFile();
            config.Load(ConfigPath);
            return (bool)config.GetValue(Section, "volumetric_clouds", true);
        }
        set
        {
            using var config = new ConfigFile();
            config.Load(ConfigPath);
            config.SetValue(Section, "volumetric_clouds", value);
            config.Save(ConfigPath);
            VolumetricCloudsChanged?.Invoke(value);
        }
    }

    public enum RenderingMethod
    {
        Auto = 4,
        Vulkan = 0,
        Direct3D12 = 1,
        Mobile = 2,
        Compatibility = 3,
        Direct3D11 = 5
    }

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

    public static bool FogEnabled
    {
        get
        {
            var config = new ConfigFile();
            config.Load(ConfigPath);
            return (bool)config.GetValue(Section, FogKey, true);
        }
        set
        {
            var config = new ConfigFile();
            config.Load(ConfigPath);
            config.SetValue(Section, FogKey, value);
            config.Save(ConfigPath);
            FogChanged?.Invoke(value);
        }
    }

    public static bool IsAvailable(RenderingMethod method) =>
        method is not (RenderingMethod.Direct3D11 or RenderingMethod.Direct3D12) || OS.HasFeature("windows");

    public static RenderingMethod StartupRenderer { get; } = FileAccess.FileExists(RendererPath)
        ? Renderer : RenderingMethod.Auto;

    public static RenderingMethod Renderer
    {
        get
        {
            var config = new ConfigFile();
            if (config.Load(RendererPath) != Error.Ok)
                config.Load(ConfigPath);
            var method = (RenderingMethod)(int)config.GetValue(Section, RenderingMethodKey, (int)RenderingMethod.Auto);
            return Enum.IsDefined(method) && IsAvailable(method) ? method : RenderingMethod.Auto;
        }
    }

    public static Error SaveRenderer(RenderingMethod value)
    {
        // Godot reads this file before creating the rendering device.
        var config = new ConfigFile();
        config.SetValue(Section, RenderingMethodKey, (int)value);
        if (value != RenderingMethod.Auto)
        {
            string method = GetRenderingMethodArgument(value);
            config.SetValue("rendering", "renderer/rendering_method", method);
            string backend = method == "gl_compatibility" ? "gl_compatibility" : "rendering_device";
            config.SetValue("rendering", $"{backend}/driver.windows", GetRenderingDriverArgument(value));
        }
        return config.Save(RendererPath);
    }

    private static string GetRenderingMethodArgument(RenderingMethod method) => method switch
    {
        RenderingMethod.Mobile => "mobile",
        RenderingMethod.Compatibility or RenderingMethod.Direct3D11 => "gl_compatibility",
        _ => "forward_plus"
    };

    private static string GetRenderingDriverArgument(RenderingMethod method) => method switch
    {
        RenderingMethod.Vulkan or RenderingMethod.Mobile => "vulkan",
        RenderingMethod.Direct3D12 => "d3d12",
        RenderingMethod.Direct3D11 => "opengl3_angle",
        _ => "opengl3"
    };

    public static string GetRendererName(RenderingMethod method) => method switch
    {
        RenderingMethod.Vulkan => "Vulkan (Forward+)",
        RenderingMethod.Direct3D12 => "Direct3D 12 (Forward+)",
        RenderingMethod.Mobile => "Mobile (Vulkan)",
        RenderingMethod.Compatibility => "Compatibility (OpenGL)",
        RenderingMethod.Direct3D11 => "DirectX 11 (ANGLE)",
        _ => "AUTO"
    };

    public static string ActiveRendererName => RenderingServer.GetCurrentRenderingDriverName() switch
    {
        "opengl3_angle" => GetRendererName(RenderingMethod.Direct3D11),
        "opengl3" => GetRendererName(RenderingMethod.Compatibility),
        "d3d12" => GetRendererName(RenderingMethod.Direct3D12),
        "vulkan" => GetRendererName(RenderingServer.GetCurrentRenderingMethod() == "mobile"
            ? RenderingMethod.Mobile : RenderingMethod.Vulkan),
        var driver => driver
    };

    public static long RestartGame(SceneTree tree)
    {
        string executable = OS.GetExecutablePath();
        var args = new List<string>();
        if (OS.HasFeature("editor"))
        {
            args.Add("--path");
            args.Add(ProjectSettings.GlobalizePath("res://"));
        }
        args.Add("--");
        args.AddRange(OS.GetCmdlineUserArgs());
        long processId = OS.CreateProcess(executable, args.ToArray());
        if (processId > 0)
            tree.Quit();
        return processId;
    }
}
