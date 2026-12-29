using Godot;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public partial class OceanManager : RefCounted
{
    private const int Tile = 16;
    private readonly PlaneMesh _plane = new()
    {
        Size = new Vector2(Tile, Tile),
        Material = GD.Load<ShaderMaterial>("res://scenes/world gen/Ocean.tres")
    };

    // One draw batch per streamed region. Include the far row/column of vertices,
    // even if the adjacent region hasn't been generated yet.
    public void AddRegion(Node3D root, Image image, ContinentalMap map, float scale)
    {
        int size = image.GetWidth();
        int side = size / Tile;
        var wet = new bool[side * side];
        var heights = MemoryMarshal.Cast<byte, float>(image.GetData());
        // Share the last row/column with the next region so the shoreline
        // interpolates continuously across independently streamed batches.
        var depthBytes = new byte[(size + 1) * (size + 1) * sizeof(float)];
        var depths = MemoryMarshal.Cast<byte, float>(depthBytes);
        var origin = root.Position;
        for (int z = 0; z <= size; z++)
        for (int x = 0; x <= size; x++)
        {
            float height = x == size || z == size
                ? map.HeightAt(origin.X + x, origin.Z + z) : heights[z * size + x] * scale;
            depths[z * (size + 1) + x] = map.SeaLevel - height;
            if (height >= map.SeaLevel) continue;
            // A submerged corner touches up to four tiles.
            for (int row = (z - 1) / Tile; row <= z / Tile && row < side; row++)
            for (int col = (x - 1) / Tile; col <= x / Tile && col < side; col++)
                wet[row * side + col] = true;
        }
        var centers = new List<Vector3>();
        for (int i = 0; i < wet.Length; i++)
            if (wet[i]) centers.Add(new Vector3((i % side + 0.5f) * Tile, map.SeaLevel, (i / side + 0.5f) * Tile));
        if (centers.Count == 0) return;
        var batch = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = _plane, InstanceCount = centers.Count
        };
        for (int i = 0; i < centers.Count; i++)
            batch.SetInstanceTransform(i, new Transform3D(Basis.Identity, centers[i]));
        var water = (ShaderMaterial)_plane.Material.Duplicate();
        using var depth = Image.CreateFromData(size + 1, size + 1, false, Image.Format.Rf, depthBytes);
        water.SetShaderParameter("terrain_depth", ImageTexture.CreateFromImage(depth));
        water.SetShaderParameter("region_origin", new Vector2(origin.X, origin.Z));
        water.SetShaderParameter("region_size", (float)size);
        root.AddChild(new MultiMeshInstance3D
        {
            Name = "Ocean", Multimesh = batch, MaterialOverride = water,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }
}
