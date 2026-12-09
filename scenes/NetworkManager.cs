using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class NetworkManager : Node3D
{
	[Export] public PackedScene PlayerScene;
	[Export] public PackedScene EnemyScene;
	[Export] public Node3D PlayersContainer;
	[Export] public Node3D EnemiesContainer;
	[Export] public Node3D SpawnPointsContainer;
	[Export] public Node3D BuildingsContainer;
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

	public bool TryGetWorldRegionOffset(out Vector2I worldRegionOffset)
	{
		worldRegionOffset = Vector2I.Zero;
		if (TerrainGenerator == null)
		{
			GameLogger.Error("WorldFlow", "Cannot read terrain world offset: TerrainGenerator is missing.");
			return false;
		}

		Variant result = TerrainGenerator.Call("get_world_region_offset");
		if (result.VariantType != Variant.Type.Vector2I)
		{
			GameLogger.Error("WorldFlow", "TerrainGenerator returned an invalid world region offset.");
			return false;
		}

		worldRegionOffset = result.AsVector2I();
		return true;
	}

	private void OnTerrainWorldRebased(Vector2I regionShift)
	{
		if (!Multiplayer.HasMultiplayerPeer() || !Multiplayer.IsServer())
			return;

		LogWorldFlow($"Broadcasting terrain/world rebase: shift={regionShift}, peers={_worldReadyPeers.Count}.");
		foreach (long peerId in _worldReadyPeers)
			RpcId(peerId, nameof(ApplyWorldRebase), regionShift);
	}

	private void OnTerrainWorldRebaseRequested(Vector2I _)
	{
		if (!Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer())
			return;

		RpcId(1, nameof(RequestWorldRebase));
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestWorldRebase()
	{
		if (!Multiplayer.IsServer())
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
		if (!_worldReadyPeers.Contains(senderId) ||
			PlayersContainer?.GetNodeOrNull<Node3D>(senderId.ToString()) is not Node3D player ||
			TerrainGenerator == null)
			return;

		Variant centerResult = TerrainGenerator.Call(
			"get_region_location_for_world_position", player.GlobalPosition);
		if (centerResult.VariantType != Variant.Type.Vector2I)
		{
			GameLogger.Error("WorldFlow",
				$"Unable to calculate terrain rebase location for peer {senderId}.");
			return;
		}

		Vector2I center = centerResult.AsVector2I();
		Variant rebaseResult = TerrainGenerator.Call("rebase_world_at", center);
		if (rebaseResult.VariantType != Variant.Type.Bool || !rebaseResult.AsBool())
		{
			GameLogger.Error("WorldFlow",
				$"Server rejected requested terrain rebase: peer={senderId}, center={center}.");
		}
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ApplyWorldRebase(Vector2I regionShift)
	{
		if (Multiplayer.IsServer() || TerrainGenerator == null)
			return;

		Variant result = TerrainGenerator.Call("apply_world_rebase", regionShift);
		if (result.VariantType != Variant.Type.Bool || !result.AsBool())
		{
			GameLogger.Error("WorldFlow",
				$"Client failed to apply terrain/world rebase: shift={regionShift}.");
		}
	}

	public override void _Ready()
	{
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
		if (TerrainGenerator == null)
			TerrainGenerator = GetNodeOrNull<Node>("TerrainGenerator");
		if (PlayerSpawner == null)
			PlayerSpawner = GetNodeOrNull<MultiplayerSpawner>("PlayerSpawner");
		if (TerrainGenerator != null)
		{
			TerrainGenerator.Connect("world_rebased",
				Callable.From<Vector2I>(OnTerrainWorldRebased));
			TerrainGenerator.Connect("world_rebase_requested",
				Callable.From<Vector2I>(OnTerrainWorldRebaseRequested));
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
		if (node is not Entity entity)
			return;

		if (long.TryParse(entity.Name, out long peerId) &&
			_pendingPlayerNicknames.Remove(peerId, out string nickname))
			SetPlayerDisplayName(peerId, nickname);

		if (entity is Player player &&
			_pendingPlayerSpawnPositions.Remove(peerId, out Vector3 spawnPosition))
			player.GlobalPosition = spawnPosition;

		if (entity is Player localPlayer &&
			(!Multiplayer.HasMultiplayerPeer() ||
			 localPlayer.GetMultiplayerAuthority() == Multiplayer.GetUniqueId()))
			Callable.From(() => BindTerrainCollisionToPlayer(localPlayer)).CallDeferred();

		if (IsActiveServer)
			Callable.From(() => RegisterEntity(entity)).CallDeferred();
	}

	public override void _ExitTree()
	{
		GraphicsSettings.DrawDistanceChanged -= OnDrawDistancePreferenceChanged;
		_lanServerResponder?.Dispose();
		GetTree().NodeAdded -= OnNodeAdded;
		Multiplayer.PeerConnected -= OnPeerConnected;
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
		Multiplayer.ConnectedToServer -= OnConnectedToServer;
		Multiplayer.ConnectionFailed -= OnConnectionFailed;
		Multiplayer.ServerDisconnected -= OnServerDisconnected;
	}

	private void OnDrawDistancePreferenceChanged(int chunks)
	{
		if (TerrainGenerator == null) return;
		int effectiveChunks;
		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer())
		{
			_serverDrawDistanceChunks = chunks;
			effectiveChunks = chunks;
			TerrainGenerator.Call("set_view_distance_chunks", effectiveChunks);
			foreach (long peerId in _worldReadyPeers)
				RpcId(peerId, nameof(ReceiveServerDrawDistance), _serverDrawDistanceChunks);
			return;
		}

		effectiveChunks = Multiplayer.HasMultiplayerPeer()
			? Mathf.Min(chunks, _serverDrawDistanceChunks)
			: chunks;
		TerrainGenerator.Call("set_view_distance_chunks", effectiveChunks);
	}

	private void RegisterExistingEntities()
	{
		if (!Multiplayer.IsServer())
			return;

		foreach (Node node in GetTree().GetNodesInGroup("animated_entities"))
		{
			if (node is Entity entity)
				RegisterEntity(entity);
		}

		RegisterEntityInSubtree(GetTree().Root);
	}

	private void RegisterEntityInSubtree(Node node)
	{
		if (node is Entity entity)
			RegisterEntity(entity);

		foreach (Node child in node.GetChildren())
			RegisterEntityInSubtree(child);
	}

	private void RegisterEntity(Entity entity)
	{
		if (!Multiplayer.IsServer() || !GodotObject.IsInstanceValid(entity) ||
			_registeredEntities.Contains(entity.GetInstanceId()))
			return;

		_registeredEntities.Add(entity.GetInstanceId());
		HealthComponent health = entity.Health ??
			entity.GetNodeOrNull<HealthComponent>("HealthComponent");
		if (health != null)
			health.Died += () => OnEntityDied(entity);
	}

	private void OnEntityDied(Entity entity)
	{
		if (!Multiplayer.IsServer() || !GodotObject.IsInstanceValid(entity))
			return;

		string entityPath = entity.GetPath().ToString();
		if (!_destroyedEntityPaths.Add(entityPath))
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
				FindLocalConsole()?.Write($"Телепортировано в {position}.");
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
				SendConsoleMessage(requesterId, $"Игрок не найден: {nickname}");
				return;
			}
		}
		if (PlayersContainer.GetNodeOrNull<Player>(targetId.ToString()) is not Player target)
		{
			SendConsoleMessage(requesterId, "Целевой игрок сейчас недоступен.");
			return;
		}
		if (targetId != 1)
		{
			RpcId(targetId, nameof(ApplyConsoleTeleport), targetId, coordinates);
			SendConsoleMessage(requesterId, $"Телепортация игрока {nickname} отправлена.");
			return;
		}
		if (!TryResolveConsoleCoordinates(target.GlobalPosition, coordinates, out Vector3 destination))
		{
			SendConsoleMessage(requesterId, "Некорректные координаты телепортации.");
			return;
		}
		target.GlobalPosition = destination;
		SendConsoleMessage(requesterId, $"Телепортировано в {destination}.");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ApplyConsoleTeleport(long peerId, string[] coordinates)
	{
		if (peerId != Multiplayer.GetUniqueId() ||
			PlayersContainer?.GetNodeOrNull<Player>(peerId.ToString()) is not Player player ||
			!TryResolveConsoleCoordinates(player.GlobalPosition, coordinates, out Vector3 position))
			return;
		player.GlobalPosition = position;
	}

	private void SendConsoleMessage(long peerId, string message)
	{
		if (!Multiplayer.HasMultiplayerPeer() || peerId == Multiplayer.GetUniqueId())
			FindLocalConsole()?.Write(message);
		else
			RpcId(peerId, nameof(ReceiveConsoleMessage), message);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveConsoleMessage(string message) => FindLocalConsole()?.Write(message);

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

    private void AutoStartNetwork()
    {
        // Получаем аргументы командной строки через OS
        string[] args = OS.GetCmdlineArgs();

        // Проверяем, передан ли флаг --join или -j
        bool isClient = false;
        foreach (string arg in args)
        {
            if (arg == "--join" || arg == "-j")
            {
                isClient = true;
                break;
            }
        }

        if (isClient)
        {
            GameLogger.Info("NetworkManager", "[AutoStart] Запуск в режиме КЛИЕНТА...");
            JoinGame(DefaultIp);
        }
        else
        {
            GameLogger.Info("NetworkManager", "[AutoStart] Запуск в режиме ХОСТА...");
            HostGame();
        }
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

		var savedWorldOffset = new Vector2I(
			WorldSaveStore.ActiveWorld.WorldRegionOffsetX,
			WorldSaveStore.ActiveWorld.WorldRegionOffsetZ);
		if (!await GenerateTerrain(WorldSaveStore.ActiveWorld.Seed, savedWorldOffset))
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

		_worldInitialized = true;
		LogWorldFlow($"Host initialized; peers_waiting_for_terrain={Multiplayer.GetPeers().Length}.");
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (!await SaveActiveWorld())
			GameLogger.Error("NetworkManager", $"Failed to initialize save slot {WorldSaveStore.ActiveSlot}.");

		foreach (long peerId in Multiplayer.GetPeers())
			InitializePeer(peerId);
	}

	private async Task<bool> GenerateTerrain(int seed, Vector2I worldRegionOffset)
	{
		if (TerrainGenerator == null)
		{
			GameLogger.Error("WorldFlow",
				$"TerrainGenerator missing: scene={GetTree().CurrentScene?.SceneFilePath ?? "<null>"}, manager={GetPath()}.");
			return false;
		}

		LogWorldFlow($"Requesting terrain generation: seed={seed}, generator={TerrainGenerator.GetPath()}.");
		Variant offsetResult = TerrainGenerator.Call("set_world_region_offset", worldRegionOffset);
		if (offsetResult.VariantType != Variant.Type.Bool || !offsetResult.AsBool())
		{
			GameLogger.Error("WorldFlow",
				$"Failed to set initial terrain world offset: {worldRegionOffset}.");
			return false;
		}
		int effectiveChunks = Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer()
			? Mathf.Min(GraphicsSettings.DrawDistanceChunks, _serverDrawDistanceChunks)
			: GraphicsSettings.DrawDistanceChunks;
	TerrainGenerator.Call("set_view_distance_chunks", effectiveChunks);
	TerrainGenerator.Call("generate_terrain", seed);
		Variant[] result = await ToSignal(TerrainGenerator, "terrain_generated");
		if (result.Length == 0 || !result[0].AsBool())
		{
			GameLogger.Error("WorldFlow", $"Terrain generation failed or returned no result: seed={seed}, result_count={result.Length}.");
			return false;
		}

		LogWorldFlow($"Terrain generation completed: seed={seed}.");
		return true;
	}

	public async Task<bool> SaveActiveWorld()
	{
		if (WorldSaveStore.ActiveSlot < 1 ||
			(Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer()))
			return false;

		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Image screenshot = GetViewport().GetTexture().GetImage();
		bool saved = WorldSaveStore.SaveWorld(this, screenshot);
		if (saved)
			UpdateLanServerAdvertisement(screenshot);
		return saved;
	}

	private void UpdateLanServerAdvertisement(Image screenshot = null)
	{
		if (_lanServerResponder == null)
			return;

		if (screenshot != null)
			_lanWorldIcon = LanServerDiscovery.EncodeWorldIcon(screenshot);

		string worldName = WorldSaveStore.ActiveWorld?.WorldName ?? "Мой мир";
		int playerCount = Multiplayer.GetPeers().Length + 1;
		_lanServerResponder.Update(
			NicknameManager.LoadOrCreate(),
			worldName,
			playerCount,
			_lanWorldIcon);
	}

	public void JoinGame(string ip = DefaultIp)
	{
		var peer = new ENetMultiplayerPeer();
		Error error = peer.CreateClient(ip, Port);

		if (error != Error.Ok)
		{
			GameLogger.Error("NetworkManager", $"Не удалось подключиться: {error}");
			return;
		}

		Multiplayer.MultiplayerPeer = peer;
		GameLogger.Info("NetworkManager", $"Подключение к {ip}...");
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

		if (!TryGetWorldRegionOffset(out Vector2I worldRegionOffset))
		{
			_peersAwaitingWorldReady.Remove(id);
			return;
		}

		LogWorldFlow(
			$"Sending terrain seed to peer {id}: seed={WorldSaveStore.ActiveWorld.Seed}, " +
			$"world_offset=({worldRegionOffset.X},{worldRegionOffset.Y}).");
		RpcId(id, nameof(ReceiveWorldSeed), WorldSaveStore.ActiveWorld.Seed,
			worldRegionOffset.X,
			worldRegionOffset.Y);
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
			WorldSaveStore.CapturePlayerPosition(disconnectedPlayer, nickname);
			WorldSaveStore.CapturePlayerInventory(disconnectedPlayer, nickname);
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

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveNicknameRejected(string reason)
	{
		GD.PrintErr($"Подключение отклонено сервером: {reason}");
		Callable.From(ReturnToMainMenu).CallDeferred();
	}

	private void ReturnToMainMenu()
	{
		Multiplayer.MultiplayerPeer = null;
		PackedScene mainMenu = GD.Load<PackedScene>("res://scenes/MainMenu.tscn");
		Node scene = mainMenu?.Instantiate();
		if (scene == null)
		{
			GD.PushError("Не удалось загрузить главное меню после отклонения никнейма.");
			return;
		}
		GetTree().ChangeSceneToPacked(mainMenu);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveNicknameAccepted(string nickname)
	{
		GD.Print($"Сервер подтвердил никнейм: {nickname}");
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
	private async void ReceiveWorldSeed(int seed, int worldOffsetX, int worldOffsetZ)
	{
		var worldRegionOffset = new Vector2I(worldOffsetX, worldOffsetZ);
		LogWorldFlow($"Client received terrain seed: {seed}, world_offset={worldRegionOffset}.");
		if (!await GenerateTerrain(seed, worldRegionOffset))
		{
			LogWorldFlow($"Client terrain generation failed: seed={seed}; closing connection.");
			Multiplayer.MultiplayerPeer?.Close();
			return;
		}

		LogWorldFlow($"Client terrain ready; sending player-ready acknowledgement: seed={seed}.");
		await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
		RpcId(1, nameof(SubmitPlayerNickname), NicknameManager.LoadOrCreate());
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SubmitPlayerNickname(string nickname)
	{
		if (!Multiplayer.IsServer())
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
		LogWorldFlow($"Received player-ready acknowledgement: peer={senderId}.");
		if (!_peersAwaitingWorldReady.Contains(senderId))
		{
			GameLogger.Warning("NetworkManager", $"Игрок {senderId} прислал данные до готовности мира.");
			return;
		}

		if (!NicknameManager.IsValidNickname(nickname))
		{
			RpcId(senderId, nameof(RejectPlayerNickname), "Некорректный никнейм.");
			return;
		}

		nickname = NicknameManager.Normalize(nickname);
		foreach (KeyValuePair<long, string> entry in _playerNicknames)
		{
			if (entry.Key != senderId &&
				string.Equals(entry.Value, nickname, System.StringComparison.OrdinalIgnoreCase))
			{
				RpcId(senderId, nameof(RejectPlayerNickname), "Этот никнейм уже используется.");
				return;
			}
		}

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

		_playerNicknames[senderId] = nickname;
		_peersAwaitingWorldReady.Remove(senderId);
		_worldReadyPeers.Add(senderId);
		LogWorldFlow($"Peer terrain handshake complete: peer={senderId}, ready_peers={_worldReadyPeers.Count}.");
		LogWorldFlow($"Spawning peer player after terrain-ready acknowledgement: peer={senderId}.");
		SpawnPlayer(senderId);
		SetPlayerDisplayName(senderId, nickname);
		if (PlayersContainer?.GetNodeOrNull<Player>(senderId.ToString()) is Player player)
		{
			WorldSaveStore.RestorePlayerInventory(player, nickname);
		}

		SendBuildingsToPeer(senderId);
		RpcId(senderId, nameof(ReceiveServerDrawDistance), _serverDrawDistanceChunks);
		SendPickupsToPeer(senderId);
		SendDestroyedEntitiesToPeer(senderId);
		// Send after terrain generation and player spawn have completed on both peers.
		InventoryService.Instance?.SendSnapshotToPeer(senderId);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveServerDrawDistance(int chunks)
	{
		if (Multiplayer.IsServer()) return;
		_serverDrawDistanceChunks = Mathf.Clamp(chunks, GraphicsSettings.MinChunks, GraphicsSettings.MaxChunks);
		int effectiveChunks = Mathf.Min(GraphicsSettings.DrawDistanceChunks, _serverDrawDistanceChunks);
		TerrainGenerator?.Call("set_view_distance_chunks", effectiveChunks);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RejectPlayerNickname(string reason)
	{
		GameLogger.Error("NetworkManager", $"Подключение отклонено: {reason}");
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
		if (entity != null && !entity.IsQueuedForDeletion())
			entity.QueueFree();
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RegisterDisplayName(string requestedName)
	{
		if (!Multiplayer.IsServer())
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
		if (senderId < 1)
			return;

		string nickname = NicknameService.NormalizeNickname(requestedName);
		if (!NicknameService.IsValidNickname(nickname))
			nickname = $"Player_{senderId.ToString("D6")}";

		foreach (KeyValuePair<long, string> entry in _playerNicknames)
		{
			if (entry.Key != senderId && entry.Value.Equals(nickname, System.StringComparison.OrdinalIgnoreCase))
			{
				GD.PrintErr($"Nick '{nickname}' is already used by peer {entry.Key}");
				RpcId(senderId, nameof(ReceiveNicknameRejected), $"Nick '{nickname}' is already in use");
				Callable.From(() => Multiplayer.MultiplayerPeer?.DisconnectPeer((int)senderId)).CallDeferred();
				return;
			}
		}

		_playerNicknames[senderId] = nickname;
		RpcId(senderId, nameof(ReceiveNicknameAccepted), nickname);
		Rpc(nameof(ReceiveDisplayName), senderId, nickname);
		SpawnPlayer(senderId);

		foreach (KeyValuePair<long, string> entry in _playerNicknames)
			RpcId(senderId, nameof(ReceiveDisplayName), entry.Key, entry.Value);
	}
	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveDisplayName(long peerId, string nickname)
	{
		if (Multiplayer.GetRemoteSenderId() != 1)
			return;

		string normalized = NicknameService.NormalizeNickname(nickname);
		if (!NicknameService.IsValidNickname(normalized))
			return;

		if (PlayersContainer?.GetNodeOrNull(peerId.ToString()) is Entity entity)
			entity.DisplayName = normalized;
	}

	private void SpawnPlayer(long id)
	{
		Vector3 spawnPosition = GetPlayerSpawnPosition(id);
		if (CreatePlayer(id, spawnPosition))
		{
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

	private Vector3 GetPlayerSpawnPosition(long id)
	{
		if (_playerNicknames.TryGetValue(id, out string nickname) &&
			WorldSaveStore.TryGetPlayerPosition(nickname, out Vector3 savedPosition))
		{
			LogWorldFlow($"Restoring saved position for player '{nickname}': {savedPosition}.");
			return savedPosition;
		}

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
			Variant terrainHeight = TerrainGenerator.Call("get_height_at", spawnPosition);
			if (terrainHeight.VariantType == Variant.Type.Float)
				spawnPosition.Y = terrainHeight.AsSingle() + 1.5f;
		}

		return spawnPosition;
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
		enemy.Name = $"Enemy_{EnemiesContainer.GetChildCount()}";
		enemy.SetMultiplayerAuthority(1);
		enemy.Position = position;
		EnemiesContainer.AddChild(enemy, true);
	}
}
