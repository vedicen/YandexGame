using Godot;

public partial class EnviromentManager : Node
{
	public const int DayLength = 2400;
	[Export] public LightingProfile Morning { get; set; }
	[Export] public LightingProfile Day { get; set; }
	[Export] public LightingProfile Evening { get; set; }
	[Export] public LightingProfile Night { get; set; }
	[Export(PropertyHint.Range, "0,1,0.01")] public float AmbientEnergy { get; set; } = 0.16f;
	[Export] public Color AmbientColor { get; set; } = new(0.65f, 0.76f, 1f);
	public double TotalSeconds { get; private set; } = DayLength / 2;
	public double Seconds => TotalSeconds % DayLength;
	private int? _worldSeed;
	private long? _lastWeatherSecond;
	private bool _rainFront = true;
	private const float TransitionSeconds = 15f;
	private float _transitionTime;
	private Vector4 _transitionFrom, _transitionTo;
	private DirectionalLight3D _sun;
	private Godot.Environment _sky;
	public enum CloudForm { Cumulus, Cirrus, Mackerel, Storm, Spiral, Auto }
	// Cirrus, mackerel, storm, spiral. The remaining weight belongs to cumulus.
	private Vector4 _cloudMix;
	public CloudForm AutomaticCloudForm => Humidity < 0.1f ? CloudForm.Cirrus
		: Humidity < 0.7f ? CloudForm.Cumulus
		: Humidity > 0.7f && Ether > 0.8f ? CloudForm.Spiral
		: _rainFront ? CloudForm.Storm : CloudForm.Cumulus;

	private Vector4 TargetMix => (CloudStyle == CloudForm.Auto ? AutomaticCloudForm : CloudStyle) switch
	{
		CloudForm.Cirrus => new(1, 0, 0, 0),
		CloudForm.Mackerel => new(0, 1, 0, 0),
		CloudForm.Storm => new(0, 0, 1, 0),
		CloudForm.Spiral => new(0, 0, 0, 1),
		_ => Vector4.Zero
	};
	private float _ether;
	public float Humidity { get; private set; } = 0.52f;

	// Only the gallery drives humidity manually. World weather uses elapsed time,
	// including completed days, without rounding large seeds to float.
	public void PreviewHumidity(float value)
	{
		if (_worldSeed.HasValue) return;
		Humidity = Mathf.Clamp(value, 0, 1);
		SetCloudParameter("humidity", Humidity);
	}

	public void SetWorldSeed(int seed)
	{
		_worldSeed = seed;
		CloudStyle = CloudForm.Auto;
		UpdateHumidity();
		_cloudMix = _transitionTo = TargetMix;
		ApplyWeather();
	}

	private static float HumidityAt(double t)
	{
		// Broad weather fronts with smaller fluctuations.
		double wave = 0.55 * System.Math.Sin(t / 191.0)
			+ 0.30 * System.Math.Sin(t / 83.0) + 0.15 * System.Math.Sin(t / 37.0);
		return Mathf.SmoothStep(-0.88f, 0.88f, (float)wave);
	}

	private void UpdateHumidity()
	{
		if (_worldSeed is not int seed) return;
		double t = seed + TotalSeconds;
		Humidity = HumidityAt(t);
		// Choose once per wet front, including when loading midway through it.
		// Use the first whole wet second as a stable ID across peers and saves.
		long second = (long)System.Math.Ceiling(t);
		if (Humidity < 0.7f)
			_lastWeatherSecond = null;
		else
		{
			if (_lastWeatherSecond != second && _lastWeatherSecond != second - 1)
			{
				long start = second;
				while (HumidityAt(start - 1) >= 0.7f) start--;
				_rainFront = start % 5 == 0;
			}
			_lastWeatherSecond = second;
		}
		SetCloudParameter("humidity", Humidity);
	}
	[Export(PropertyHint.Range, "0,1,0.01")]
	public float Ether
	{
		get => _ether;
		set { _ether = Mathf.Clamp(value, 0, 1); ApplyWeather(); }
	}
	public CloudForm CloudStyle { get; internal set; } = CloudForm.Auto;
	private ShaderMaterial _skyMaterial;
	private ShaderMaterial _occlusion;
	private MeshInstance3D _cloudOverlay;
	private GpuParticles3D _rain;
	private bool _fogEnabled, _volumeEnabled;
	private float _cloudRadius = 33750f;
	private double _syncElapsed;
	private bool _running;

