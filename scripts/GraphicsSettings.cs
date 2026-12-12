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
    private const string RenderingMethodKey = "rendering_method";
    public static event Action<int> DrawDistanceChanged;

    public enum RenderingMethod
    {
        Vulkan,
        Direct3D12,
        Mobile,
        Compatibility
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

    public static RenderingMethod Renderer
    {
        get
        {
            var config = new ConfigFile();
            config.Load(ConfigPath);
            int value = (int)config.GetValue(Section, RenderingMethodKey, (int)RenderingMethod.Vulkan);
            return System.Enum.IsDefined(typeof(RenderingMethod), value)
                ? (RenderingMethod)value
                : RenderingMethod.Vulkan;
        }
        set
        {
            if (Renderer == value) return;
            var config = new ConfigFile();
            config.Load(ConfigPath);
            config.SetValue(Section, RenderingMethodKey, (int)value);
            config.Save(ConfigPath);
        }
    }

    public static string GetRenderingMethodArgument(RenderingMethod method) => method switch
    {
        RenderingMethod.Mobile => "mobile",
        RenderingMethod.Compatibility => "gl_compatibility",
        _ => "forward_plus"
    };

    public static string GetRenderingDriverArgument(RenderingMethod method) => method switch
    {
        RenderingMethod.Vulkan or RenderingMethod.Mobile => "vulkan",
        RenderingMethod.Direct3D12 => "d3d12",
        _ => "opengl3"
    };

    public static string GetRendererName(RenderingMethod method) => method switch
    {
        RenderingMethod.Vulkan => "Vulkan (Forward+)",
        RenderingMethod.Direct3D12 => "Direct3D 12 (Forward+)",
        RenderingMethod.Mobile => "Mobile (Vulkan)",
        RenderingMethod.Compatibility => "Compatibility (OpenGL)",
        _ => "Vulkan (Forward+)"
    };

    public static long RestartGame(SceneTree tree)
    {
        string executable = OS.GetExecutablePath();
        string[] currentArgs = OS.GetCmdlineUserArgs();
        var args = new List<string>();
        for (int i = 0; i < currentArgs.Length; i++)
        {
            if (currentArgs[i] == "--rendering-method" || currentArgs[i] == "--rendering-driver")
            {
                i++;
                continue;
            }
            args.Add(currentArgs[i]);
        }
        args.Add("--rendering-method");
        args.Add(GetRenderingMethodArgument(Renderer));
        args.Add("--rendering-driver");
        args.Add(GetRenderingDriverArgument(Renderer));
        long processId = OS.CreateProcess(executable, args.ToArray());
        if (processId > 0)
            tree.Quit();
        return processId;
    }
}
