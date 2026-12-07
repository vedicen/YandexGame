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

	private const int Port = 7000;
	private const string DefaultIp = "127.0.0.1";
	private readonly Dictionary<string, Node3D> _buildings = new();
	private readonly Dictionary<string, string> _buildingScenePaths = new();
	private readonly Dictionary<long, string> _playerNicknames = new();
	private readonly HashSet<string> _destroyedEntityPaths = new();
	private readonly HashSet<ulong> _registeredEntities = new();
	private long _nextBuildingId;
	private LanServerDiscovery.HostResponder _lanServerResponder;
	private byte[] _lanWorldIcon = System.Array.Empty<byte>();

	public override void _Ready()
	{
		AddChild(new InventoryService { Name = "InventoryService" });
		Multiplayer.PeerConnected += OnPeerConnected;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		Multiplayer.ConnectedToServer += OnConnectedToServer;
		Multiplayer.ConnectionFailed += OnConnectionFailed;

		if (PlayersContainer == null)
			PlayersContainer = GetNodeOrNull<Node3D>("Players");

		if (EnemiesContainer == null)
			EnemiesContainer = GetNodeOrNull<Node3D>("Enemies");

		if (SpawnPointsContainer == null)
			SpawnPointsContainer = GetNodeOrNull<Node3D>("SpawnPoints");
		if (BuildingsContainer == null)
			BuildingsContainer = GetNodeOrNull<Node3D>("Buildings");

		GetTree().NodeAdded += OnNodeAdded;
		Callable.From(RegisterExistingEntities).CallDeferred();

		switch (WorldSaveStore.ConsumeStartupAction())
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
		if (node is Entity entity && Multiplayer.IsServer())
			Callable.From(() => RegisterEntity(entity)).CallDeferred();
	}

	public override void _ExitTree()
	{
		_lanServerResponder?.Dispose();
		GetTree().NodeAdded -= OnNodeAdded;
		Multiplayer.PeerConnected -= OnPeerConnected;
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
		Multiplayer.ConnectedToServer -= OnConnectedToServer;
		Multiplayer.ConnectionFailed -= OnConnectionFailed;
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

		// Спавним хоста
		NicknameManager.LoadOrCreate();
		SpawnPlayer(1);
		SetPlayerDisplayName(1, NicknameManager.CurrentNickname);
		_playerNicknames[1] = NicknameManager.CurrentNickname;
		Callable.From(InitializeActiveWorld).CallDeferred();
	}

	private async void InitializeActiveWorld()
	{
		if (!Multiplayer.IsServer() || WorldSaveStore.ActiveSlot < 1)
			return;

		if (!WorldSaveStore.IsNewWorld)
			WorldSaveStore.RestoreWorld(this);

		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (!await SaveActiveWorld())
			GameLogger.Error("NetworkManager", $"Failed to initialize save slot {WorldSaveStore.ActiveSlot}.");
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

	public List<WorldSaveStore.BuildingData> CaptureBuildings()
	{
		var savedBuildings = new List<WorldSaveStore.BuildingData>();
		foreach (KeyValuePair<string, Node3D> entry in _buildings)
		{
			Node3D building = entry.Value;
			if (!GodotObject.IsInstanceValid(building) || building.IsQueuedForDeletion() ||
				string.IsNullOrEmpty(_buildingScenePaths.GetValueOrDefault(entry.Key)))
				continue;

			WorldSaveStore.BuildingData savedBuilding = new()
			{
				Name = entry.Key,
				ScenePath = _buildingScenePaths[entry.Key],
				X = building.GlobalPosition.X,
				Y = building.GlobalPosition.Y,
				Z = building.GlobalPosition.Z,
				RotationY = building.GlobalRotation.Y,
				Health = building.GetNodeOrNull<HealthComponent>("HealthComponent")?.CurrentHealth ?? -1
			};
			savedBuildings.Add(savedBuilding);
		}
		return savedBuildings;
	}

	public void RestoreBuilding(WorldSaveStore.BuildingData savedBuilding)
	{
		if (!Multiplayer.IsServer() || savedBuilding == null || BuildingsContainer == null ||
			BuildingsContainer.GetNodeOrNull(savedBuilding.Name) != null)
			return;

		if (savedBuilding.Name.StartsWith("Building_", System.StringComparison.Ordinal) &&
			long.TryParse(savedBuilding.Name.Substring("Building_".Length), out long buildingId))
			_nextBuildingId = System.Math.Max(_nextBuildingId, buildingId);

		PackedScene scene = GD.Load<PackedScene>(savedBuilding.ScenePath);
		if (scene == null)
		{
			GameLogger.Warning("NetworkManager", $"Cannot restore building '{savedBuilding.Name}': scene '{savedBuilding.ScenePath}' is unavailable.");
			return;
		}

		Node3D building = CreateBuilding(scene, savedBuilding.Name,
			new Vector3(savedBuilding.X, savedBuilding.Y, savedBuilding.Z), savedBuilding.RotationY);
		if (building != null && savedBuilding.Health >= 0)
			building.GetNodeOrNull<HealthComponent>("HealthComponent")?
				.SetReplicatedHealth(savedBuilding.Health);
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
		GameLogger.Info("NetworkManager", $"Игрок подключился: {id}");
		if (!Multiplayer.IsServer())
			return;

		UpdateLanServerAdvertisement();
		SendBuildingsToPeer(id);
		SendDestroyedEntitiesToPeer(id);
		RpcId(id, nameof(RequestPlayerNickname));
	}

	private void OnPeerDisconnected(long id)
	{
		GameLogger.Info("NetworkManager", $"Игрок отключился: {id}");
		if (Multiplayer.IsServer())
			UpdateLanServerAdvertisement();
		if (_playerNicknames.TryGetValue(id, out string nickname) &&
			PlayersContainer?.GetNodeOrNull<Player>(id.ToString()) is Player disconnectedPlayer)
		{
			WorldSaveStore.CapturePlayerInventory(disconnectedPlayer, nickname);
			_ = SaveActiveWorld();
		}
		_playerNicknames.Remove(id);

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
		GameLogger.Info("NetworkManager", "Подключение к серверу установлено. Ожидаем репликацию игрока...");
		// MultiplayerSpawner replicates the server-created player, including late joins.
		foreach (Node node in GetTree().GetNodesInGroup("animated_entities"))
			if (node is AnimatedEntity entity)
				entity.RequestHealthSync();
	}

	private void OnConnectionFailed()
	{
		GameLogger.Error("NetworkManager", "Не удалось подключиться к серверу.");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestPlayerNickname()
	{
		RpcId(1, nameof(SubmitPlayerNickname), NicknameManager.LoadOrCreate());
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SubmitPlayerNickname(string nickname)
	{
		if (!Multiplayer.IsServer())
			return;

		long senderId = Multiplayer.GetRemoteSenderId();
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

		_playerNicknames[senderId] = nickname;
		SpawnPlayer(senderId);
		SetPlayerDisplayName(senderId, nickname);
		if (PlayersContainer?.GetNodeOrNull<Player>(senderId.ToString()) is Player player)
			WorldSaveStore.RestorePlayerInventory(player, nickname);

		foreach (KeyValuePair<long, string> entry in _playerNicknames)
			RpcId(senderId, nameof(ReceivePlayerDisplayName), entry.Key, entry.Value);

		Rpc(nameof(ReceivePlayerDisplayName), senderId, nickname);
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
		SetPlayerDisplayName(peerId, nickname);
	}

	private void SetPlayerDisplayName(long peerId, string nickname)
	{
		if (PlayersContainer == null)
			return;

		Node playerNode = PlayersContainer.GetNodeOrNull(peerId.ToString());
		if (playerNode is Entity entity)
			entity.display_name = NicknameManager.Normalize(nickname);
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

	private void SpawnPlayer(long id)
	{
		if (PlayersContainer?.GetNodeOrNull(id.ToString()) != null) return;
		if (PlayerScene == null)
		{
			GameLogger.Error("NetworkManager", "PlayerScene не назначена в Инспекторе!");
			return;
		}

		if (PlayersContainer == null)
		{
			GameLogger.Error("NetworkManager", "PlayersContainer не найден. Проверь узел 'Players' в сцене.");
			return;
		}

		var player = PlayerScene.Instantiate<CharacterBody3D>();
		player.Name = id.ToString();
		player.SetMultiplayerAuthority((int)id, true);

		Vector3 spawnPosition = Vector3.Zero;
		if (SpawnPointsContainer != null && SpawnPointsContainer.GetChildCount() > 0)
		{
			var points = SpawnPointsContainer.GetChildren();
			var randomPoint = points[(int)(id % points.Count)] as Node3D;
			if (randomPoint != null)
				spawnPosition = randomPoint.GlobalPosition;
		}

		player.Position = PlayersContainer.ToLocal(spawnPosition);
		PlayersContainer.AddChild(player, true);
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

	public bool SpawnBuilding(PackedScene scene, Vector3 position, float rotationY)
	{
		if (!Multiplayer.IsServer() || scene == null || BuildingsContainer == null ||
			string.IsNullOrEmpty(scene.ResourcePath))
			return false;

		string buildingId = $"Building_{++_nextBuildingId}";
		Node3D building = CreateBuilding(scene, buildingId, position, rotationY);
		if (building == null)
			return false;

		float health = building.GetNodeOrNull<HealthComponent>("HealthComponent")?.CurrentHealth ?? -1f;
		Rpc(nameof(ReceiveBuildingSpawn), scene.ResourcePath, buildingId, position, rotationY, health);
		return true;
	}

	private void SendBuildingsToPeer(long peerId)
	{
		foreach (KeyValuePair<string, Node3D> entry in _buildings)
		{
			Node3D building = entry.Value;
			if (!GodotObject.IsInstanceValid(building) || building.IsQueuedForDeletion())
				continue;

			float health = building.GetNodeOrNull<HealthComponent>("HealthComponent")?.CurrentHealth ?? -1f;
			RpcId(peerId, nameof(ReceiveBuildingSpawn), _buildingScenePaths[entry.Key], entry.Key,
				building.GlobalPosition, building.GlobalRotation.Y, health);
		}
	}

	private Node3D CreateBuilding(PackedScene scene, string buildingId, Vector3 position, float rotationY)
	{
		if (BuildingsContainer.GetNodeOrNull(buildingId) != null)
			return null;

		Node3D building = scene.Instantiate<Node3D>();
		if (building == null)
		{
			GameLogger.Error("NetworkManager", $"Building scene '{scene.ResourcePath}' must have a Node3D root.");
			return null;
		}

		building.Name = buildingId;
		BuildingsContainer.AddChild(building, true);
		building.GlobalPosition = position;
		building.GlobalRotation = new Vector3(0, rotationY, 0);
		_buildings.Add(buildingId, building);
		_buildingScenePaths.Add(buildingId, scene.ResourcePath);

		if (Multiplayer.IsServer() && building.GetNodeOrNull<HealthComponent>("HealthComponent") is HealthComponent health)
		{
			health.HealthChanged += (currentHealth, _) =>
			{
				if (_buildings.ContainsKey(buildingId))
					Rpc(nameof(ReceiveBuildingHealth), buildingId, currentHealth);
			};
			health.Died += () => OnBuildingDestroyed(buildingId);
		}

		return building;
	}

	private void OnBuildingDestroyed(string buildingId)
	{
		if (!Multiplayer.IsServer() || !_buildings.Remove(buildingId))
			return;

		_buildingScenePaths.Remove(buildingId);
		Rpc(nameof(ReceiveBuildingDestroyed), buildingId);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBuildingSpawn(string scenePath, string buildingId, Vector3 position, float rotationY, float health)
	{
		if (Multiplayer.IsServer() || _buildings.ContainsKey(buildingId))
			return;

		PackedScene scene = GD.Load<PackedScene>(scenePath);
		if (scene == null)
		{
			GameLogger.Error("NetworkManager", $"Cannot sync building '{buildingId}': scene '{scenePath}' could not be loaded.");
			return;
		}

		Node3D building = CreateBuilding(scene, buildingId, position, rotationY);
		if (building != null && health >= 0 &&
			building.GetNodeOrNull<HealthComponent>("HealthComponent") is HealthComponent healthComponent)
			healthComponent.SetReplicatedHealth(health);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBuildingHealth(string buildingId, float currentHealth)
	{
		if (Multiplayer.IsServer() || !_buildings.TryGetValue(buildingId, out Node3D building) ||
			!GodotObject.IsInstanceValid(building))
			return;

		building.GetNodeOrNull<HealthComponent>("HealthComponent")?.SetReplicatedHealth(currentHealth);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBuildingDestroyed(string buildingId)
	{
		if (Multiplayer.IsServer())
			return;

		_buildingScenePaths.Remove(buildingId);
		if (_buildings.Remove(buildingId, out Node3D building) && GodotObject.IsInstanceValid(building))
			building.QueueFree();
	}
}
