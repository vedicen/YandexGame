using System;
using System.Runtime.InteropServices;
using Godot;

public partial class ContinentalMap
{
    // Keep the original base ID for gameplay. Terrain3D supports one overlay
    // per vertex, so use the most prevalent neighbouring biome at junctions.
    public byte[] BlendBiomes(byte[] ids, int size, int radius, Vector2I origin, int trailTexture)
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
                if (trailTexture >= 0)
                {
                    var line = SampleRoute(new Vector2(origin.X + col, origin.Y + z));
                    if (line.Found)
                    {
                        float edge = line.Distance - line.Width;
                        float coverage = line.River ? 1f - Mathf.SmoothStep(0.7f, 4.5f, edge) :
                            1f - Mathf.SmoothStep(-0.55f, 0.78f, edge);
                        if (!line.River && coverage > 0)
                        {
                            float weeds = _banks.GetNoise2D((origin.X + col) * 6f, (origin.Y + z) * 6f);
                            coverage *= 0.95f - 0.36f * Mathf.SmoothStep(-0.25f, 0.60f, weeds);
                            // Never lose the tread between metre-spaced grid vertices.
                            coverage = Math.Max(coverage, 0.82f * (1f - Mathf.SmoothStep(0.35f, 1f, line.Distance)));
                        }
                        int paint = Mathf.RoundToInt(255 * coverage);
                        if (paint > blend) (overlay, blend) = (trailTexture + (line.River ? 1 : 0), paint);
                    }
                }
                controls[z * size + col] = (uint)((primary << 27) | (overlay << 22) | (blend << 14));
            }
        }
        return bytes;
    }
}
