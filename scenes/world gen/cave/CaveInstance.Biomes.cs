using Godot;
using System;
using System.Collections.Generic;

public partial class CaveInstance
{
    private readonly record struct Rule(Vector2 Range, int Levels, Entry[] Harvest);
    private readonly record struct Entry(int Scene, CaveHarvest.Placement Surface, float Chance);
    private bool _hasCeilingHarvest;
    private readonly List<Rule> _rules = new();
    private readonly List<PackedScene> _scenes = new();
    private readonly record struct Appearance(Texture2D SurfaceTexture, float TextureScale, Color Tint, string Name);
    private readonly List<Appearance> _biomes = new();
    private readonly List<int> _biomeFlags = new();
    private FastNoiseLite _magma;
    private int _mouthBiome;

    // Snapshot resource settings before starting the mesh worker.
    private void PrepareBiomes(CaveManager settings)
    {
        _magma = settings.Magma;
        foreach (var resource in settings.CaveBiomes)
        {
            var biome = resource.As<Resource>();
            if (biome == null || biome.Get("surface_texture").As<Texture2D>() is not { } texture) continue;
            if (_rules.Count == 8)
            {
                GD.PushWarning("Cave material supports up to eight biomes.");
                break;
            }
            var entries = new List<Entry>();
            foreach (var spawn in biome.Get("generated_structures").AsGodotArray<CaveHarvest>())
            {
                if (spawn?.Structure == null || spawn.Chance <= 0) continue;
                int id = _scenes.IndexOf(spawn.Structure);
                if (id < 0)
                {
                    id = _scenes.Count;
                    _scenes.Add(spawn.Structure);
                }
                entries.Add(new(id, spawn.Surface, spawn.Chance));
                _hasCeilingHarvest |= spawn.Surface == CaveHarvest.Placement.Ceiling;
            }
            string key = "BIOME_" + System.IO.Path.GetFileNameWithoutExtension(biome.ResourcePath).ToUpperInvariant();
            _biomes.Add(new(texture, biome.Get("texture_scale").AsSingle(), biome.Get("tint").AsColor(), key));
            _biomeFlags.Add(BiomeSpawnRule.FlagFor(biome));
            _rules.Add(new(biome.Get("magmaticity_range").AsVector2(), biome.Get("allowed_levels").AsInt32(), entries.ToArray()));
        }
        _mouthBiome = _rules.FindIndex(rule => (rule.Levels & 1) != 0);
        for (int level = 0; level < settings.MaxLevels; level++)
            if (SelectBiome(level, 0.5f) < 0)
                GD.PushWarning($"No cave biome configured for level {level + 1}; using bare rock.");
    }

    // Closest allowed interval covers gaps. Array order resolves overlaps.
    private int SelectBiome(int level, float value)
    {
        int best = -1;
        float distance = float.PositiveInfinity;
        for (int i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            if ((rule.Levels & (1 << level)) == 0) continue;
            float d = Math.Max(0, Math.Max(rule.Range.X - value, value - rule.Range.Y));
            if (d >= distance) continue;
            distance = d;
            best = i;
        }
        return best;
    }

    private float MagmaAt(Vector3 p) => Mathf.Clamp(0.5f + 0.5f * _magma.GetNoise3Dv(p), 0, 1);

    private void PaintBiomes(Chunk chunk)
    {
        int count = chunk.Vertices.Length;
        chunk.Weights = new Color[count];
        chunk.Weights45 = new Vector2[count];
        chunk.Weights67 = new Vector2[count];
        Span<float> weights = stackalloc float[8];
        for (int i = 0; i < count; i++)
        {
            SampleWeights(chunk.Vertices[i] + _meshOrigin, weights);
            chunk.Weights[i] = new(weights[0], weights[1], weights[2], weights[3]);
            chunk.Weights45[i] = new(weights[4], weights[5]);
            chunk.Weights67[i] = new(weights[6], weights[7]);
        }
    }

    private void SampleWeights(Vector3 p, Span<float> weights)
    {
        weights.Clear();
        float depth = Mathf.Clamp((_firstY - p.Y) / _levelDepth, 0, _levelStarts.Count - 1);
        int level = (int)depth;
        float lower = Mathf.SmoothStep(0.35f, 0.65f, depth - level);
        float noise = MagmaAt(p);
        // Fade from the terrain overlay at the mouth into the 3D field.
        float inside = Mathf.SmoothStep(2, 9, _entranceY - p.Y);
        if (_mouthBiome >= 0) weights[_mouthBiome] = 1 - inside;
        AddLayer(weights, level, noise, inside * (1 - lower));
        if (lower > 0) AddLayer(weights, level + 1, noise, inside * lower);
    }

    internal string BiomeNameAt(Vector3 point)
    {
        int index = DominantBiome(point);
        return index < 0 ? "" : Tr(_biomes[index].Name);
    }

    internal int BiomeFlagAt(Vector3 point)
    {
        int index = DominantBiome(point);
        return index < 0 ? 0 : _biomeFlags[index];
    }

    private int DominantBiome(Vector3 point)
    {
        if (_levelStarts.Count == 0 || _biomes.Count == 0) return -1;
        Span<float> weights = stackalloc float[8];
        SampleWeights(point, weights);
        int best = 0;
        for (int i = 1; i < _biomes.Count; i++)
            if (weights[i] > weights[best]) best = i;
        return best;
    }

    private void AddLayer(Span<float> weights, int level, float noise, float amount)
    {
        if (amount <= 0) return;
        const float width = 0.045f;
        int low = SelectBiome(level, noise - width), high = SelectBiome(level, noise + width);
        if (low < 0) return;
        if (low == high) { weights[low] += amount; return; }
        float boundary = (_rules[low].Range.Y + _rules[high].Range.X) * 0.5f;
        float t = Mathf.SmoothStep(boundary - width, boundary + width, noise);
        weights[low] += amount * (1 - t);
        weights[high] += amount * t;
    }

    private ShaderMaterial RockMaterial()
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://scenes/world gen/cave/Cave.gdshader") };
        var scales = new float[8];
        var tints = new Vector3[8];
        for (int i = 0; i < _biomes.Count; i++)
        {
            material.SetShaderParameter($"rock{i}", _biomes[i].SurfaceTexture);
            scales[i] = _biomes[i].TextureScale;
            Color tint = _biomes[i].Tint.SrgbToLinear();
            tints[i] = new(tint.R, tint.G, tint.B);
        }
        material.SetShaderParameter("scales", scales);
        material.SetShaderParameter("tints", tints);
        return material;
    }
}
