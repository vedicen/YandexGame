
using Godot;

public partial class CaveEntranceTest : Node3D
{
    [Export] public Node Terrain { get; set; }

    [Export] public float Radius { get; set; } = 3.0f;

    [Export] public float GridStep { get; set; } = 1.0f;

    public override void _Ready()
    {
        _ = CreateHoleWhenTerrainIsReady();
    }

    private async System.Threading.Tasks.Task CreateHoleWhenTerrainIsReady()
    {
        Node terrainGenerator = GetTree().Root.FindChild("TerrainGenerator", true, false);

        // Wait until the game has actually requested world generation. The
        // CaveManager enters the tree before NetworkManager starts the host.
        int framesWaited = 0;
        while (Terrain == null && terrainGenerator != null && framesWaited < 3600)
        {
            Variant current = terrainGenerator.Get("terrain");
            if (current.VariantType == Variant.Type.Object && current.AsGodotObject() is Node terrainNode)
            {
                Terrain = terrainNode;
                break;
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            framesWaited++;
        }

        if (Terrain == null)
            Terrain = GetTree().Root.FindChild("Terrain3D", true, false);
        if (Terrain == null)
        {
            GD.PushError("Terrain3D не найден после завершения генерации!");
            return;
        }

        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        GodotObject data = Terrain.Get("data").AsGodotObject();

        if (data == null)
        {
            GD.PushError("Не удалось получить Terrain3D Data!");
            return;
        }

        CreateHole(data, GlobalPosition, Radius);
    }

    private void CreateHole(
        GodotObject data,
        Vector3 center,
        float radius)
    {
        for (float x = -radius; x <= radius; x += GridStep)
        {
            for (float z = -radius; z <= radius; z += GridStep)
            {
                if (x * x + z * z > radius * radius)
                    continue;

                Vector3 position = new Vector3(
                    center.X + x,
                    center.Y,
                    center.Z + z
                );

                data.Call("set_control_hole", position, true);
            }
        }

        data.Call("update_maps", 2, true, false);

        Vector3 checkPoint = center;
        bool holeExists = data.Call("get_control_hole", checkPoint).AsBool();
        GD.Print($"Cave hole applied: center={center}, radius={radius}, verified={holeExists}.");

        if (!holeExists)
            GD.PushError($"Terrain3D did not register a cave hole at {center}.");
    }
}
