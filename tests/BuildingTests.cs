using Godot;
using System;
using System.Linq;

public partial class BuildingTests : Node
{
	public override async void _Ready()
	{
		try
		{
			Check(OS.GetUserDataDir().StartsWith("/tmp/yg-test-", StringComparison.Ordinal), "Use isolated test profile");
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var scene = GD.Load<PackedScene>("res://scenes/base_scene.tscn");
			var world = scene.Instantiate<NetworkManager>();
			AddChild(world);
			WorldSaveStore.PrepareNewWorld(1, seed: 1538972647);
			WorldSaveStore.ConsumeStartupAction();
			var window = GD.Load<PackedScene>("res://entity/buildings/StoneWindow.tscn");
			for (int i = 0; i < 6; i++)
				Check(world.SpawnBuilding(window, Vector3.Right * (i * 3 + 1), 0), "Window placement");
			var batch = world.Blocks.Instances.First().Batch;
			Check(batch.FromShape(23).Id == "Building_6", "Window parts mapped to wrong ID");
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			batch.Hit(batch.FromShape(0), 100, ToolType.Axe);
			batch.Hit(batch.FromShape(4), 100, ToolType.Pickaxe);
			batch.Hit(batch.FromShape(5), 100, ToolType.Pickaxe);
			batch.Hit(batch.FromShape(23), 12, ToolType.Pickaxe);
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			Check(batch.FromShape(4).Id == "Building_6" && batch.FromShape(7).Health == 38, "Compaction or deferred hit");
			Check(batch.GetParent<MultiMeshInstance3D>().Multimesh.VisibleInstanceCount == 5, "Renderer count");
			world.Blocks.SetHealth("Building_6", 38);
			var debris = world.Blocks.GetChildren().OfType<CpuParticles3D>().OrderBy(p => p.GlobalPosition.X).ToArray();
			Check(debris.Length == 2 && Mathf.IsEqualApprox(debris[0].GlobalPosition.X, 4) &&
				Mathf.IsEqualApprox(debris[1].GlobalPosition.X, 16) && debris.All(p =>
				((StandardMaterial3D)p.Mesh.SurfaceGetMaterial(0)).AlbedoTexture == GD.Load<Texture2D>("res://textures/granite.tres")),
				"One burst per damaging hit, including destruction, but not repeated health updates");
			Check(Ray(world, 4) == null && Ray(world, 16)?.Id == "Building_6", "Stale physics after removal");
			var wall = GD.Load<PackedScene>("res://entity/buildings/StoneWall.tscn");
			Check(world.SpawnBuilding(wall, new Vector3(-32.1f, 0, 0), 0), "Negative chunk");
			Check(world.Blocks.TrySnap(new Transform3D(Basis.Identity, new Vector3(-30, 0, 0)),
				[Vector3.Left], out var delta) && delta.DistanceTo(Vector3.Left * 0.1f) < 0.00001f, $"Cross-boundary snap: {delta}");
			foreach (string name in new[] { "entity/buildings/WoodenWindow", "entity/buildings/platform",
				"entity/buildings/stayers", "building/blueprints/WoodenHighRoof" })
				Check(world.SpawnBuilding(GD.Load<PackedScene>($"res://{name}.tscn"),
					Vector3.Back * (world.Blocks.Instances.Count() * 4), 0.25f), name);
			Check(WorldSaveStore.SaveWorld(world, null), "Save");
			world.Free();
			Check(WorldSaveStore.PrepareSavedWorld(1), "Read");
			WorldSaveStore.ConsumeStartupAction();
			world = scene.Instantiate<NetworkManager>();
			AddChild(world);
			WorldSaveStore.RestoreWorld(world);
			var saved = world.CaptureBuildings().ToDictionary(b => b.Name);
			Check(saved.Count == 10 && !saved.ContainsKey("Building_2") && saved["Building_6"].Health == 38 &&
				Mathf.IsEqualApprox(saved["Building_11"].RotationY, 0.25f), "Block state round trip");
			Check(world.SpawnBuilding(wall, Vector3.Zero, 0) && world.Blocks.Contains("Building_12"), "Restored ID counter");
			var hammer = GD.Load<Hammer>("res://inventory/items/equips/hammer.tres");
			var wood = GD.Load<Item>("res://inventory/items/wood.tres");
			var wooden = hammer.Blueprints.Where(b => b.DisplayName.StartsWith("BUILD_WOOD_")).ToArray();
			Check(wooden.Length == 4, "Wooden hammer recipes");
			foreach (var recipe in wooden)
			{
				Check(recipe.Costs.Single().Item == wood && recipe.Costs.Single().ItemCount == 1, recipe.DisplayName);
				Check(world.SpawnNamedBuilding(recipe.BuildingScene, recipe.DisplayName,
					new Vector3(-20, 0, world.Blocks.Instances.Count() * 4), 0), recipe.DisplayName);
				var block = world.Blocks.Instances.Single(b => b.Id == recipe.DisplayName);
				Check(block.Batch.Definition.Material is ShaderMaterial, "Missing plank material");
				block.Batch.Hit(block, block.Health, ToolType.Pickaxe);
			}
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			foreach (var recipe in wooden)
			{
				var block = world.Blocks.Instances.Single(b => b.Id == recipe.DisplayName);
				block.Batch.Hit(block, block.Health, ToolType.Axe);
			}
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			Check(wooden.All(b => !world.Blocks.Contains(b.DisplayName)), "Axe did not destroy wooden blocks");
			var chips = world.Blocks.GetChildren().OfType<CpuParticles3D>().ToArray();
			Check(chips.Length == wooden.Length && chips.All(p =>
				((StandardMaterial3D)p.Mesh.SurfaceGetMaterial(0)).AlbedoTexture == GD.Load<Texture2D>("res://textures/wood_chip.svg")),
				"Wood chips must outlive the removed batches");
			var pickup = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn").Instantiate<PickUpObj>();
			var stone = GD.Load<Item>("res://inventory/items/stone.tres");
			pickup.Slot = new Stack { Item = stone, ItemCount = 3 };
			pickup.Position = Vector3.Up * 5;
			world.AddChild(pickup);
			for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			Check(pickup.GlobalPosition.Y is > 2 and < 2.2f && !pickup.IsPhysicsProcessing(), "Pickup landing on wall");
			var actor = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Goblin/enemy_goblin.tscn").Instantiate<AnimatedEnemy>();
			actor.Position = pickup.Position + Vector3.Right;
			world.AddChild(actor);
			var before = InventoryService.CountItem(actor.Inventory, stone);
			Check(InventoryService.Instance.PickupForEntity(actor, pickup) &&
				InventoryService.CountItem(actor.Inventory, stone) == before + 3 && !pickup.IsInsideTree(), "NPC pickup");
			CheckHammerInteractions(world, stone);
			var tool = GD.Load<Tool>("res://inventory/items/equips/pickaxe.tres");
			var pickaxe = tool.HandItemScene.Instantiate<WeaponScene>();
			pickaxe.Position = new Vector3(10, 20, 10);
			world.AddChild(pickaxe);
			pickaxe.ConfigureCombat(actor, tool);
			Check(world.SpawnNamedBuilding(wall, "Dungeon_test_wall", pickaxe.Position, 0, tool.Damage), "Test wall");
			pickaxe.BeginSwing();
			await ToSignal(GetTree().CreateTimer(tool.WindupTime + 0.15, processInPhysics: true), SceneTreeTimer.SignalName.Timeout);
			pickaxe.EndSwing();
			Check(!world.Blocks.Contains("Dungeon_test_wall"), "Pickaxe swing did not break the wall");
			pickaxe.Free();
			await CheckCampHouses(world);
			GD.Print("BuildingTests: all checks passed.");
			GetTree().Quit();
		}
		catch (Exception error)
		{
			GD.PushError(error.ToString());
			GetTree().Quit(1);
		}
	}

