using Godot;

public partial class EnviromentManager : Node
{
	public const int DayLength = 2400;
	[Export] public LightingProfile Morning { get; set; }
	[Export] public LightingProfile Day { get; set; }
	[Export] public LightingProfile Evening { get; set; }
	[Export] public LightingProfile Night { get; set; }
	[Export(PropertyHint.Range, "0,1,0.01")] public float AmbientEnergy { get; set; } = 0.08f;
	[Export] public Color AmbientColor { get; set; } = new(0.65f, 0.76f, 1f);
	public double Seconds { get; private set; } = DayLength / 2;
	private DirectionalLight3D _sun;
	private Godot.Environment _sky;
	private ProceduralSkyMaterial _skyMaterial;
	private double _syncElapsed;
	private bool _running;

	public override void _Ready()
	{
		_sun = GetNode<DirectionalLight3D>("../DirectionalLight3D");
		_sky = GetNode<WorldEnvironment>("../WorldEnvironment").Environment;
		_skyMaterial = (ProceduralSkyMaterial)_sky.Sky.SkyMaterial;
		// Sky radiance and reflections bypass the shadows of roofs and terrain.
		_sky.AmbientLightSource = Godot.Environment.AmbientSource.Color;
		_sky.AmbientLightColor = AmbientColor;
		_sky.AmbientLightEnergy = AmbientEnergy;
		_sky.AmbientLightSkyContribution = 0f;
		_sky.ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled;
		_sky.FogMode = Godot.Environment.FogModeEnum.Depth;
		_sky.FogDensity = 1f;
		_sky.FogSkyAffect = 0f;
		UpdateLighting();
		SetFogEnabled(GraphicsSettings.FogEnabled);
		GraphicsSettings.FogChanged += SetFogEnabled;
	}

	public override void _ExitTree() => GraphicsSettings.FogChanged -= SetFogEnabled;

	private void SetFogEnabled(bool enabled) => _sky.FogEnabled = enabled;

	public void SetFogDistance(float distance)
	{
		// Leave room for camera offset and streaming across region boundaries.
		_sky.FogDepthEnd = distance * 0.9f;
		_sky.FogDepthBegin = distance * 0.55f;
	}

	public void Start(double seconds, bool dayNightCycle = true)
	{
		Seconds = seconds % DayLength;
		_running = dayNightCycle;
		UpdateLighting();
	}

	public void SyncPeer(long peerId) => RpcId(peerId, nameof(ReceiveTime), Seconds, _running);

	public bool SetTime(int seconds)
	{
		if (!Multiplayer.IsServer() || seconds < 0 || seconds > DayLength)
			return false;
		Start(seconds, _running);
		Rpc(nameof(ReceiveTime), Seconds, _running);
		return true;
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveTime(double seconds, bool dayNightCycle) => Start(seconds, dayNightCycle);

	public override void _Process(double delta)
	{
		if (!_running) return;
		if (Multiplayer.IsServer()) GetParent<NetworkManager>().Harvest.Advance(delta);
		Seconds = (Seconds + delta) % DayLength;
		UpdateLighting();
		if (Multiplayer.IsServer() && (_syncElapsed += delta) >= 30)
		{
			_syncElapsed = 0;
			Rpc(nameof(ReceiveTime), Seconds, _running);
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
		_skyMaterial.SkyTopColor = from.SkyTop.Lerp(to.SkyTop, blend);
		_skyMaterial.SkyHorizonColor = horizon;
		_skyMaterial.GroundHorizonColor = horizon;
		_skyMaterial.GroundBottomColor = horizon;
		_sky.BackgroundEnergyMultiplier = Mathf.Lerp(from.SkyEnergy, to.SkyEnergy, blend);
		_sky.FogLightColor = horizon;
		_sky.FogLightEnergy = Mathf.Lerp(from.FogEnergy, to.FogEnergy, blend);
	}
}
