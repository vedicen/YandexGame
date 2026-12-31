using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class NetworkManager : Node3D
{
	public EnviromentManager Clock { get; private set; }
	public bool CanSimulate => _worldInitialized && IsActiveServer;
	[Export] public PackedScene PlayerScene;
	[Export] public PackedScene EnemyScene;
	[Export] public Node3D PlayersContainer;
	[Export] public Node3D EnemiesContainer;
	[Export] public Node3D SpawnPointsContainer;
	[Export] public Node3D BuildingsContainer;
	public BuildingSystem Blocks { get; private set; }
	[Export] public Node TerrainGenerator;
	[Export] public MultiplayerSpawner PlayerSpawner;

	private const int Port = 7000;
	private const string DefaultIp = "127.0.0.1";
	private readonly Dictionary<string, Node3D> _buildings = new();
	private readonly Dictionary<string, string> _buildingScenePaths = new();
	private readonly Dictionary<string, PickUpObj> _pickups = new();
	private readonly Dictionary<long, string> _playerNicknames = new();
	private readonly Dictionary<long, Vector3> _pendingPlayerSpawnPositions = new();
	private readonly Dictionary<long, string> _pendingPlayerNicknames = new();
	private readonly HashSet<string> _destroyedEntityPaths = new();
	private readonly HashSet<ulong> _registeredEntities = new();
	private readonly HashSet<long> _peersAwaitingWorldReady = new();
	private readonly HashSet<long> _worldReadyPeers = new();
	private long _nextBuildingId;
	private bool _worldInitialized;
	private float _seaLevel;
	private AutosaveSettings _autosaveSettings;
	private double _autosaveElapsed;
	private Task<string> _autosaveWrite;
	private bool _returningToMenu;
	private int _serverDrawDistanceChunks = GraphicsSettings.MaxChunks;
	private LanServerDiscovery.HostResponder _lanServerResponder;
	private byte[] _lanWorldIcon = System.Array.Empty<byte>();
	private bool IsActiveServer =>
		Multiplayer.HasMultiplayerPeer() &&
		Multiplayer.MultiplayerPeer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected &&
		Multiplayer.IsServer();

	private void LogWorldFlow(string message)
	{
		GameLogger.Info("WorldFlow", $"[{Time.GetTicksMsec()} ms] {message}");
	}

	private void OnTerrainRegionRequested(Vector2I regionLocation)
	{
		if (Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer())
			RpcId(1, nameof(RequestTerrainRegion), regionLocation);
	}

	private void OnRemoteTerrainRegionGenerated(long peerId, Vector2I regionLocation,
		byte[] heightData, byte[] controlData)
	{
		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer() &&
			_worldReadyPeers.Contains(peerId))
			RpcId(peerId, nameof(ReceiveTerrainRegion), regionLocation, heightData, controlData);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestTerrainRegion(Vector2I regionLocation)
	{
		if (!Multiplayer.IsServer() || TerrainGenerator == null)
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
		if (!_worldReadyPeers.Contains(senderId) ||
			PlayersContainer?.GetNodeOrNull<Node3D>(senderId.ToString()) is not Node3D player)
		{
			RpcId(senderId, nameof(RejectTerrainRegion), regionLocation);
			return;
		}

		Variant centerResult = TerrainGenerator.Call(
			"get_region_location_for_world_position", player.GlobalPosition);
		if (centerResult.VariantType != Variant.Type.Vector2I)
		{
			RpcId(senderId, nameof(RejectTerrainRegion), regionLocation);
			return;
		}
		Vector2I center = centerResult.AsVector2I();
		int maxDistance = Mathf.Min(GraphicsSettings.MaxChunks + 1, 16);
		if (System.Math.Abs((long)regionLocation.X - center.X) > maxDistance ||
			System.Math.Abs((long)regionLocation.Y - center.Y) > maxDistance)
		{
			RpcId(senderId, nameof(RejectTerrainRegion), regionLocation);
			return;
		}
		TerrainGenerator.Call("generate_remote_region_for_peer", senderId, regionLocation);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveTerrainRegion(Vector2I regionLocation, byte[] heightData, byte[] controlData)
	{
		if (Multiplayer.IsServer() || TerrainGenerator == null)
			return;
		TerrainGenerator.Call("import_remote_region", regionLocation, heightData, controlData);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RejectTerrainRegion(Vector2I regionLocation)
	{
		if (!Multiplayer.IsServer() && TerrainGenerator != null)
			TerrainGenerator.Call("reject_remote_region", regionLocation);
	}

	public override void _Ready()
	{
		Clock = GetNode<EnviromentManager>("EnviromentManager");
		Harvest = new HarvestSystem { Name = "HarvestSystem" };
		AddChild(Harvest);
		GraphicsSettings.DrawDistanceChanged += OnDrawDistancePreferenceChanged;
		AddChild(new InventoryService { Name = "InventoryService" });
		Multiplayer.PeerConnected += OnPeerConnected;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		Multiplayer.ConnectedToServer += OnConnectedToServer;
		Multiplayer.ConnectionFailed += OnConnectionFailed;
		Multiplayer.ServerDisconnected += OnServerDisconnected;

		if (PlayersContainer == null)
			PlayersContainer = GetNodeOrNull<Node3D>("Players");

		if (EnemiesContainer == null)
			EnemiesContainer = GetNodeOrNull<Node3D>("Enemies");

		if (SpawnPointsContainer == null)
			SpawnPointsContainer = GetNodeOrNull<Node3D>("SpawnPoints");
		if (BuildingsContainer == null)
			BuildingsContainer = GetNodeOrNull<Node3D>("Buildings");
		Blocks = new BuildingSystem { Name = "BuildingSystem" };
		AddChild(Blocks);
		if (TerrainGenerator == null)
			TerrainGenerator = GetNodeOrNull<Node>("TerrainGenerator");
		if (PlayerSpawner == null)
			PlayerSpawner = GetNodeOrNull<MultiplayerSpawner>("PlayerSpawner");
		if (TerrainGenerator != null)
		{
			ApplyHideOutOfView(GraphicsSettings.HideOutOfView);
			GraphicsSettings.HideOutOfViewChanged += ApplyHideOutOfView;
			TerrainGenerator.Connect("terrain_region_requested",
				Callable.From<Vector2I>(OnTerrainRegionRequested));
			TerrainGenerator.Connect("remote_terrain_region_generated",
				Callable.From<long, Vector2I, byte[], byte[]>(OnRemoteTerrainRegionGenerated));
		}

		LogWorldFlow(
			$"BaseScene ready: scene={GetTree().CurrentScene?.SceneFilePath ?? "<null>"}, " +
			$"manager={GetPath()}, terrain_generator={TerrainGenerator?.GetPath().ToString() ?? "<missing>"}, " +
			$"players={PlayersContainer?.GetPath().ToString() ?? "<missing>"}, " +
			$"startup_action={WorldSaveStore.PendingStartupAction}");

		GetTree().NodeAdded += OnNodeAdded;
		Callable.From(RegisterExistingEntities).CallDeferred();

		WorldSaveStore.StartupAction startupAction = WorldSaveStore.ConsumeStartupAction();
		LogWorldFlow($"Consuming startup action: {startupAction}");
		switch (startupAction)
		{
			case WorldSaveStore.StartupAction.HostNewWorld:
			case WorldSaveStore.StartupAction.HostSavedWorld:
				HostGame();
				break;
			case WorldSaveStore.StartupAction.JoinServer:
				JoinGame(WorldSaveStore.JoinAddress);
				break;
		}
	}

	private void OnNodeAdded(Node node)
	{
		if (node is not PhysicsBody3D entity || entity.State() == null)
			return;

		if (entity is Player player)
		{
			if (long.TryParse(player.Name, out long peerId))
			{
				if (_pendingPlayerNicknames.Remove(peerId, out string nickname))
					SetPlayerDisplayName(peerId, nickname);
				if (_pendingPlayerSpawnPositions.Remove(peerId, out Vector3 spawnPosition))
					player.GlobalPosition = spawnPosition;
			}
			// Locally created players are bound synchronously in CreatePlayer.
			if (!Multiplayer.IsServer() && player.IsMultiplayerAuthority())
				CallDeferred(MethodName.BindTerrainCollisionToPlayer, player);
		}

		if (IsActiveServer)
			CallDeferred(MethodName.RegisterEntity, entity);
	}

	public override void _ExitTree()
	{
		FinishAutosave();
		GraphicsSettings.DrawDistanceChanged -= OnDrawDistancePreferenceChanged;
		GraphicsSettings.HideOutOfViewChanged -= ApplyHideOutOfView;
		_lanServerResponder?.Dispose();
		GetTree().NodeAdded -= OnNodeAdded;
		Multiplayer.PeerConnected -= OnPeerConnected;
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
		Multiplayer.ConnectedToServer -= OnConnectedToServer;
		Multiplayer.ConnectionFailed -= OnConnectionFailed;
		Multiplayer.ServerDisconnected -= OnServerDisconnected;
	}

	private void ApplyHideOutOfView(bool enabled) =>
		TerrainGenerator.Call("set_hide_out_of_view", enabled);

	private void ApplyDrawDistance(int chunks)
	{
		if (TerrainGenerator == null) return;
		TerrainGenerator.Call("set_view_distance_chunks", chunks);
		Clock.SetCloudDrawDistance(TerrainGenerator.Get("stream_region_radius").AsInt32());
		Clock.SetFogDistance(chunks * TerrainGenerator.Get("REGION_SIZE").AsInt32());
	}

	private void OnDrawDistancePreferenceChanged(int chunks)
	{
		if (TerrainGenerator == null) return;
		int effectiveChunks;
		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer())
		{
			_serverDrawDistanceChunks = chunks;
			effectiveChunks = chunks;
			ApplyDrawDistance(effectiveChunks);
			foreach (long peerId in _worldReadyPeers)
				RpcId(peerId, nameof(ReceiveServerDrawDistance), _serverDrawDistanceChunks);
			return;
		}

		effectiveChunks = Multiplayer.HasMultiplayerPeer()
			? Mathf.Min(chunks, _serverDrawDistanceChunks)
			: chunks;
		ApplyDrawDistance(effectiveChunks);
	}

	private void RegisterExistingEntities()
	{
		if (!Multiplayer.IsServer())
			return;

		// Both static and moving bodies register in the entities group.
		foreach (Node node in GetTree().GetNodesInGroup("entities"))
		{
			if (node is PhysicsBody3D entity)
				RegisterEntity(entity);
		}
	}

	private void RegisterEntity(PhysicsBody3D entity)
	{
		if (!IsInsideTree() || !Multiplayer.IsServer() || !GodotObject.IsInstanceValid(entity) ||
			!entity.IsInsideTree() || entity.IsQueuedForDeletion())
			return;

		var health = entity.State()?.Health;
		if (health == null) return;
		ulong instanceId = entity.GetInstanceId();
		if (!_registeredEntities.Add(instanceId)) return;

		void Died() => OnEntityDied(entity);
		void Unregister()
		{
			_registeredEntities.Remove(instanceId);
			entity.TreeExited -= Unregister;
			if (GodotObject.IsInstanceValid(health)) health.Died -= Died;
		}
		health.Died += Died;
		entity.TreeExited += Unregister;
	}

	private void OnEntityDied(PhysicsBody3D entity)
	{
		if (entity is Player || !Multiplayer.IsServer() || !GodotObject.IsInstanceValid(entity))
			return;

		string entityPath = entity.GetPath().ToString();
		if (entity.GetParent() != EnemiesContainer && !_destroyedEntityPaths.Add(entityPath))
			return;

		Rpc(nameof(ReceiveEntityDestroyed), entityPath);
	}

	private void SendDestroyedEntitiesToPeer(long peerId)
	{
		foreach (string entityPath in _destroyedEntityPaths)
			RpcId(peerId, nameof(ReceiveEntityDestroyed), entityPath);
	}

	public void RegisterRestoredDeadEntity(string entityPath)
	{
		if (!string.IsNullOrWhiteSpace(entityPath) && _destroyedEntityPaths.Add(entityPath) &&
			Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer() &&
			Multiplayer.GetPeers().Length > 0)
			Rpc(nameof(ReceiveEntityDestroyed), entityPath);
	}

	public bool TryGetPlayerNickname(long peerId, out string nickname)
	{
		return _playerNicknames.TryGetValue(peerId, out nickname);
	}

	public void RequestConsoleTeleport(string nickname, string[] coordinates)
	{
		if (coordinates == null || coordinates.Length != 3)
			return;
		if (!Multiplayer.HasMultiplayerPeer())
		{
			if (PlayersContainer?.GetNodeOrNull<Player>("1") is Player localPlayer &&
				TryResolveConsoleCoordinates(localPlayer.GlobalPosition, coordinates, out Vector3 position))
			{
				localPlayer.GlobalPosition = position;
				FindLocalConsole()?.Write(L10n.Format("TELEPORTED", position));
			}
			return;
		}
		if (Multiplayer.IsServer())
			ExecuteConsoleTeleport(1, nickname, coordinates);
		else
			RpcId(1, nameof(RequestConsoleTeleportFromClient), nickname, coordinates);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestConsoleTeleportFromClient(string nickname, string[] coordinates)
	{
		if (Multiplayer.IsServer())
			ExecuteConsoleTeleport(Multiplayer.GetRemoteSenderId(), nickname, coordinates);
	}

	private void ExecuteConsoleTeleport(long requesterId, string nickname, string[] coordinates)
	{
		if (coordinates == null || coordinates.Length != 3 || PlayersContainer == null)
			return;
		long targetId = requesterId;
		if (!string.IsNullOrWhiteSpace(nickname) &&
			!string.Equals(nickname, "me", System.StringComparison.OrdinalIgnoreCase))
		{
			targetId = -1;
			foreach (KeyValuePair<long, string> entry in _playerNicknames)
				if (string.Equals(entry.Value, nickname, System.StringComparison.OrdinalIgnoreCase))
				{
					targetId = entry.Key;
					break;
				}
			if (targetId < 1)
			{
				SendConsoleMessage(requesterId, "PLAYER_UNKNOWN", nickname);
				return;
			}
		}
		if (PlayersContainer.GetNodeOrNull<Player>(targetId.ToString()) is not Player target)
		{
			SendConsoleMessage(requesterId, "PLAYER_UNAVAILABLE");
			return;
		}
		if (targetId != 1)
		{
			RpcId(targetId, nameof(ApplyConsoleTeleport), targetId, coordinates);
			SendConsoleMessage(requesterId, "TP_SENT", nickname);
			return;
		}
		if (!TryResolveConsoleCoordinates(target.GlobalPosition, coordinates, out Vector3 destination))
		{
			SendConsoleMessage(requesterId, "TP_INVALID");
			return;
		}
		target.GlobalPosition = destination;
		target.Velocity = Vector3.Zero;
		SendConsoleMessage(requesterId, "TELEPORTED", destination.ToString());
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ApplyConsoleTeleport(long peerId, string[] coordinates)
	{
		if (peerId != Multiplayer.GetUniqueId() ||
			PlayersContainer?.GetNodeOrNull<Player>(peerId.ToString()) is not Player player ||
			!TryResolveConsoleCoordinates(player.GlobalPosition, coordinates, out Vector3 position))
			return;
		player.GlobalPosition = position;
		player.Velocity = Vector3.Zero;
	}

	private void SendConsoleMessage(long peerId, string key, string argument = "", int count = 1)
	{
		if (!Multiplayer.HasMultiplayerPeer() || peerId == Multiplayer.GetUniqueId())
			ReceiveConsoleMessage(key, argument, count);
		else
			RpcId(peerId, nameof(ReceiveConsoleMessage), key, argument, count);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveConsoleMessage(string key, string argument, int count) =>
		FindLocalConsole()?.Write(L10n.Format(key, key == "RECEIVED" ? Tr(argument) : argument, count));

	private GameConsole FindLocalConsole()
	{
		foreach (Node node in GetTree().GetNodesInGroup("players"))
			if (node is Player player && player.IsConsoleOpen &&
				player.playerInputComponent?.HasInputAuthority == true)
				return player.GetNodeOrNull<GameConsole>("GameConsole");
		return null;
	}

	private static bool TryResolveConsoleCoordinates(Vector3 current, string[] coordinates, out Vector3 position)
	{
		position = current;
		if (coordinates == null || coordinates.Length != 3)
			return false;
		float[] origin = { current.X, current.Y, current.Z };
		float[] result = new float[3];
		for (int i = 0; i < 3; i++)
		{
			if (!GameConsole.TryParseCoordinate(coordinates[i], out bool relative, out float value))
				return false;
			result[i] = relative ? origin[i] + value : value;
		}
		position = new Vector3(result[0], result[1], result[2]);
		return true;
	}

	public void RequestSaveWorld()
	{
		if (!Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer())
		{
			_ = SaveActiveWorld();
			return;
		}

		RpcId(1, nameof(RequestSaveWorldFromClient));
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private async void RequestSaveWorldFromClient()
	{
		if (!Multiplayer.IsServer() || Multiplayer.GetRemoteSenderId() <= 1)
			return;

		await SaveActiveWorld();
	}

	public void HostGame()
	{
		var peer = new ENetMultiplayerPeer();
		Error error = peer.CreateServer(Port);

		if (error != Error.Ok)
		{
			GameLogger.Error("NetworkManager", $"Не удалось создать сервер: {error}");
			return;
		}

		Multiplayer.MultiplayerPeer = peer;
		GameLogger.Info("NetworkManager", "Сервер успешно запущен!");
		_lanServerResponder = LanServerDiscovery.StartHost();
		UpdateLanServerAdvertisement();

		NicknameManager.LoadOrCreate();
		_serverDrawDistanceChunks = GraphicsSettings.DrawDistanceChunks;
		Callable.From(InitializeActiveWorld).CallDeferred();
	}

	private async void InitializeActiveWorld()
	{
		LogWorldFlow(
			$"Host world initialization started: server={Multiplayer.IsServer()}, " +
			$"slot={WorldSaveStore.ActiveSlot}, seed={WorldSaveStore.ActiveWorld?.Seed}");
		if (!Multiplayer.IsServer() || WorldSaveStore.ActiveSlot < 1 ||
			WorldSaveStore.ActiveWorld == null)
		{
			LogWorldFlow("Host initialization stopped: server, active slot, or world data is missing.");
			return;
		}

		Vector3 start = SavedSpawnHint(NicknameManager.CurrentNickname);
		if (!await GenerateTerrain(WorldSaveStore.ActiveWorld.Seed, start, WorldSaveStore.ActiveWorld.Rules.LargeCaves))
		{
			LogWorldFlow("Host terrain generation failed; closing multiplayer peer.");
			Multiplayer.MultiplayerPeer?.Close();
			return;
		}

		LogWorldFlow("Host terrain ready; spawning host player.");
		await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
		_playerNicknames[1] = NicknameManager.CurrentNickname;
		SpawnPlayer(1);
		SetPlayerDisplayName(1, NicknameManager.CurrentNickname);
		if (!WorldSaveStore.IsNewWorld)
			WorldSaveStore.RestoreWorld(this);

		Clock.Start(WorldSaveStore.ActiveWorld.TimeSeconds, WorldSaveStore.ActiveWorld.Rules.DayNightCycle);
		_seaLevel = TerrainGenerator.Get("sea_level").AsSingle();
		_worldInitialized = true;
		LogWorldFlow($"Host initialized; peers_waiting_for_terrain={Multiplayer.GetPeers().Length}.");
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		// Loading an existing slot must not immediately overwrite its last save.
		if (WorldSaveStore.IsNewWorld && !await SaveActiveWorld())
			GameLogger.Error("NetworkManager", $"Failed to initialize save slot {WorldSaveStore.ActiveSlot}.");

		foreach (long peerId in Multiplayer.GetPeers())
			InitializePeer(peerId);
	}

	private Vector3 SavedSpawnHint(string nickname)
	{
		if (!WorldSaveStore.TryGetPlayerPosition(nickname, out var saved) || !saved.IsFinite())
			return Vector3.Zero;
		return TerrainGenerator.Call("is_supported_spawn", saved).AsBool() ? saved : Vector3.Zero;
	}

	private async Task<bool> GenerateTerrain(int seed, Vector3 start, bool largeCaves)
	{
		if (TerrainGenerator == null)
		{
			GameLogger.Error("WorldFlow",
				$"TerrainGenerator missing: scene={GetTree().CurrentScene?.SceneFilePath ?? "<null>"}, manager={GetPath()}.");
			return false;
		}

		LogWorldFlow($"Requesting terrain generation: seed={seed}, generator={TerrainGenerator.GetPath()}.");
		Clock.SetWorldSeed(seed);
		int effectiveChunks = Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer()
			? Mathf.Min(GraphicsSettings.DrawDistanceChunks, _serverDrawDistanceChunks)
			: GraphicsSettings.DrawDistanceChunks;
		ApplyDrawDistance(effectiveChunks);
		GetNode<CaveManager>("CaveManager").LargeCaves = largeCaves;
		TerrainGenerator.Call("generate_terrain", seed, start);
		Variant[] result = await ToSignal(TerrainGenerator, "terrain_generated");
		if (result.Length == 0 || !result[0].AsBool())
		{
			GameLogger.Error("WorldFlow", $"Terrain generation failed or returned no result: seed={seed}, result_count={result.Length}.");
			return false;
		}

		LogWorldFlow($"Terrain generation completed: seed={seed}.");
		return true;
	}

	public override void _PhysicsProcess(double delta)
	{
		// Remote players don't run their own physics on the host.
		if (!CanSimulate || _returningToMenu) return;
		CheckWorldHazards(PlayersContainer);
		CheckWorldHazards(EnemiesContainer);
	}

	private void CheckWorldHazards(Node3D actors)
	{
		const float killY = -250f;
		const float lethalDepth = 1f;
		// Both character capsules extend one metre below their origin.
		const float feetOffset = 1f;
		for (int i = actors.GetChildCount() - 1; i >= 0; i--)
		{
			if (actors.GetChild(i) is not AnimatedEntity actor || actor.IsQueuedForDeletion() ||
				actor.Health is not { CurrentHealth: > 0 } health) continue;

			Vector3 position = actor.GlobalPosition;
			if (position.Y > killY)
			{
				if (_seaLevel - (position.Y - feetOffset) < lethalDepth) continue;
				// The ocean only occupies the space above the seabed, never tunnels below it.
				float floor = TerrainGenerator.Call("get_mob_floor", position).AsSingle();
				if (!float.IsFinite(floor) || floor >= _seaLevel || position.Y < floor) continue;
			}
			health.TakeDirectDamage(health.CurrentHealth);
		}
	}

	public override void _Process(double delta)
	{
		if (_autosaveWrite?.IsCompleted == true)
			FinishAutosave();
		if (!_worldInitialized || _returningToMenu || WorldSaveStore.ActiveSlot < 1 ||
			WorldSaveStore.IsNewWorld || !IsActiveServer)
			return;

		if (_autosaveSettings != AutosaveSettings.Current)
		{
			_autosaveSettings = AutosaveSettings.Current;
			_autosaveElapsed = 0;
		}
		if (!_autosaveSettings.Enabled || _autosaveWrite != null) return;
		_autosaveElapsed += delta;
		if (_autosaveElapsed < _autosaveSettings.Minutes * 60) return;
		_autosaveElapsed = 0;
		_autosaveWrite = WorldSaveStore.Autosave(this);
	}

	private void FinishAutosave()
	{
		// During gameplay only consume completed writes. On exit join the pure I/O task.
		if (_autosaveWrite == null) return;
		string error = _autosaveWrite.GetAwaiter().GetResult();
		_autosaveWrite = null;
		if (error != null)
			GameLogger.Error("WorldSaveStore", $"Ошибка автосохранения: {error}");
	}

	public Task<bool> SaveActiveWorld() => SaveActiveWorldWithPreview(true);

	private async Task<bool> SaveActiveWorldWithPreview(bool capturePreview)
	{
		if (WorldSaveStore.ActiveSlot < 1 ||
			(Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer()))
			return false;

		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		// A newer manual save must always win over an in-flight autosave.
		if (_autosaveWrite != null) await _autosaveWrite;
		if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return false;
		Image screenshot = capturePreview && DisplayServer.GetName() != "headless"
			? GetViewport().GetTexture().GetImage() : null;
		bool saved = WorldSaveStore.SaveWorld(this, screenshot);
		if (saved)
		{
			_autosaveElapsed = 0;
			UpdateLanServerAdvertisement(screenshot);
		}
		return saved;
	}

	private void UpdateLanServerAdvertisement(Image screenshot = null)
	{
		if (_lanServerResponder == null)
			return;

		if (screenshot != null)
			_lanWorldIcon = LanServerDiscovery.EncodeWorldIcon(screenshot);

		string worldName = WorldSaveStore.ActiveWorld?.WorldName ?? Tr("MY_WORLD");
		int playerCount = Multiplayer.GetPeers().Length + 1;
		_lanServerResponder.Update(
			NicknameManager.LoadOrCreate(),
			worldName,
			playerCount,
			_lanWorldIcon);
	}

	public void JoinGame(string ip = DefaultIp)
	{
		string host = ip?.Trim() ?? "";
		int port = Port;
		if (host.StartsWith("[", System.StringComparison.Ordinal))
		{
			int closingBracket = host.IndexOf(']');
			if (closingBracket <= 1 || closingBracket + 2 >= host.Length || host[closingBracket + 1] != ':' ||
				!int.TryParse(host[(closingBracket + 2)..], out port))
			{
				GameLogger.Error("NetworkManager", $"Некорректный адрес сервера: {ip}");
				return;
			}
			host = host[1..closingBracket];
		}
		else
		{
			int separator = host.LastIndexOf(':');
			if (separator >= 0)
			{
				if (separator == 0 || separator != host.IndexOf(':') ||
					!int.TryParse(host[(separator + 1)..], out port))
				{
					GameLogger.Error("NetworkManager", $"Некорректный адрес сервера: {ip}");
					return;
				}
				host = host[..separator].Trim();
			}
		}
		if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
		{
			GameLogger.Error("NetworkManager", $"Некорректный адрес сервера: {ip}");
			return;
		}

		var peer = new ENetMultiplayerPeer();
		Error error = peer.CreateClient(host, port);

		if (error != Error.Ok)
		{
			GameLogger.Error("NetworkManager", $"Не удалось подключиться: {error}");
			return;
		}

		Multiplayer.MultiplayerPeer = peer;
		GameLogger.Info("NetworkManager", $"Подключение к {host}:{port}...");
	}

	private void OnPeerConnected(long id)
	{
		LogWorldFlow($"Peer connected: id={id}, server={Multiplayer.IsServer()}, world_initialized={_worldInitialized}.");
		if (!Multiplayer.IsServer())
			return;

		UpdateLanServerAdvertisement();
		if (_worldInitialized)
			InitializePeer(id);
	}

	private void InitializePeer(long id)
	{
		if (!Multiplayer.IsServer() || WorldSaveStore.ActiveWorld == null ||
			!_peersAwaitingWorldReady.Add(id))
			return;

		RpcId(id, nameof(RequestPlayerNickname));
	}

	private void OnPeerDisconnected(long id)
	{
		GameLogger.Info("NetworkManager", $"Игрок отключился: {id}");
		_peersAwaitingWorldReady.Remove(id);
		_worldReadyPeers.Remove(id);
		if (Multiplayer.IsServer())
			UpdateLanServerAdvertisement();
		if (_playerNicknames.TryGetValue(id, out string nickname) &&
			PlayersContainer?.GetNodeOrNull<Player>(id.ToString()) is Player disconnectedPlayer)
		{
			// Save the remote player's last known position before removing its node.
			WorldSaveStore.SavePlayer(disconnectedPlayer, nickname);
			_ = SaveActiveWorld();
		}
		_playerNicknames.Remove(id);
		_pendingPlayerSpawnPositions.Remove(id);
		_pendingPlayerNicknames.Remove(id);

		if (PlayersContainer == null)
			return;

		var playerNode = PlayersContainer.GetNodeOrNull(id.ToString());
		if (playerNode != null)
		{
			PlayersContainer.RemoveChild(playerNode);
			playerNode.QueueFree();
		}
	}

	private void OnConnectedToServer()
	{
		LogWorldFlow($"Client connected to server; waiting for seed. peer_id={Multiplayer.GetUniqueId()}.");
		foreach (Node node in GetTree().GetNodesInGroup("animated_entities"))
			if (node is AnimatedEntity entity)
				entity.RequestHealthSync();
	}

	private void OnConnectionFailed()
	{
		LogWorldFlow("Client connection failed before world initialization.");
		GameLogger.Error("NetworkManager", "Не удалось подключиться к серверу.");
		ReturnToConnectionMenu();
	}

	private void OnServerDisconnected()
	{
		if (Multiplayer.IsServer()) return;
		LogWorldFlow("Server disconnected; returning client to menu.");
		ReturnToConnectionMenu();
	}

	private async void ReturnToConnectionMenu()
	{
		if (_returningToMenu) return;
		_returningToMenu = true;
		if (Multiplayer.MultiplayerPeer != null)
		{
			Multiplayer.MultiplayerPeer.Close();
			Multiplayer.MultiplayerPeer = null;
		}
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Error error = GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
		if (error != Error.Ok)
			GameLogger.Error("NetworkManager", $"Не удалось открыть меню подключения: {error}.");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestPlayerNickname() =>
		RpcId(1, nameof(SubmitPlayerNickname), NicknameManager.LoadOrCreate());

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private async void ReceiveWorldSeed(int seed, Vector3 start, bool largeCaves)
	{
		LogWorldFlow($"Client received terrain seed: {seed}.");
		if (!await GenerateTerrain(seed, start, largeCaves))
		{
			LogWorldFlow($"Client terrain generation failed: seed={seed}; closing connection.");
			Multiplayer.MultiplayerPeer?.Close();
			return;
		}

		LogWorldFlow($"Client terrain ready; sending player-ready acknowledgement: seed={seed}.");
		await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
		RpcId(1, nameof(ConfirmTerrainReady));
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SubmitPlayerNickname(string nickname)
	{
		if (!Multiplayer.IsServer())
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
		if (!_peersAwaitingWorldReady.Contains(senderId) || _playerNicknames.ContainsKey(senderId))
		{
			GameLogger.Warning("NetworkManager", $"Игрок {senderId} прислал данные до готовности мира.");
			return;
		}

		if (!NicknameManager.IsValidNickname(nickname))
		{
			RpcId(senderId, nameof(RejectPlayerNickname), "NICK_INVALID");
			return;
		}

		nickname = NicknameManager.Normalize(nickname);
		foreach (KeyValuePair<long, string> entry in _playerNicknames)
		{
			if (entry.Key != senderId &&
				string.Equals(entry.Value, nickname, System.StringComparison.OrdinalIgnoreCase))
			{
				RpcId(senderId, nameof(RejectPlayerNickname), "NICK_TAKEN");
				return;
			}
		}

		// Reserve the nickname before generation so each peer loads its own saved region.
		_playerNicknames[senderId] = nickname;
		RpcId(senderId, nameof(ReceiveWorldSeed), WorldSaveStore.ActiveWorld.Seed, SavedSpawnHint(nickname),
			WorldSaveStore.ActiveWorld.Rules.LargeCaves);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ConfirmTerrainReady()
	{
		long senderId = Multiplayer.GetRemoteSenderId();
		if (!Multiplayer.IsServer() || !_peersAwaitingWorldReady.Contains(senderId) ||
			!_playerNicknames.TryGetValue(senderId, out string nickname)) return;

		foreach (KeyValuePair<long, string> entry in _playerNicknames)
		{
			if (entry.Key == senderId ||
				PlayersContainer?.GetNodeOrNull<Player>(entry.Key.ToString()) is not Player existingPlayer)
				continue;

			SetPlayerReplicationVisibility(existingPlayer, senderId, true);
			RpcId(senderId, nameof(ReceivePlayerDisplayName), entry.Key, entry.Value);
			RpcId(senderId, nameof(ReceivePlayerSpawnPosition),
				entry.Key, existingPlayer.GlobalPosition);
		}

		_peersAwaitingWorldReady.Remove(senderId);
		_worldReadyPeers.Add(senderId);
		LogWorldFlow($"Peer terrain handshake complete: peer={senderId}, ready_peers={_worldReadyPeers.Count}.");
		LogWorldFlow($"Spawning peer player after terrain-ready acknowledgement: peer={senderId}.");
		SpawnPlayer(senderId);
		SetPlayerDisplayName(senderId, nickname);

		SendBuildingsToPeer(senderId);
		Harvest.SyncPeer(senderId);
		Clock.SyncPeer(senderId);
		RpcId(senderId, nameof(ReceiveServerDrawDistance), _serverDrawDistanceChunks);
		SendPickupsToPeer(senderId);
		SendDestroyedEntitiesToPeer(senderId);
		foreach (Node node in GetTree().GetNodesInGroup("animated_entities"))
			if (node is AnimatedEntity actor && !actor.IsQueuedForDeletion())
				SendAttributes(senderId, actor);
		// Send after terrain generation and player spawn have completed on both peers.
		InventoryService.Instance?.SendSnapshotToPeer(senderId);
	}

	internal void SyncAttributes(AnimatedEntity actor)
	{
		foreach (long peer in _worldReadyPeers)
			SendAttributes(peer, actor);
	}

	private void SendAttributes(long peer, AnimatedEntity actor)
	{
		RpcId(peer, nameof(ReceiveAttributes), GetPathTo(actor), actor.Attributes.Snapshot(),
			actor.Health.CurrentHealth, actor.Attributes.RegenTime, System.Text.Json.JsonSerializer.Serialize(actor.StatusEffects.Capture()));
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveAttributes(NodePath path, float[] values, float health, double regenTime, string effects)
	{
		if (GetNodeOrNull<AnimatedEntity>(path) is not { } actor) return;
		actor.Attributes.ApplySnapshot(values);
		actor.Attributes.SyncRegenPreview(regenTime);
		actor.StatusEffects.Restore(System.Text.Json.JsonSerializer.Deserialize<List<StatusEffectsComponent.State>>(effects));
		actor.Health.SetReplicatedHealth(health);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveServerDrawDistance(int chunks)
	{
		if (Multiplayer.IsServer()) return;
		_serverDrawDistanceChunks = Mathf.Clamp(chunks, GraphicsSettings.MinChunks, GraphicsSettings.MaxChunks);
		int effectiveChunks = Mathf.Min(GraphicsSettings.DrawDistanceChunks, _serverDrawDistanceChunks);
		ApplyDrawDistance(effectiveChunks);
		TerrainGenerator?.Call("set_host_chunk_streaming_enabled", true);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RejectPlayerNickname(string reason)
	{
		GameLogger.Error("NetworkManager", Tr(reason));
		Multiplayer.MultiplayerPeer?.Close();
		GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceivePlayerDisplayName(long peerId, string nickname)
	{
		if (Multiplayer.IsServer())
			return;

		LogWorldFlow($"Received player display name: peer={peerId}.");
		SetPlayerDisplayName(peerId, nickname);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceivePlayerSpawnPosition(long peerId, Vector3 position)
	{
		if (Multiplayer.IsServer())
			return;

		if (peerId < 1 || peerId > int.MaxValue)
		{
			GameLogger.Error("NetworkManager", $"Received invalid player peer ID: {peerId}.");
			return;
		}

		// Only the joining client is guaranteed to have its spawn region loaded.
		if (peerId == Multiplayer.GetUniqueId())
			position = ResolveSurfacePosition(position);

		if (PlayersContainer?.GetNodeOrNull<Player>(peerId.ToString()) is Player player)
		{
			player.GlobalPosition = position;
			LogWorldFlow($"Applied authoritative spawn position: peer={peerId}, position={position}.");
			return;
		}

		_pendingPlayerSpawnPositions[peerId] = position;
		LogWorldFlow($"Queued spawn position until player replication: peer={peerId}, position={position}.");
	}

	private void SetPlayerDisplayName(long peerId, string nickname)
	{
		if (PlayersContainer == null)
			return;

		Node playerNode = PlayersContainer.GetNodeOrNull(peerId.ToString());
		if (playerNode is Entity entity)
			entity.DisplayName = NicknameManager.Normalize(nickname);
		else
			_pendingPlayerNicknames[peerId] = NicknameManager.Normalize(nickname);
	}

	private void SetPlayerReplicationVisibility(Player player, long peerId, bool visible)
	{
		if (peerId < 0 || peerId > int.MaxValue)
		{
			GameLogger.Error("NetworkManager", $"Invalid peer ID for player visibility: {peerId}.");
			return;
		}

		MultiplayerSynchronizer synchronizer =
			player.GetNodeOrNull<MultiplayerSynchronizer>("MultiplayerSynchronizer");
		if (synchronizer == null)
		{
			GameLogger.Error("NetworkManager",
				$"Player '{player.Name}' is missing MultiplayerSynchronizer.");
			return;
		}

		synchronizer.SetVisibilityFor((int)peerId, visible);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveEntityDestroyed(string entityPath)
	{
		if (Multiplayer.IsServer())
			return;

		Node entity = GetNodeOrNull(entityPath);
		if (entity is AnimatedEnemy enemy)
			enemy.OnDied();
		else if (entity != null && !entity.IsQueuedForDeletion())
			entity.QueueFree();
	}

	private void SpawnPlayer(long id)
	{
		Vector3 spawnPosition = GetPlayerSpawnPosition(id);
		if (CreatePlayer(id, spawnPosition))
		{
			if (_playerNicknames.TryGetValue(id, out string nickname))
				WorldSaveStore.RestorePlayerInventory(PlayersContainer.GetNode<Player>(id.ToString()), nickname);
			LogWorldFlow($"Player created: peer={id}, position={spawnPosition}.");
			foreach (long readyPeerId in _worldReadyPeers)
			{
				RpcId(readyPeerId, nameof(ReceivePlayerDisplayName), id,
					_playerNicknames.GetValueOrDefault(id, ""));
				RpcId(readyPeerId, nameof(ReceivePlayerSpawnPosition), id, spawnPosition);
			}
		}
		else
		{
			LogWorldFlow($"Player creation skipped or failed: peer={id}.");
		}
	}

	private Vector3 ResolveSurfacePosition(Vector3 position)
	{
		float height = TerrainGenerator.Call("get_height_at", position).AsSingle();
		// A missing region or an intentional hole has no usable surface height.
		if (float.IsFinite(height) && position.Y < height + 0.8f &&
			GetNodeOrNull<CaveManager>("CaveManager")?.ContainsTunnel(position) != true)
			position.Y = height + 1.5f;
		return position;
	}

	private Vector3 GetPlayerSpawnPosition(long id)
	{
		if (_playerNicknames.TryGetValue(id, out string nickname) &&
			WorldSaveStore.TryGetPlayerPosition(nickname, out Vector3 savedPosition) &&
			savedPosition.IsFinite() && TerrainGenerator.Call("is_supported_spawn", savedPosition).AsBool())
		{
			var cave = GetNodeOrNull<CaveManager>("CaveManager");
			if (cave?.IsBelowEntrance(savedPosition) != true)
			{
				savedPosition = ResolveSurfacePosition(savedPosition);
				LogWorldFlow($"Restoring saved position for player '{nickname}': {savedPosition}.");
				return savedPosition;
			}
			LogWorldFlow($"Saved position {savedPosition} is below the cave entrance; using spawn point.");
		}

		return FreshSpawnPosition(id);
	}

	internal Vector3 FreshSpawnPosition(long id)
	{
		Vector3 spawnPosition = Vector3.Zero;
		if (SpawnPointsContainer != null && SpawnPointsContainer.GetChildCount() > 0)
		{
			var points = SpawnPointsContainer.GetChildren();
			var randomPoint = points[(int)(id % points.Count)] as Node3D;
			if (randomPoint != null)
				spawnPosition = randomPoint.GlobalPosition;
		}

		if (TerrainGenerator != null)
		{
			Variant terrainHeight = TerrainGenerator.Call("get_mob_floor", spawnPosition);
			if (terrainHeight.VariantType == Variant.Type.Float && float.IsFinite(terrainHeight.AsSingle()))
				spawnPosition.Y = terrainHeight.AsSingle() + 1.5f;
		}

		return spawnPosition;
	}

	internal Tween ScheduleRespawn(Player player)
	{
		// Keep the last world preview: GPU readback and PNG encoding stall the death animation.
		_ = SaveActiveWorldWithPreview(false);
		var timer = player.CreateTween();
		timer.TweenInterval(Player.RespawnDelay);
		timer.TweenCallback(Callable.From(() => FinishRespawn(player, player.Health.MaxHealth)));
		return timer;
	}

	internal void RequestInstantRespawn()
	{
		if (IsActiveServer) TryInstantRespawn(1);
		else RpcId(1, nameof(ReceiveInstantRespawnRequest));
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveInstantRespawnRequest()
	{
		int sender = Multiplayer.GetRemoteSenderId();
		if (IsActiveServer && _worldReadyPeers.Contains(sender)) TryInstantRespawn(sender);
	}

	private void TryInstantRespawn(int id)
	{
		var player = PlayersContainer.GetNodeOrNull<Player>(id.ToString());
		if (player?.AwaitingRespawn == true)
			FinishRespawn(player, player.AvailableRespawnHealth);
	}

	private void FinishRespawn(Player player, float health)
	{
		if (!IsActiveServer || player.IsQueuedForDeletion() || !player.AwaitingRespawn) return;
		int id = player.GetMultiplayerAuthority();
		Vector3 spawn = player.RespawnPosition;
		foreach (long peer in _worldReadyPeers)
			if (peer != 1) RpcId(peer, nameof(ReceiveRespawn), id, spawn, health);
		player.Respawn(spawn, health);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveRespawn(int id, Vector3 spawn, float health)
	{
		PlayersContainer.GetNodeOrNull<Player>(id.ToString())?.Respawn(spawn, health);
	}

	private bool CreatePlayer(long id, Vector3 spawnPosition)
	{
		if (PlayersContainer?.GetNodeOrNull(id.ToString()) != null)
			return false;
		if (PlayerScene == null)
		{
			GameLogger.Error("NetworkManager", "PlayerScene не назначена в Инспекторе!");
			return false;
		}

		if (PlayersContainer == null)
		{
			GameLogger.Error("NetworkManager", "PlayersContainer не найден. Проверь узел 'Players' в сцене.");
			return false;
		}

		var player = PlayerScene.Instantiate<Player>();
		player.Name = id.ToString();
		player.SetMultiplayerAuthority((int)id, true);
		player.Position = PlayersContainer.ToLocal(spawnPosition);
		if (Multiplayer.HasMultiplayerPeer())
		{
			if (PlayerSpawner == null)
			{
				GameLogger.Error("NetworkManager", "PlayerSpawner is required for multiplayer player replication.");
				player.Free();
				return false;
			}

			MultiplayerSynchronizer synchronizer =
				player.GetNodeOrNull<MultiplayerSynchronizer>("MultiplayerSynchronizer");
			if (synchronizer == null)
			{
				GameLogger.Error("NetworkManager", $"Player '{id}' is missing MultiplayerSynchronizer.");
				player.Free();
				return false;
			}

			synchronizer.PublicVisibility = false;
		}

		PlayersContainer.AddChild(player, true);
		if (Multiplayer.HasMultiplayerPeer())
		{
			foreach (long peerId in _worldReadyPeers)
				SetPlayerReplicationVisibility(player, peerId, true);
		}

		if (!Multiplayer.HasMultiplayerPeer() ||
			player.GetMultiplayerAuthority() == Multiplayer.GetUniqueId())
			BindTerrainCollisionToPlayer(player);
		return true;
	}

	private void BindTerrainCollisionToPlayer(Player player)
	{
		if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || TerrainGenerator == null)
			return;
		if (Multiplayer.HasMultiplayerPeer() &&
			player.GetMultiplayerAuthority() != Multiplayer.GetUniqueId())
			return;

		Node3D collisionTarget =
			player.GetNodeOrNull<Node3D>("CameraPivot/SpringArm3D/Camera3D") ?? player;
		Variant result = TerrainGenerator.Call("set_collision_target", collisionTarget);
		if (result.VariantType != Variant.Type.Bool || !result.AsBool())
			GameLogger.Error("WorldFlow", $"Failed to bind terrain collision for player {player.Name}.");
		else
			LogWorldFlow($"Bound terrain collision to local camera: peer={player.Name}, target={collisionTarget.GetPath()}.");
	}

	public void SpawnEnemy(Vector3 position)
	{
		if (WorldSaveStore.ActiveWorld?.Rules.AllowMobSpawning == false) return;
		if (!Multiplayer.IsServer())
		{
			GameLogger.Error("NetworkManager", "Enemies can only be spawned by the server.");
			return;
		}

		if (EnemyScene == null || EnemiesContainer == null)
		{
			GameLogger.Error("NetworkManager", "EnemyScene or EnemiesContainer is not assigned.");
			return;
		}

		var enemy = EnemyScene.Instantiate<Node3D>();
		if (enemy is Entity entity && !entity.can_spawn(this, EnemiesContainer.ToGlobal(position)))
		{
			enemy.Free();
			return;
		}
		enemy.Name = $"Enemy_{EnemiesContainer.GetChildCount()}";
		enemy.SetMultiplayerAuthority(1);
		enemy.Position = position;
		EnemiesContainer.AddChild(enemy, true);
	}
}
