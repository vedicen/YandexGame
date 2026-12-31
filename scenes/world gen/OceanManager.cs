using Godot;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public partial class OceanManager : RefCounted
{
    private const int Tile = 16;
    private readonly PlaneMesh _swellPlane = new()
    {
        Size = new Vector2(Tile, Tile),
        SubdivideWidth = Tile - 1, SubdivideDepth = Tile - 1
    };
    private readonly PlaneMesh _plane = new()
    {
        Size = new Vector2(Tile, Tile),
        Material = GD.Load<ShaderMaterial>("res://scenes/world gen/Ocean.tres")
    };

    public void UpdateDetail(Node3D root, Vector2 centerOffset, float halfSize)
    {
        var ocean = root.GetNodeOrNull<MultiMeshInstance3D>("Ocean");
        if (ocean == null) return;
        // The shader is already flat at 160 m. Switch outside that radius so
        // neighbouring meshes with different edge vertex counts always meet.
        var nearest = (centerOffset.Abs() - Vector2.One * halfSize).Max(Vector2.Zero);
        var mesh = nearest.LengthSquared() < 192f * 192f ? _swellPlane : _plane;
        if (ocean.Multimesh.Mesh != mesh) ocean.Multimesh.Mesh = mesh;
    }

    private const int CoastSigma = 5; // 40 m, previously one grid cell
    private const int Radius = 3 * CoastSigma;
    private static readonly float[] Kernel = GaussianKernel();

    private static float[] GaussianKernel()
    {
        var weights = new float[2 * Radius + 1];
        float sum = 0;
        for (int i = -Radius; i <= Radius; i++)
            sum += weights[i + Radius] = Mathf.Exp(-0.5f * i * i / (CoastSigma * CoastSigma));
        for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
        return weights;
    }

    // Use the interior of large land masses as wave sources. Subtract the
    // inset after propagation so a straight coast keeps its original position.
    private static ImageTexture CoastMap(ContinentalMap map, Vector3 origin, int size)
    {
        const int step = ContinentalMap.CoastCell;
        const int inset = 40;
        // Beyond 400 m the shader uses only wind. Include the full search
        // and filter support plus one spline cell across streamed boundaries.
        const int search = (400 + inset) / step;
        int side = size / step + 3;
        int padded = side + 2 * Radius;
        int span = padded + 2 * search;
        var distance = new float[span * span];
        for (int z = 0; z < span; z++)
        for (int x = 0; x < span; x++)
        {
            float inland = map.ShoreDistance(origin.X + (x - search - Radius - 1) * step,
                origin.Z + (z - search - Radius - 1) * step);
            distance[z * span + x] = inland >= inset ? 0f : search * step;
        }
        ContinentalMap.PropagateDistances(distance, span);

        var bytes = new byte[side * side * sizeof(float)];
        var offshore = MemoryMarshal.Cast<byte, float>(bytes);
        var horizontal = new float[padded * side];
        for (int z = 0; z < padded; z++)
        for (int x = 0; x < side; x++)
            horizontal[z * side + x] = Smooth(distance, (z + search) * span + x + search, 1);
        for (int i = 0; i < offshore.Length; i++)
            offshore[i] = Smooth(horizontal, i, side) - inset;
        using var image = Image.CreateFromData(side, side, false, Image.Format.Rf, bytes);
        return ImageTexture.CreateFromImage(image);

        static float Smooth(float[] a, int i, int stride)
        {
            float sum = 0f;
            foreach (float weight in Kernel)
            {
                sum += weight * a[i];
                i += stride;
            }
            return sum;
        }
    }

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
            Mesh = _swellPlane, InstanceCount = centers.Count
        };
        for (int i = 0; i < centers.Count; i++)
            batch.SetInstanceTransform(i, new Transform3D(Basis.Identity, centers[i]));
        var water = (ShaderMaterial)_plane.Material.Duplicate();
        using var depth = Image.CreateFromData(size + 1, size + 1, false, Image.Format.Rf, depthBytes);
        water.SetShaderParameter("terrain_depth", ImageTexture.CreateFromImage(depth));
        water.SetShaderParameter("offshore_distance", CoastMap(map, origin, size));
        water.SetShaderParameter("region_origin", new Vector2(origin.X, origin.Z));
        water.SetShaderParameter("region_size", (float)size);
        root.AddChild(new MultiMeshInstance3D
        {
            Name = "Ocean", Multimesh = batch, MaterialOverride = water,
            ExtraCullMargin = 1.5f,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }
}
