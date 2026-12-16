using System;
using System.Runtime.InteropServices;

public partial class ContinentalMap
{
    // Keep the original base ID for gameplay. Terrain3D supports one overlay
    // per vertex, so use the most prevalent neighbouring biome at junctions.
    public byte[] BlendBiomes(byte[] ids, int size, int radius)
    {
        int stride = size + 2 * radius;
        int width = 2 * radius + 1;
        int area = width * width;
        var bytes = new byte[size * size * 4];
        var controls = MemoryMarshal.Cast<byte, uint>(bytes);
        const int layers = 32;
        // Sliding column histograms avoid rescanning the entire kernel per vertex.
        var columns = new int[stride * layers];
        for (int z = 0; z < width; z++)
            for (int x = 0; x < stride; x++)
                columns[x * layers + (ids[z * stride + x] & 31)]++;

        Span<int> counts = stackalloc int[layers];
        for (int z = 0; z < size; z++)
        {
            counts.Clear();
            for (int x = 0; x < stride; x++)
            {
                if (z > 0)
                {
                    columns[x * layers + (ids[(z - 1) * stride + x] & 31)]--;
                    columns[x * layers + (ids[(z + width - 1) * stride + x] & 31)]++;
                }
                for (int k = 0; k < layers; k++)
                {
                    counts[k] += columns[x * layers + k];
                    if (x >= width) counts[k] -= columns[(x - width) * layers + k];
                }
                int col = x - width + 1;
                if (col < 0) continue;
                int primary = ids[(z + radius) * stride + col + radius] & 31;
                int overlay = 0, weight = 0;
                if (counts[primary] < area)
                    for (int k = 0; k < layers; k++)
                        if (k != primary && counts[k] > weight)
                        {
                            weight = counts[k];
                            overlay = k;
                        }
                // Terrain3D RF control: base [31:27], overlay [26:22], blend [21:14].
                int blend = Math.Min(127, (weight * 255 + area / 2) / area);
                controls[z * size + col] = (uint)((primary << 27) | (overlay << 22) | (blend << 14));
            }
        }
        return bytes;
    }
}