	private async System.Threading.Tasks.Task CheckCampHouses(NetworkManager world)
	{
		var camp = GD.Load<CampData>("res://scenes/world gen/dungeon/Camp.tres");
		foreach (var rule in camp.Buildings)
		{
			var origin = new Vector3(30, 20, 40);
			const float yaw = 0.7f;
			var pose = new Transform3D(new Basis(Vector3.Up, yaw), origin);
			var parts = CampGenerator.Expand(new(rule.Scene, origin, yaw, "0")).ToArray();
			foreach (var part in parts)
				Check(world.SpawnNamedBuilding(part.Scene, "Dungeon_test_" + part.Key, part.Position, part.Yaw),
					$"Failed to place {part.Key}");
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			Godot.Collections.Dictionary Cast(Vector3 from, Vector3 to)
			{
				using var ray = PhysicsRayQueryParameters3D.Create(pose * from, pose * to);
				return world.GetWorld3D().DirectSpaceState.IntersectRay(ray);
			}
			float stairsX = (pose.Inverse() * parts.Single(p => p.Key == "0_Stairs").Position).X;
			float doorX = stairsX + 4;
			Check(Cast(new(doorX, 1, 3), new(doorX, 1, 1)).Count == 0, "Blocked house entrance");
			Check(Cast(new(doorX - 2, 1, 3), new(doorX - 2, 1, 1)).Count == 0 &&
				Cast(new(doorX - 2, 0.3f, 3), new(doorX - 2, 0.3f, 1)).Count > 0, "Window opening");
			var ramp = Cast(new(stairsX, 3, 1), new(stairsX, -1, 1));
			Check(ramp["normal"].AsVector3().Dot(Vector3.Up) > Mathf.Cos(Mathf.Pi / 4), "Stairs too steep");
			foreach (var part in parts) world.UnloadDungeonBlock("Dungeon_test_" + part.Key);
		}
	}