	public override void _Ready()
	{
		_sun = GetNode<DirectionalLight3D>("../DirectionalLight3D");
		_sky = GetNode<WorldEnvironment>("../WorldEnvironment").Environment;
		_skyMaterial = new ShaderMaterial();
		CreateAtmosphereOverlay();
		if (DisplayServer.GetName() != "headless")
		{
			_rain = GD.Load<PackedScene>("res://VFX/Clouds/StormRain.tscn").Instantiate<GpuParticles3D>();
			AddChild(_rain);
		}
		_cloudMix = _transitionTo = TargetMix;
		_sky.Sky = new Sky { SkyMaterial = _skyMaterial, ProcessMode = Sky.ProcessModeEnum.Realtime };
		SetVolumetricClouds(GraphicsSettings.VolumetricClouds);
		GraphicsSettings.VolumetricCloudsChanged += SetVolumetricClouds;
		// Sky radiance and reflections bypass the shadows of roofs and terrain.
		_sky.AmbientLightSource = Godot.Environment.AmbientSource.Color;
		_sky.AmbientLightColor = AmbientColor;
		_sky.AmbientLightEnergy = AmbientEnergy;
		_sky.AmbientLightSkyContribution = 0f;
		_sky.ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled;
		// Native depth fog includes height. The overlay measures distance in XZ.
		_sky.FogEnabled = false;
		SetFogEnabled(GraphicsSettings.FogEnabled);
		GraphicsSettings.FogChanged += SetFogEnabled;
	}

	public override void _ExitTree()
	{
		GraphicsSettings.FogChanged -= SetFogEnabled;
		GraphicsSettings.VolumetricCloudsChanged -= SetVolumetricClouds;
	}

	private void CreateAtmosphereOverlay()
	{
		if (DisplayServer.GetName() == "headless") return;
		_occlusion = new ShaderMaterial
		{
			Shader = GD.Load<Shader>("res://VFX/Clouds/CloudOcclusion.gdshader"),
			RenderPriority = -100
		};
		_cloudOverlay = new MeshInstance3D
		{
			Name = "CloudOcclusion",
			Mesh = new QuadMesh { Size = Vector2.One * 2 },
			MaterialOverride = _occlusion,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			IgnoreOcclusionCulling = true,
			ExtraCullMargin = 16384
		};
		AddChild(_cloudOverlay);
	}

	private void UpdateRain()
	{
		if (_rain == null) return;
		var camera = _cloudMix.Z > 0f ? GetViewport().GetCamera3D() : null;
		if (camera == null)
		{
			if (_rain.Emitting) _rain.Emitting = false;
			return;
		}

		// Match CLOUD_BASE in CloudMarch.gdshaderinc.
		var eye = camera.GlobalPosition;
		_rain.GlobalPosition = new Vector3(eye.X, 110f, eye.Z);
		_rain.AmountRatio = _cloudMix.Z;
		if (!_rain.Emitting) _rain.Emitting = true;
	}

	public void SetVolumetricClouds(bool enabled)
	{
		_volumeEnabled = enabled;
		_occlusion?.SetShaderParameter("volume_enabled", enabled);
		if (_cloudOverlay != null) _cloudOverlay.Visible = enabled || _fogEnabled;
		_skyMaterial.Shader = GD.Load<Shader>(enabled
			? "res://VFX/Clouds/Volume.gdshader" : "res://VFX/Clouds/Skybox.gdshader");
		if (enabled)
		{
			_skyMaterial.SetShaderParameter("distance_fog", _fogEnabled && _cloudOverlay != null);
			SetCloudParameter("cloud_radius", _cloudRadius);
		}
		SetCloudParameter("field", GD.Load<Texture3D>("res://VFX/Clouds/Field.tres"));
		ApplyWeather();
		UpdateLighting();
	}

	private void SetCloudParameter(StringName name, Variant value)
	{
		_skyMaterial?.SetShaderParameter(name, value);
		_occlusion?.SetShaderParameter(name, value);
	}

	private void ApplyWeather()
	{
		SetCloudParameter("humidity", Humidity);
		SetCloudParameter("ether", Ether);
		SetCloudParameter("cloud_mix", _cloudMix);
	}

