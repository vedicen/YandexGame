using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

public partial class DebugOverlay : CanvasLayer
{
    private Player _player;
    private Camera3D _camera;
    private Node3D _model;
    private Label _transform, _physics, _hardware;
    private double _nextUpdate, _nextStats;
    private string _sceneStats, _biome;
    private readonly HashSet<string> _contacts = new();
    private Process _process;
    private double _previousCpu, _previousTime;
    private string _gpuPath;

    public void Configure(Player player, Camera3D camera)
    {
        _player = player;
        _camera = camera;
        _model = player.GetNode<Node3D>("Model");
    }

    public override void _Ready()
    {
        _transform = GetNode<Label>("%Transform");
        _physics = GetNode<Label>("%Physics");
        _hardware = GetNode<Label>("%Hardware");
        SetProcess(false);
    }

    public override void _Input(InputEvent ev)
    {
        if (ev is not InputEventKey { Pressed: true, Echo: false } key ||
            (key.Keycode != Key.F1 && key.PhysicalKeycode != Key.F1)) return;

        Visible = !Visible;
        SetProcess(Visible);
        GetViewport().SetInputAsHandled();
        if (!Visible) return;

        _process ??= Process.GetCurrentProcess();
        _gpuPath = FindGpuCounters();
        _previousTime = _nextStats = _nextUpdate = 0;
        Refresh();
    }

    public override void _ExitTree() => _process?.Dispose();

    public override void _Notification(int what)
    {
        if (what == NotificationTranslationChanged)
            _nextUpdate = _nextStats = 0;
    }

    public override void _Process(double delta) => Refresh();

    private void Refresh()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (now < _nextUpdate) return;
        _nextUpdate = now + 0.1;
        if (now >= _nextStats)
        {
            _nextStats = now + 1;
            UpdateStats(now);
        }

        Vector3 p = _player.GlobalPosition;
        _transform.Text = $"{Tr("DEBUG_POSITION")}\t{p.X:F2}\t{p.Y:F2}\t{p.Z:F2}\n" +
            $"{Tr("DEBUG_PLAYER")}\t{Angles(_player)}\n{Tr("DEBUG_MODEL")}\t{Angles(_model)}\n" +
            $"{Tr("DEBUG_CAMERA")}\t{Angles(_camera)}";
        int pairs = PhysicsServer3D.GetProcessInfo(PhysicsServer3D.ProcessInfo.CollisionPairs);
        _physics.Text = $"{Tr("DEBUG_BIOME")}\t{_biome}\n{Tr("DEBUG_CONTACT")}\t{Contacts()}\n" +
            $"{_sceneStats}\n{Tr("DEBUG_PAIRS")}    {pairs}";
    }

    private static string Angles(Node3D node)
    {
        var r = node.GlobalRotationDegrees;
        return $"{r.X:F1}°\t{r.Y:F1}°\t{r.Z:F1}°";
    }

    private string Contacts()
    {
        if (_player.NoClip) return Tr("DEBUG_NOCLIP");
        _contacts.Clear();
        for (int i = 0; i < _player.GetSlideCollisionCount(); i++)
        {
            var hit = _player.GetSlideCollision(i);
            for (int j = 0; j < hit.GetCollisionCount(); j++)
            {
                var collider = hit.GetCollider(j);
                string name = collider switch
                {
                    BuildingBatch batch => $"{Path.GetFileNameWithoutExtension(batch.Definition.Path)} · {batch.FromShape(hit.GetColliderShapeIndex(j))?.Id}",
                    HarvestBatch harvest => $"{harvest.GetParent().Name} · {harvest.Key}",
                    Node node => $"{node.Name} ({node.GetClass()})",
                    _ => $"RID {hit.GetColliderRid(j).Id}"
                };
                _contacts.Add(name);
            }
        }
        return _contacts.Count == 0 ? Tr("DEBUG_NONE") : string.Join(", ", _contacts);
    }

    private void UpdateStats(double now)
    {
        var scene = GetTree().CurrentScene ?? GetTree().Root;
        var terrain = (scene as NetworkManager)?.TerrainGenerator;
        _biome = terrain?.Call("debug_biome_name", _player.GlobalPosition).AsString() ?? "—";

        // Count physics shapes, including batches with many shapes on a single body.
        int shapes = 0;
        foreach (var node in scene.FindChildren("*", "CollisionObject3D", true, false))
        {
            if (node is PhysicsBody3D body) shapes += PhysicsServer3D.BodyGetShapeCount(body.GetRid());
            else if (node is Area3D area) shapes += PhysicsServer3D.AreaGetShapeCount(area.GetRid());
        }
        int nodes = scene.FindChildren("*", "", true, false).Count + 1;
        _sceneStats = $"{Tr("DEBUG_NODES")}\t{nodes}     {Tr("DEBUG_SHAPES")}    {shapes}";

        _process.Refresh();
        double cpuTime = _process.TotalProcessorTime.TotalSeconds;
        string cpu = _previousTime == 0 || now <= _previousTime ? "…" :
            $"{Math.Clamp((cpuTime - _previousCpu) / (now - _previousTime) / System.Environment.ProcessorCount * 100, 0, 100):F1}%";
        _previousTime = now;
        _previousCpu = cpuTime;

        string unit = Tr("DEBUG_MIB");
        string gpu = ReadCounter("gpu_busy_percent") is long busy ? $"{busy}%" : Tr("DEBUG_NA");
        ulong video = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed);
        string vram = video > 0 ? $"{video / 1048576.0:F0} {unit}" : Tr("DEBUG_NA");
        string device = ReadCounter("mem_info_vram_used") is long used && ReadCounter("mem_info_vram_total") is long total
            ? $"\n{Tr("DEBUG_DEVICE_VRAM")}\t{used / 1048576.0:F0} / {total / 1048576.0:F0} {unit}" : "";
        _hardware.Text = $"FPS    {Engine.GetFramesPerSecond():F0}     {Tr("DEBUG_CPU")}    {cpu}     GPU    {gpu}\n" +
            $"{Tr("DEBUG_RAM")}\t{_process.WorkingSet64 / 1048576.0:F0} {unit}\n{Tr("DEBUG_VRAM")}\t{vram}{device}";
    }

    private static string FindGpuCounters()
    {
        const string drm = "/sys/class/drm";
        if (!OperatingSystem.IsLinux() || !Directory.Exists(drm)) return null;
        try
        {
            foreach (string card in Directory.EnumerateDirectories(drm, "card*"))
                if (File.Exists(Path.Combine(card, "device/gpu_busy_percent")))
                    return Path.Combine(card, "device");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private long? ReadCounter(string name)
    {
        if (_gpuPath == null) return null;
        try
        {
            if (long.TryParse(File.ReadAllText(Path.Combine(_gpuPath, name)), out long value)) return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
