using Godot;
using System.Collections.Generic;
using System.Linq;

public partial class NetworkManager
{
	public HarvestSystem Harvest { get; private set; }

	internal static readonly Dictionary<string, string> GiveItems = new(System.StringComparer.OrdinalIgnoreCase)
	{
		["pickaxe"] = "res://inventory/items/equips/pickaxe.tres",
		["axe"] = "res://inventory/items/equips/axe.tres",
		["hammer"] = "res://inventory/items/equips/hammer.tres",
		["sword"] = "res://inventory/items/equips/iron_sword.tres",
		["bow"] = "res://inventory/items/equips/bow.tres",
		["arrow"] = "res://inventory/items/arrow.tres",
		["helmet"] = "res://inventory/items/equips/bronze_helmet.tres",
		["speed_potion"] = "res://inventory/items/speed_potion.tres",
		["strength_potion"] = "res://inventory/items/strength_potion.tres",
		["defense_potion"] = "res://inventory/items/defense_potion.tres",
		["regeneration_potion"] = "res://inventory/items/regeneration_potion.tres",
		["wood"] = "res://inventory/items/wood.tres"
	};

	internal void RequestConsoleGive(string name, int count)
	{
		if (Multiplayer.IsServer())
			GiveToPlayer(1, name, count);
		else
			RpcId(1, nameof(RequestGiveFromClient), name, count);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestGiveFromClient(string name, int count)
	{
		if (Multiplayer.IsServer())
			GiveToPlayer(Multiplayer.GetRemoteSenderId(), name, count);
	}

	private void GiveToPlayer(int peer, string name, int count)
	{
		if (count <= 0 || PlayersContainer.GetNodeOrNull<Player>(peer.ToString()) is not Player player ||
			player.AwaitingRespawn || string.IsNullOrEmpty(name) || !GiveItems.TryGetValue(name, out string path))
			return;
		var item = GD.Load<Item>(path);
		if (item == null)
		{
			SendConsoleMessage(peer, "ITEM_UNAVAILABLE");
			return;
		}
		int remaining = player.Inventory.Add(item, count);
		if (remaining < count)
		{
			InventoryService.Instance.Publish();
			SendConsoleMessage(peer, "RECEIVED", item.DisplayName, count - remaining);
		}
		if (remaining > 0)
			SendConsoleMessage(peer, "INVENTORY_FULL");
	}

	internal void BroadcastHarvest(string change, Vector3 direction)
	{
		foreach (long peer in _worldReadyPeers)
			Harvest.SendChange(peer, change, direction);
	}

	internal void DropResource(Item item, int count, Vector3 position)
	{
		// Start at the drop, below any cave roof. Harvest pickups have gravity disabled.
		const float reach = 4f;
		using var query = PhysicsRayQueryParameters3D.Create(position, position + Vector3.Down * reach, 1);
		var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
		if (hit.Count > 0)
			position.Y = hit["position"].AsVector3().Y + 0.08f;
		else
		{
			// Remote surface players can be outside Terrain3D's camera-centred collision area.
			float height = TerrainGenerator.Call("get_height_at", position).AsSingle();
			if (height <= position.Y && height >= position.Y - reach)
				position.Y = height + 0.08f;
		}
		DropAt(item, count, position);
	}

	internal void DropAt(Item item, int count, Vector3 position)
	{
		var pickup = CreatePickup($"Harvest_{System.Guid.NewGuid():N}", item.ResourcePath, count, position);
		if (pickup != null) PublishPickup(pickup);
	}

	public List<WorldSaveStore.BuildingData> CaptureBuildings()
	{
		var savedBuildings = new List<WorldSaveStore.BuildingData>();
		foreach (var block in Blocks.Instances)
		{
			if (block.Id.StartsWith("Dungeon_")) continue; // Seeded blocks only save damage.
			var position = block.Pose.Origin;
			savedBuildings.Add(new WorldSaveStore.BuildingData
			{
				Name = block.Id, ScenePath = block.Batch.Definition.Path,
				X = position.X, Y = position.Y, Z = position.Z,
				RotationY = block.Pose.Basis.GetEuler().Y, Health = block.Health
			});
		}
		foreach (KeyValuePair<string, Node3D> entry in _buildings)
		{
			Node3D building = entry.Value;
			if (!GodotObject.IsInstanceValid(building) || building.IsQueuedForDeletion() ||
				!_buildingScenePaths.TryGetValue(entry.Key, out string scenePath) || string.IsNullOrEmpty(scenePath))
				continue;

			Vector3 position = building.GlobalPosition;
			var health = building.GetNodeOrNull<HealthComponent>("HealthComponent");
			WorldSaveStore.BuildingData savedBuilding = new()
			{
				Name = entry.Key,
				ScenePath = scenePath,
				Furnace = building is Furnace furnace ? furnace.State with { } : null,
				OwnerRace = building is Chest chest ? chest.OwnerRace : TaskData.Races.None,
				X = position.X,
				Y = position.Y,
				Z = position.Z,
				RotationY = building.GlobalRotation.Y,
				Health = health?.CurrentHealth ?? -1
			};
			savedBuildings.Add(savedBuilding);
		}
		return savedBuildings;
	}

	public void RestoreBuilding(WorldSaveStore.BuildingData savedBuilding)
	{
		if (!Multiplayer.IsServer() || savedBuilding == null || BuildingsContainer == null ||
			Blocks.Contains(savedBuilding.Name) || BuildingsContainer.GetNodeOrNull(savedBuilding.Name) != null)
			return;

		if (savedBuilding.Name.StartsWith("Building_", System.StringComparison.Ordinal) &&
			long.TryParse(savedBuilding.Name.Substring("Building_".Length), out long buildingId))
			_nextBuildingId = System.Math.Max(_nextBuildingId, buildingId);

		// Older saves can reference building types removed from the catalogue.
		if (!ResourceLoader.Exists(savedBuilding.ScenePath)) return;
		PackedScene scene = GD.Load<PackedScene>(savedBuilding.ScenePath);
		if (scene == null)
		{
			GameLogger.Warning("NetworkManager", $"Cannot restore building '{savedBuilding.Name}': scene '{savedBuilding.ScenePath}' is unavailable.");
			return;
		}

		Node3D building = CreateBuilding(scene, savedBuilding.Name,
			new Vector3(savedBuilding.X, savedBuilding.Y, savedBuilding.Z), savedBuilding.RotationY, savedBuilding.Health, true, savedBuilding.OwnerRace);
		if (building is BuildingBatch) return;
		if (building is Furnace furnace) furnace.Apply(savedBuilding.Furnace);
		if (building != null && savedBuilding.Health >= 0)
			building.GetNodeOrNull<HealthComponent>("HealthComponent")?
				.SetReplicatedHealth(savedBuilding.Health);
	}

	public void RestorePickup(string name, string itemPath, int count, Vector3 position)
	{
		if (!Multiplayer.IsServer()) return;
		CreatePickup(name, itemPath, count, position);
	}

	private PickUpObj CreatePickup(string name, string itemPath, int count, Vector3 position)
	{
		if (_pickups.TryGetValue(name, out PickUpObj existing) && GodotObject.IsInstanceValid(existing))
		{
			existing.GlobalPosition = position;
			existing.Slot.ItemCount = count;
			return existing;
		}
		PackedScene scene = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn");
		Item item = GD.Load<Item>(itemPath);
		if (scene == null || item == null) return null;
		PickUpObj pickup = scene.Instantiate<PickUpObj>();
		pickup.Name = name;
		pickup.SettleOnSpawn = false;
		pickup.Slot = new Stack { Item = item, ItemCount = count };
		AddChild(pickup, true);
		pickup.GlobalPosition = position;
		_pickups[name] = pickup;
		return pickup;
	}

	public void PublishPickup(PickUpObj pickup)
	{
		if (!Multiplayer.IsServer() || pickup?.Slot?.Item == null) return;
		_pickups[pickup.Name] = pickup;
		Rpc(nameof(ReceivePickup), pickup.Name, pickup.Slot.Item.ResourcePath,
			pickup.Slot.ItemCount, pickup.GlobalPosition);
	}

	public void SendPickupsToPeer(long peerId)
	{
		foreach (Node node in GetTree().GetNodesInGroup("pickups"))
			if (node is PickUpObj pickup && pickup.Slot?.Item != null)
				RpcId(peerId, nameof(ReceivePickup), pickup.Name, pickup.Slot.Item.ResourcePath,
					pickup.Slot.ItemCount, pickup.GlobalPosition);
	}

	public void RemovePickup(PickUpObj pickup)
	{
		if (!Multiplayer.IsServer() || pickup == null) return;
		string name = pickup.Name;
		_pickups.Remove(name);
		Rpc(nameof(ReceivePickupRemoved), name);
	}

	public void RefreshPickup(PickUpObj pickup)
	{
		if (pickup?.Slot?.Item == null) { RemovePickup(pickup); return; }
		PublishPickup(pickup);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceivePickup(string name, string itemPath, int count, Vector3 position)
	{
		if (!Multiplayer.IsServer()) CreatePickup(name, itemPath, count, position);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceivePickupRemoved(string name)
	{
		if (Multiplayer.IsServer()) return;
		_pickups.Remove(name);
		PickUpObj pickup = GetNodeOrNull<PickUpObj>(name);
		if (pickup != null) pickup.QueueFree();
	}

	public bool SpawnBuilding(PackedScene scene, Vector3 position, float rotationY) =>
		SpawnOwnedBuilding(scene, position, rotationY, TaskData.Races.None);

	internal bool SpawnOwnedBuilding(PackedScene scene, Vector3 position, float rotationY, TaskData.Races race)
	{
		if (!Multiplayer.IsServer() || scene == null || BuildingsContainer == null ||
			string.IsNullOrEmpty(scene.ResourcePath) || !position.IsFinite() || !float.IsFinite(rotationY))
			return false;

		return SpawnNamedBuilding(scene, $"Building_{++_nextBuildingId}", position, rotationY, race: race);
	}

	internal bool SpawnNamedBuilding(PackedScene scene, string buildingId, Vector3 position, float rotationY, float savedHealth = -1, TaskData.Races race = TaskData.Races.None)
	{
		Node3D building = CreateBuilding(scene, buildingId, position, rotationY, savedHealth, race: race);
		if (building == null)
			return false;

		float health = savedHealth >= 0 ? savedHealth : building is BuildingBatch batch ? batch.Definition.MaxHealth :
			building.GetNodeOrNull<HealthComponent>("HealthComponent")?.CurrentHealth ?? -1f;
		foreach (long peer in _worldReadyPeers)
			RpcId(peer, nameof(ReceiveBuildingSpawn), scene.ResourcePath, buildingId, position, rotationY, health, (int)race);
		return true;
	}

	private void SendBuildingsToPeer(long peerId)
	{
		int sentCount = 0;
		// Send the template path once per page, rather than one RPC per wall.
		foreach (var type in Blocks.Instances.GroupBy(block => block.Batch.Definition.Path))
		foreach (var page in type.Chunk(128))
		{
			RpcId(peerId, nameof(ReceiveBlockPage), type.Key, page.Select(b => b.Id).ToArray(),
				page.Select(b => b.Pose.Origin).ToArray(),
				page.Select(b => new Vector2(b.Pose.Basis.GetEuler().Y, b.Health)).ToArray());
			sentCount += page.Length;
		}
		foreach (KeyValuePair<string, Node3D> entry in _buildings)
		{
			Node3D building = entry.Value;
			if (!GodotObject.IsInstanceValid(building) || building.IsQueuedForDeletion())
			{
				GameLogger.Warning("WorldFlow",
					$"Skipping building snapshot entry '{entry.Key}': node is invalid or queued for deletion.");
				continue;
			}

			if (!_buildingScenePaths.TryGetValue(entry.Key, out string scenePath) ||
				string.IsNullOrWhiteSpace(scenePath))
			{
				GameLogger.Error("WorldFlow",
					$"Cannot send building '{entry.Key}': its scene path is missing.");
				continue;
			}

			float health = building.GetNodeOrNull<HealthComponent>("HealthComponent")?.CurrentHealth ?? -1f;
			RpcId(peerId, nameof(ReceiveBuildingSpawn), scenePath, entry.Key,
				building.GlobalPosition, building.GlobalRotation.Y, health, building is Chest chest ? (int)chest.OwnerRace : 0);
			sentCount++;
		}

		LogWorldFlow($"Building snapshot queued: peer={peerId}, sent={sentCount}.");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBlockPage(string path, string[] ids, Vector3[] positions, Vector2[] yawHealth)
	{
		if (Multiplayer.IsServer() || ids.Length != positions.Length || ids.Length != yawHealth.Length) return;
		var scene = GD.Load<PackedScene>(path);
		if (scene == null) return;
		for (int i = 0; i < ids.Length; i++)
			CreateBuilding(scene, ids[i], positions[i], yawHealth[i].X, yawHealth[i].Y);
	}

	private Node3D CreateBuilding(PackedScene scene, string buildingId, Vector3 position, float rotationY, float savedHealth = -1, bool restoring = false, TaskData.Races race = TaskData.Races.None)
	{
		if (Blocks.Contains(buildingId) || BuildingsContainer.GetNodeOrNull(buildingId) != null)
			return null;

		Node3D building = Blocks.Create(scene, buildingId, position, rotationY, savedHealth);
		if (building is BuildingBatch) return building;
		if (building == null)
		{
			GameLogger.Error("NetworkManager", $"Building scene '{scene.ResourcePath}' must have a Node3D root.");
			return null;
		}

		building.Name = buildingId;
		if (building is Chest chest)
		{
			chest.OwnerRace = race;
			if (chest is TreasureChest treasure) treasure.Initialized = restoring;
			// Static chests arrive with the building snapshot, after the peer is ready.
			// The inherited loot spawner synchronizer would send positions before that.
			chest.GetNodeOrNull<MultiplayerSynchronizer>("MultiplayerSynchronizer")?.Free();
		}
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
	private void ReceiveBuildingSpawn(string scenePath, string buildingId, Vector3 position, float rotationY, float health, int race)
	{
		LogWorldFlow($"Received building snapshot entry: id={buildingId}, scene={scenePath}, position={position}.");
		if (Multiplayer.IsServer())
			return;
		if (_buildings.ContainsKey(buildingId) || Blocks.Contains(buildingId))
		{
			LogWorldFlow($"Building snapshot entry already exists locally: id={buildingId}.");
			return;
		}

		PackedScene scene = GD.Load<PackedScene>(scenePath);
		if (scene == null)
		{
			GameLogger.Error("NetworkManager", $"Cannot sync building '{buildingId}': scene '{scenePath}' could not be loaded.");
			return;
		}

		Node3D building = CreateBuilding(scene, buildingId, position, rotationY, health, race: (TaskData.Races)race);
		if (building is BuildingBatch) return;
		if (building != null && health >= 0 &&
			building.GetNodeOrNull<HealthComponent>("HealthComponent") is HealthComponent healthComponent)
			healthComponent.SetReplicatedHealth(health);
		LogWorldFlow($"Building snapshot entry applied: id={buildingId}, created={building != null}.");
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBuildingHealth(string buildingId, float currentHealth)
	{
		if (Multiplayer.IsServer() || Blocks.SetHealth(buildingId, currentHealth) ||
			!_buildings.TryGetValue(buildingId, out Node3D building) ||
			!GodotObject.IsInstanceValid(building))
			return;

		building.GetNodeOrNull<HealthComponent>("HealthComponent")?.SetReplicatedHealth(currentHealth);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveBuildingDestroyed(string buildingId)
	{
		if (Multiplayer.IsServer() || Blocks.Remove(buildingId))
			return;

		_buildingScenePaths.Remove(buildingId);
		if (_buildings.Remove(buildingId, out Node3D building) && GodotObject.IsInstanceValid(building))
			building.QueueFree();
	}

	internal void BroadcastBlockHealth(string id, float health)
	{
		if (id.StartsWith("Dungeon_")) WorldSaveStore.ActiveWorld.DungeonDamage[id] = health;
		SendBlockHealth(id, health);
	}

	internal void UnloadDungeonBlock(string id)
	{
		if (Blocks.Remove(id)) SendBlockHealth(id, 0);
	}

	private void SendBlockHealth(string id, float health)
	{
		foreach (long peer in _worldReadyPeers)
		{
			if (health > 0) RpcId(peer, nameof(ReceiveBuildingHealth), id, health);
			else RpcId(peer, nameof(ReceiveBuildingDestroyed), id);
		}
	}
}