	public void SetFogEnabled(bool enabled)
	{
		_fogEnabled = enabled;
		if (_volumeEnabled) _skyMaterial.SetShaderParameter("distance_fog", enabled && _cloudOverlay != null);
		_occlusion?.SetShaderParameter("distance_fog", enabled);
		if (_cloudOverlay != null) _cloudOverlay.Visible = enabled || _volumeEnabled;
	}

	public void SetCloudDrawDistance(int chunks)
	{
		_cloudRadius = Mathf.Max(10000f, 3375f * chunks);
		if (_volumeEnabled) SetCloudParameter("cloud_radius", _cloudRadius);
	}

	public void SetFogDistance(float distance)
	{
		// Leave room for camera offset and streaming across region boundaries.
		_occlusion?.SetShaderParameter("fog_range", new Vector2(0.55f, 0.9f) * Mathf.Max(distance, 1f));
	}

	public void Start(double seconds, bool dayNightCycle = true)
	{
		TotalSeconds = seconds;
		_running = dayNightCycle;
		UpdateHumidity();
		UpdateLighting();
	}

	public void SyncPeer(long peerId) => RpcId(peerId, nameof(ReceiveTime), TotalSeconds, _running);

	public bool SetTime(int seconds)
	{
		if (!Multiplayer.IsServer() || seconds < 0 || seconds > DayLength)
			return false;
		Start(TotalSeconds - Seconds + seconds, _running);
		Rpc(nameof(ReceiveTime), TotalSeconds, _running);
		return true;
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveTime(double seconds, bool dayNightCycle) => Start(seconds, dayNightCycle);

	public override void _Process(double delta)
	{
		// Weather transitions also run with a fixed time of day.
		var target = TargetMix;
		if (_transitionTo != target)
		{
			_transitionFrom = _cloudMix;
			_transitionTo = target;
			_transitionTime = 0;
		}
		if (_cloudMix != target)
		{
			_transitionTime += (float)delta;
			_cloudMix = _transitionTime >= TransitionSeconds ? target
				: _transitionFrom.Lerp(target, Mathf.SmoothStep(0, TransitionSeconds, _transitionTime));
			SetCloudParameter("cloud_mix", _cloudMix);
		}
		UpdateRain();
		if (!_running) return;
		if (Multiplayer.IsServer()) GetParent<NetworkManager>().Harvest.Advance(delta);
		TotalSeconds += delta;
		UpdateHumidity();
		UpdateLighting();
		if (Multiplayer.IsServer() && (_syncElapsed += delta) >= 30)
		{
			_syncElapsed = 0;
			Rpc(nameof(ReceiveTime), TotalSeconds, _running);
		}
	}

	private void UpdateLighting()
	{
		float time = (float)Seconds;
		float angle = Mathf.Tau * (time / DayLength - 0.25f);
		_sun.Rotation = new Vector3(-angle, -0.5f, 0);
		// Hold midday and midnight steady. Sunrise and sunset are at 600 and 1800.
		(LightingProfile from, LightingProfile to, float blend) = time switch
		{
			< 675 => (Night, Morning, Mathf.SmoothStep(450, 675, time)),
			< 1200 => (Morning, Day, Mathf.SmoothStep(675, 900, time)),
			< 1725 => (Day, Evening, Mathf.SmoothStep(1500, 1725, time)),
			_ => (Evening, Night, Mathf.SmoothStep(1725, 1950, time))
		};
		_sun.LightColor = from.SunColor.Lerp(to.SunColor, blend);
		// Do not shine through the ground when the sun is below the horizon.
		_sun.LightEnergy = Mathf.Lerp(from.SunEnergy, to.SunEnergy, blend)
			* Mathf.SmoothStep(0f, 0.15f, Mathf.Sin(angle));
		var horizon = from.Horizon.Lerp(to.Horizon, blend);
		SetCloudParameter("zenith", from.SkyTop.Lerp(to.SkyTop, blend));
		SetCloudParameter("horizon", horizon);
		SetCloudParameter("sun_dir", _sun.Basis.Z);
		SetCloudParameter("sun_tint", _sun.LightColor);
		_sky.BackgroundEnergyMultiplier = Mathf.Lerp(from.SkyEnergy, to.SkyEnergy, blend);
		_occlusion?.SetShaderParameter("sky_energy", _sky.BackgroundEnergyMultiplier);
		_occlusion?.SetShaderParameter("fog_energy", Mathf.Lerp(from.FogEnergy, to.FogEnergy, blend));
	}
}