	private static void CheckHammerInteractions(NetworkManager world, Item stone)
	{
		var player = GD.Load<PackedScene>("res://entity/Player/player.tscn").Instantiate<Player>();
		player.Name = "1";
		world.GetNode("Players").AddChild(player);
		var hammer = GD.Load<Hammer>("res://inventory/items/equips/hammer.tres");
		player.Equipment.Slots[0] = new Stack { Item = hammer, ItemCount = 1 };
		player.Equipment.NotifyChanged();
		player.Inventory.Add(stone, 5);
		using var key = new InputEventKey { PhysicalKeycode = Key.E, Pressed = true };
		using var menu = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true };
		player.Inventory.Add(GD.Load<Item>("res://inventory/items/wood.tres"), 2);
		var preview = new PlayerBuildingController();
		preview.Configure(player, player.GetNode<Camera3D>("CameraPivot/SpringArm3D/Camera3D"));
		foreach (string id in new[] { "BUILD_STAIRS", "BUILD_WOOD_STAIRS", "BUILD_PLATFORM" })
		{
			var recipe = hammer.Blueprints.Single(b => b.DisplayName == id);
			var source = recipe.BuildingScene.Instantiate<BuildingSource>();
			var offset = id == "BUILD_PLATFORM" ? source.StartOffset : source.GetNode<Node3D>("Pivot/StartPoint").Position;
			source.Free();
			player._Input(menu);
			preview.Select(recipe);
			preview.Rotate(1);
			preview.Update(1f / 60);
			var anchor = preview.Ghost.GetNode<Node3D>("Pivot/StartPoint");
			var expected = offset.Rotated(Vector3.Up, player.BuildViewYaw);
			Check((anchor.GlobalPosition - preview.Ghost.GlobalPosition).DistanceTo(expected) < 0.001f,
				$"Incorrect preview anchor for {id}");
			preview.Clear();
		}
		void StartPlacement()
		{
			player._Input(menu);
			player.SelectBuilding(hammer.Blueprints[0]);
			Check(player.IsBuildPlacementActive, "Hammer placement did not start");
		}

		foreach (string name in new[] { "Workbench", "Furnace", "chest" })
		{
			StartPlacement();
			player._Input(key);
			Check(player.IsBuildPlacementActive, "E without a target cancelled placement");
			var target = GD.Load<PackedScene>($"res://entity/interact/{name}.tscn").Instantiate<interact_obj>();
			world.AddChild(target);
			player.interact_show(target);
			player._Input(key);
			Check(!player.IsBuildPlacementActive && player.InventoryUI.IsOpen &&
				player.EquippedHandItem == hammer, $"E failed to open {name} with hammer");
			player.CloseInventory();
			player.interact_hide(target);
		}

		var stand = GD.Load<PackedScene>("res://entity/interact/trading_stand.tscn").Instantiate<TradingStand>();
		stand.npc_owner = GD.Load<PackedScene>("res://entity/AnimatedEnemy/npc.tscn").Instantiate<NPC>();
		// npc.tscn overrides both bow ranges with null, which fails combat validation.
		stand.npc_owner.GetNode<EnemyCombatAIComponent>("EnemyCombatAIComponent").BowMaxRange = 20f;
		world.AddChild(stand.npc_owner);
		world.AddChild(stand);
		StartPlacement();
		player.interact_show(stand);
		player._Input(key);
		Check(!player.IsBuildPlacementActive && stand.npc_owner.IsTrading, "Hammer blocked trading");
		player.CloseInventory();
		player.interact_hide(stand);

		var drop = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn").Instantiate<PickUpObj>();
		drop.Slot = new Stack { Item = stone, ItemCount = 1 };
		world.AddChild(drop);
		int before = InventoryService.CountItem(player.Inventory, stone);
		StartPlacement();
		player.interact_show(drop);
		player._Input(key);
		Check(!player.IsBuildPlacementActive && InventoryService.CountItem(player.Inventory, stone) == before + 1,
			"Hammer blocked pickup");

		StartPlacement();
		foreach (var slot in player.Inventory.Slots)
			if (slot?.Item == stone) slot.ItemCount = 0;
		player._PhysicsProcess(1.0 / 60);
		Check(!player.IsBuildPlacementActive, "Empty materials left placement active");
	}

	private static BuildingInstance Ray(NetworkManager world, float x)
	{
		using var ray = PhysicsRayQueryParameters3D.Create(new(x, 0.25f, 1), new(x, 0.25f, -1));
		var hit = world.GetWorld3D().DirectSpaceState.IntersectRay(ray);
		return hit.Count == 0 ? null : ((BuildingBatch)hit["collider"].AsGodotObject()).FromShape(hit["shape"].AsInt32());
	}

	private static void Check(bool success, string message)
	{
		if (!success) throw new InvalidOperationException(message);
	}
}
