using Godot;
using System.Collections.Generic;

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
	private readonly Dictionary<long, string> _peerDisplayNames = new();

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
            GD.Print("[AutoStart] Запуск в режиме КЛИЕНТА...");
            JoinGame(DefaultIp);
        }
        else
        {
            GD.Print("[AutoStart] Запуск в режиме ХОСТА...");
            HostGame();
        }
    }

	public void HostGame()
	{
		var peer = new ENetMultiplayerPeer();
		Error error = peer.CreateServer(Port);

		if (error != Error.Ok)
		{
			GD.PrintErr($"Не удалось создать сервер: {error}");
			return;
		}

		Multiplayer.MultiplayerPeer = peer;
		GD.Print("Сервер успешно запущен!");

		// Спавним хоста
		_peerDisplayNames[1] = NicknameService.GetLocalNickname();
		SpawnPlayer(1);
	}

	public void JoinGame(string ip = DefaultIp)
	{
		var peer = new ENetMultiplayerPeer();
		Error error = peer.CreateClient(ip, Port);

		if (error != Error.Ok)
		{
			GD.PrintErr($"Не удалось подключиться: {error}");
			return;
		}

		Multiplayer.MultiplayerPeer = peer;
		GD.Print($"Подключение к {ip}...");
	}

	private void OnPeerConnected(long id)
	{
		GD.Print($"Игрок подключился: {id}");
	}

	private void OnPeerDisconnected(long id)
	{
		GD.Print($"Игрок отключился: {id}");
		_peerDisplayNames.Remove(id);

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
		GD.Print("Подключение к серверу установлено. Ожидаем репликацию игрока...");
		// MultiplayerSpawner replicates the server-created player, including late joins.
		RpcId(1, nameof(RegisterDisplayName), NicknameService.GetLocalNickname());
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
		GD.PrintErr("Не удалось подключиться к серверу.");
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

		foreach ((long peerId, string existingName) in _peerDisplayNames)
		{
			if (peerId != senderId &&
				existingName.Equals(nickname, System.StringComparison.OrdinalIgnoreCase))
			{
				GD.PrintErr($"Nick '{nickname}' is already used by peer {peerId}");
				RpcId(senderId, nameof(ReceiveNicknameRejected),
					$"Nick '{nickname}' is already in use");
				Callable.From(() => Multiplayer.MultiplayerPeer?.DisconnectPeer((int)senderId))
					.CallDeferred();
				return;
			}
		}

		_peerDisplayNames[senderId] = nickname;
		RpcId(senderId, nameof(ReceiveNicknameAccepted), nickname);
		Rpc(nameof(ReceiveDisplayName), senderId, nickname);

		SpawnPlayer(senderId);
		foreach ((long peerId, string peerName) in _peerDisplayNames)
			RpcId(senderId, nameof(ReceiveDisplayName), peerId, peerName);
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
		if (PlayersContainer?.GetNodeOrNull(id.ToString()) != null) return;
		if (PlayerScene == null)
		{
			GD.PrintErr("PlayerScene не назначена в Инспекторе!");
			return;
		}

		if (PlayersContainer == null)
		{
			GD.PrintErr("PlayersContainer не найден. Проверь узел 'Players' в сцене.");
			return;
		}

		var player = PlayerScene.Instantiate<CharacterBody3D>();
		player.Name = id.ToString();
		player.SetMultiplayerAuthority((int)id, true);
		if (player is Entity entity)
		{
			entity.DisplayName = _peerDisplayNames.TryGetValue(id, out string nickname)
				? nickname
				: $"Player_{id.ToString("D6")}";
			entity.GetNodeOrNull<HealthComponent>("HealthComponent")?.Set(
				nameof(HealthComponent.ToDisplayName), true);
		}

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
			GD.PrintErr("Enemies can only be spawned by the server.");
			return;
		}

		if (EnemyScene == null || EnemiesContainer == null)
		{
			GD.PrintErr("EnemyScene or EnemiesContainer is not assigned.");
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
		if (!Multiplayer.IsServer() || scene == null || BuildingsContainer == null)
			return false;
		Node3D building = scene.Instantiate<Node3D>();
		building.Name = $"Building_{BuildingsContainer.GetChildCount() + 1}";
		building.Position = position;
		building.Rotation = new Vector3(0, rotationY, 0);
		BuildingsContainer.AddChild(building, true);
		return true;
	}
}
