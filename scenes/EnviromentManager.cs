using Godot;

public partial class EnviromentManager : Node
{
	public const int DayLength = 2400;
	[Export(PropertyHint.Range, "0,1,0.01")] public float NightAmbientEnergy { get; set; } = 0.18f;
	[Export] public Color NightAmbientColor { get; set; } = new(0.65f, 0.76f, 1f);
	public double Seconds { get; private set; } = DayLength / 2;
	private DirectionalLight3D _sun;
	private Godot.Environment _sky;
	private double _syncElapsed;
	private bool _running;

	public override void _Ready()
	{
		_sun = GetNode<DirectionalLight3D>("../DirectionalLight3D");
		_sky = GetNode<WorldEnvironment>("../WorldEnvironment").Environment;
		_sky.AmbientLightSource = Godot.Environment.AmbientSource.Sky;
		_sky.AmbientLightColor = NightAmbientColor;
		_sky.FogMode = Godot.Environment.FogModeEnum.Depth;
		_sky.FogDensity = 1f;
		_sky.FogSkyAffect = 0f;
		if (_sky.Sky?.SkyMaterial is ProceduralSkyMaterial material)
			_sky.FogLightColor = material.SkyHorizonColor;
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
		float angle = Mathf.Tau * ((float)Seconds / DayLength - 0.25f);
		float light = Mathf.SmoothStep(-0.15f, 0.35f, Mathf.Sin(angle));
		_sun.Rotation = new Vector3(-angle, -0.5f, 0);
		_sun.LightEnergy = light;
		_sky.BackgroundEnergyMultiplier = Mathf.Lerp(0.06f, 1f, light);
		_sky.FogLightEnergy = _sky.BackgroundEnergyMultiplier;
		_sky.AmbientLightSkyContribution = light;
		_sky.AmbientLightEnergy = Mathf.Lerp(NightAmbientEnergy, 1f, light);
	}
}
