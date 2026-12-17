using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

public static class WorldSaveStore
{
    public const int SlotCount = 3;
    public const int MaxWorldNameLength = 40;
    private const int CurrentVersion = 1;
    private const string SaveDirectory = "user://worlds";
    private const string JsonName = "world.json";
    private const string ScreenshotName = "screenshot.png";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly HashSet<string> DeadEntityPaths = new();

    public enum StartupAction
    {
        None,
        HostNewWorld,
        HostSavedWorld,
        JoinServer
    }

    public const int DefaultSimulationDistance = 80;

    public sealed record GameRules
    {
        public bool AllowMobSpawning { get; init; } = true;
        public bool DayNightCycle { get; init; } = true;
        public bool LargeCaves { get; init; }
    }

    public sealed class WorldData
    {
        public int Version { get; set; } = CurrentVersion;
        public int Slot { get; set; }
        public string WorldName { get; set; } = "";
        public int Seed { get; set; }
        public int SimulationDistance { get; set; } = DefaultSimulationDistance;
        public GameRules Rules { get; set; } = new();
        public double TimeSeconds { get; set; } = EnviromentManager.DayLength / 2;
        public double HarvestSeconds { get; set; }
        public List<HarvestSystem.Change> Harvest { get; set; } = new();
        public string SettingsSummary { get; set; } = "Настройки мира по умолчанию";
        public bool FriendlyFireEnabled { get; set; } = true;
        public DateTimeOffset LastSavedUtc { get; set; }
        public List<EntityData> Entities { get; set; } = new();
        public List<string> DeadEntities { get; set; } = new();
        public List<InventoryData> Inventories { get; set; } = new();
        public List<BuildingData> Buildings { get; set; } = new();
        public List<PickupData> Pickups { get; set; } = new();
        public List<PlayerInventoryData> PlayerInventories { get; set; } = new();
        public List<PlayerPositionData> PlayerPositions { get; set; } = new();
    }

    public sealed class EntityData
    {
        public string Path { get; set; } = "";
        public string ScenePath { get; set; } = "";
        public string ParentPath { get; set; } = "";
        public string NodeName { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float RotX { get; set; }
        public float RotY { get; set; }
        public float RotZ { get; set; }
        public float Health { get; set; } = -1;
        public int Money { get; set; } = -1;
    }

    public sealed class InventoryData
    {
        public string Path { get; set; } = "";
        public int MaxSlots { get; set; }
        public List<StackData> Slots { get; set; } = new();
    }

    public sealed class StackData
    {
        public int Collected { get; set; }
        public int Index { get; set; } = -1;
        public string ItemPath { get; set; } = "";
        public int Count { get; set; }
    }

    public sealed record FurnaceData
    {
        public string Recipe { get; set; }
        public int Count { get; set; }
        public int Collected { get; set; }
        public int Duration { get; set; }
        public double Remaining { get; set; }
        public int Fuel { get; set; }
    }

    public sealed class BuildingData
    {
        public string Name { get; set; } = "";
        public string ScenePath { get; set; } = "";
        public FurnaceData Furnace { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float RotationY { get; set; }
        public float Health { get; set; } = -1;
    }

    public sealed class PickupData
    {
        public string Name { get; set; } = "";
        public string ItemPath { get; set; } = "";
        public int Count { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }

    public sealed record PlayerInventoryData
    {
        public string Nickname { get; set; } = "";
        public int Money { get; set; }
        public int MaxSlots { get; set; }
        public List<StackData> Slots { get; set; } = new();
    }

    public sealed class PlayerPositionData
    {
        public string Nickname { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }

    public sealed class SlotInfo
    {
        public int Slot { get; init; }
        public bool IsOccupied { get; init; }
        public bool IsCorrupted { get; init; }
        public string WorldName { get; init; } = "";
        public int Seed { get; init; }
        public int SimulationDistance { get; init; }
        public GameRules Rules { get; init; } = new();
        public string SettingsSummary { get; init; } = "";
        public bool FriendlyFireEnabled { get; init; }
        public DateTimeOffset LastSavedUtc { get; init; }
        public string ScreenshotPath { get; init; } = "";
    }

    public static int ActiveSlot { get; private set; } = -1;
    public static StartupAction PendingStartupAction { get; private set; }
    public static string JoinAddress { get; private set; } = "127.0.0.1";
    public static bool IsNewWorld { get; private set; }
    public static WorldData ActiveWorld { get; private set; }
    public static bool FriendlyFireEnabled { get; private set; } = true;

    public static void PrepareNewWorld(
        int slot,
        bool friendlyFireEnabled = true,
        string worldName = "Мой мир",
        int seed = 0,
        int simulationDistance = DefaultSimulationDistance,
        GameRules rules = null)
    {
        if (!IsValidSlot(slot))
            throw new ArgumentOutOfRangeException(nameof(slot));

        ActiveSlot = slot;
        IsNewWorld = true;
        ActiveWorld = new WorldData
        {
            Slot = slot,
            WorldName = NormalizeWorldName(worldName, slot),
            Seed = seed,
            SimulationDistance = Math.Clamp(simulationDistance, 30, 140),
            Rules = rules ?? new GameRules(),
            FriendlyFireEnabled = friendlyFireEnabled
        };
        FriendlyFireEnabled = friendlyFireEnabled;
        DeadEntityPaths.Clear();
        PendingStartupAction = StartupAction.HostNewWorld;
    }

    public static bool PrepareSavedWorld(int slot)
    {
        if (!TryReadSlot(slot, out WorldData data))
            return false;

        ActiveSlot = slot;
        ActiveWorld = data;
        FriendlyFireEnabled = data.FriendlyFireEnabled;
        IsNewWorld = false;
        DeadEntityPaths.Clear();
        foreach (string deadPath in data.DeadEntities)
            DeadEntityPaths.Add(deadPath);
        PendingStartupAction = StartupAction.HostSavedWorld;
        return true;
    }

    public static void SetPendingFriendlyFire(bool enabled)
    {
        FriendlyFireEnabled = enabled;
    }

    private static string NormalizeWorldName(string worldName, int slot)
    {
        string normalized = worldName?.Trim() ?? "";
        if (normalized.Length > MaxWorldNameLength)
            normalized = normalized[..MaxWorldNameLength].Trim();
        return string.IsNullOrWhiteSpace(normalized) ? $"Мир {slot}" : normalized;
    }

    public static void PrepareJoin(string address = "127.0.0.1")
    {
        JoinAddress = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
        ActiveSlot = -1;
        IsNewWorld = false;
        ActiveWorld = null;
        DeadEntityPaths.Clear();
        PendingStartupAction = StartupAction.JoinServer;
    }

    public static StartupAction ConsumeStartupAction()
    {
        StartupAction action = PendingStartupAction;
        PendingStartupAction = StartupAction.None;
        return action;
    }

    public static IReadOnlyList<SlotInfo> GetSlots()
    {
        var slots = new List<SlotInfo>(SlotCount);
        for (int slot = 1; slot <= SlotCount; slot++)
        {
            string path = GetSavePath(slot);
            if (!FileAccess.FileExists(path))
            {
                slots.Add(new SlotInfo { Slot = slot });
                continue;
            }

            if (!TryReadSlot(slot, out WorldData data))
            {
                slots.Add(new SlotInfo { Slot = slot, IsOccupied = true, IsCorrupted = true });
                continue;
            }

            slots.Add(new SlotInfo
            {
                Slot = slot,
                IsOccupied = true,
                WorldName = data.WorldName,
                Seed = data.Seed,
                SimulationDistance = data.SimulationDistance,
                Rules = data.Rules,
                SettingsSummary = data.SettingsSummary,
                FriendlyFireEnabled = data.FriendlyFireEnabled,
                LastSavedUtc = data.LastSavedUtc,
                ScreenshotPath = GetScreenshotPath(slot)
            });
        }

        return slots.OrderByDescending(slot => slot.IsOccupied)
            .ThenByDescending(slot => slot.IsOccupied ? slot.LastSavedUtc : DateTimeOffset.MinValue)
            .ThenBy(slot => slot.Slot)
            .ToArray();
    }

    public static bool SetSimulationDistance(int slot, int distance)
    {
        if (!TryReadSlot(slot, out WorldData data))
            return false;
        data.SimulationDistance = Math.Clamp(distance, 30, 140);
        if (!WriteWorldData(slot, data))
            return false;
        if (ActiveSlot == slot)
            ActiveWorld = data;
        return true;
    }

    public static bool SetGameRules(int slot, GameRules rules, bool friendlyFireEnabled)
    {
        if (!TryReadSlot(slot, out WorldData data))
            return false;

        // Cave geometry is fixed at creation, just like the world seed.
        data.Rules = rules with { LargeCaves = data.Rules.LargeCaves };
        data.FriendlyFireEnabled = friendlyFireEnabled;
        if (!WriteWorldData(slot, data))
            return false;

        if (ActiveSlot == slot)
        {
            ActiveWorld = data;
            FriendlyFireEnabled = friendlyFireEnabled;
        }

        return true;
    }

    public static bool SetWorldName(int slot, string worldName)
    {
        string normalizedName = NormalizeWorldName(worldName, slot);
        if (string.IsNullOrWhiteSpace(worldName) ||
            string.IsNullOrWhiteSpace(normalizedName))
            return false;

        if (!TryReadSlot(slot, out WorldData data))
            return false;

        data.WorldName = normalizedName;
        if (!WriteWorldData(slot, data))
            return false;

        if (ActiveSlot == slot)
            ActiveWorld = data;

        return true;
    }

    public static bool DeleteSlot(int slot)
    {
        if (!IsValidSlot(slot))
            return false;

        string directory = ProjectSettings.GlobalizePath(GetSlotDirectory(slot));
        if (System.IO.Directory.Exists(directory))
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (System.IO.IOException exception)
            {
                GameLogger.Error("WorldSaveStore", $"Cannot delete world slot {slot}: {exception.Message}");
                return false;
            }
            catch (UnauthorizedAccessException exception)
            {
                GameLogger.Error("WorldSaveStore", $"Cannot delete world slot {slot}: {exception.Message}");
                return false;
            }
        }

        if (ActiveSlot == slot)
        {
            ActiveSlot = -1;
            ActiveWorld = null;
            IsNewWorld = false;
            FriendlyFireEnabled = false;
            PendingStartupAction = StartupAction.None;
            DeadEntityPaths.Clear();
        }

        return true;
    }

    public static void MarkEntityDead(Entity entity)
    {
        if (ActiveSlot < 1 || entity == null || !GodotObject.IsInstanceValid(entity))
            return;

        Node worldRoot = entity.GetTree().CurrentScene;
        if (worldRoot == null || (worldRoot is NetworkManager manager &&
            entity.GetParent() == manager.EnemiesContainer))
            return;

        DeadEntityPaths.Add(worldRoot.GetPathTo(entity).ToString());
    }

    public static void CapturePlayerInventory(Player player, string nickname, bool persist = true)
    {
        if (ActiveWorld == null || player?.Inventory?.Slots == null ||
            !NicknameManager.IsValidNickname(nickname))
            return;

        string normalizedNickname = NicknameManager.Normalize(nickname);
        PlayerInventoryData savedInventory = ActiveWorld.PlayerInventories.FirstOrDefault(entry =>
            string.Equals(entry.Nickname, normalizedNickname, StringComparison.OrdinalIgnoreCase));
        if (savedInventory == null)
        {
            savedInventory = new PlayerInventoryData { Nickname = normalizedNickname };
            ActiveWorld.PlayerInventories.Add(savedInventory);
        }

        savedInventory.Money = player.Money;
        savedInventory.MaxSlots = player.Inventory.MaxSlots;
        savedInventory.Slots = CaptureSlots(player.Inventory.Slots);

        if (persist) PersistPlayerInventory(savedInventory);
    }

    public static bool RestorePlayerInventory(Player player, string nickname)
    {
        if (ActiveWorld == null || player?.Inventory == null ||
            !NicknameManager.IsValidNickname(nickname))
            return false;

        string normalizedNickname = NicknameManager.Normalize(nickname);
        PlayerInventoryData savedInventory = ActiveWorld.PlayerInventories.FirstOrDefault(entry =>
            string.Equals(entry.Nickname, normalizedNickname,
                StringComparison.OrdinalIgnoreCase));
        savedInventory ??= LoadPlayerInventory(normalizedNickname);
        if (savedInventory == null)
            return false;

        player.Inventory.MaxSlots = savedInventory.MaxSlots;
        player.Inventory.Slots = RestoreSlots(savedInventory.MaxSlots, savedInventory.Slots);

        player.Inventory.NotifyChanged();
        InventoryService.Instance?.RestorePlayerMoney(player.GetMultiplayerAuthority(), savedInventory.Money);
        player.SetMoney(savedInventory.Money);
        return true;
    }

    public static bool TryGetPlayerPosition(string nickname, out Vector3 position)
    {
        position = Vector3.Zero;
        if (ActiveWorld?.PlayerPositions == null || !NicknameManager.IsValidNickname(nickname))
            return false;

        string normalizedNickname = NicknameManager.Normalize(nickname);
        PlayerPositionData savedPosition = ActiveWorld.PlayerPositions.FirstOrDefault(entry =>
            string.Equals(entry.Nickname, normalizedNickname, StringComparison.OrdinalIgnoreCase));
        if (savedPosition == null)
            return false;

        position = new Vector3(savedPosition.X, savedPosition.Y, savedPosition.Z);
        return true;
    }

    public static void CapturePlayerPosition(Player player, string nickname)
    {
        if (ActiveWorld == null || !GodotObject.IsInstanceValid(player) ||
            !NicknameManager.IsValidNickname(nickname))
            return;

        ActiveWorld.PlayerPositions ??= new();
        UpsertPlayerPosition(ActiveWorld.PlayerPositions, player, nickname);
    }

    private static void UpsertPlayerPosition(
        List<PlayerPositionData> positions, Player player, string nickname)
    {
        string normalizedNickname = NicknameManager.Normalize(nickname);
        PlayerPositionData savedPosition = positions.FirstOrDefault(entry =>
            string.Equals(entry.Nickname, normalizedNickname, StringComparison.OrdinalIgnoreCase));
        if (savedPosition == null)
        {
            savedPosition = new PlayerPositionData { Nickname = normalizedNickname };
            positions.Add(savedPosition);
        }

        Vector3 position = player.AwaitingRespawn ? player.RespawnPosition : player.GlobalPosition;
        savedPosition.X = position.X;
        savedPosition.Y = position.Y;
        savedPosition.Z = position.Z;
    }

    private static void PersistPlayerInventory(PlayerInventoryData playerInventory)
    {
        string directory = $"{GetSlotDirectory(ActiveSlot)}/players";
        Error mkdir = DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(directory));
        if (mkdir != Error.Ok && mkdir != Error.AlreadyExists)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot create player inventory directory '{directory}': {mkdir}.");
            return;
        }

        string path = GetPlayerInventoryPath(playerInventory.Nickname);
        using FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot write inventory for '{playerInventory.Nickname}': {FileAccess.GetOpenError()}.");
            return;
        }

        file.StoreString(JsonSerializer.Serialize(playerInventory, JsonOptions));
        file.Flush();
    }

    private static PlayerInventoryData LoadPlayerInventory(string nickname)
    {
        string path = GetPlayerInventoryPath(nickname);
        if (!FileAccess.FileExists(path))
            return null;

        using FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            GameLogger.Warning("WorldSaveStore", $"Cannot open player inventory '{path}': {FileAccess.GetOpenError()}.");
            return null;
        }

        try
        {
            PlayerInventoryData data = JsonSerializer.Deserialize<PlayerInventoryData>(file.GetAsText());
            if (data == null || !string.Equals(data.Nickname, nickname, StringComparison.OrdinalIgnoreCase))
            {
                GameLogger.Warning("WorldSaveStore", $"Player inventory '{path}' is invalid.");
                return null;
            }

            data.Slots ??= new();
            return data;
        }
        catch (JsonException exception)
        {
            GameLogger.Warning("WorldSaveStore", $"Player inventory '{path}' is corrupted: {exception.Message}");
            return null;
        }
    }

    private static List<StackData> CaptureSlots(Godot.Collections.Array<Stack> slots)
    {
        var savedSlots = new List<StackData>();
        for (int index = 0; index < slots.Count; index++)
        {
            Stack stack = slots[index];
            if (stack?.Item == null)
                continue;

            savedSlots.Add(new StackData
            {
                Index = index,
                ItemPath = stack.Item.ResourcePath,
                Collected = stack.Collected,
                Count = stack.ItemCount
            });
        }

        return savedSlots;
    }

    private static Godot.Collections.Array<Stack> RestoreSlots(int maxSlots, List<StackData> savedSlots)
    {
        savedSlots ??= new List<StackData>();
        int slotCount = Math.Max(maxSlots, savedSlots.Count);
        foreach (StackData slot in savedSlots)
            if (slot != null && slot.Index >= 0)
                slotCount = Math.Max(slotCount, slot.Index + 1);

        var restoredSlots = new Godot.Collections.Array<Stack>();
        for (int index = 0; index < slotCount; index++)
            restoredSlots.Add(null);

        for (int oldIndex = 0; oldIndex < savedSlots.Count; oldIndex++)
        {
            StackData slot = savedSlots[oldIndex];
            if (slot == null || string.IsNullOrEmpty(slot.ItemPath) || slot.Count <= 0)
                continue;

            int index = slot.Index >= 0 ? slot.Index : oldIndex;
            if (index < 0 || index >= restoredSlots.Count)
            {
                GameLogger.Warning("WorldSaveStore",
                    $"Skipping saved item '{slot.ItemPath}' at invalid inventory index {index}.");
                continue;
            }

            Item item = GD.Load<Item>(slot.ItemPath);
            if (item != null)
                restoredSlots[index] = new Stack { Item = item, ItemCount = slot.Count,
                    Collected = Math.Clamp(slot.Collected, 0, slot.Count) };
        }

        return restoredSlots;
    }

    private static WorldData CaptureSnapshot(NetworkManager manager, bool persistInventories)
    {
        WorldData data = CaptureWorld(manager, ActiveSlot, ActiveWorld?.WorldName);
        data.LastSavedUtc = DateTimeOffset.UtcNow;
        data.DeadEntities = DeadEntityPaths.OrderBy(path => path, StringComparer.Ordinal).ToList();
        data.PlayerPositions = ActiveWorld?.PlayerPositions?
            .Select(position => new PlayerPositionData
            {
                Nickname = position.Nickname,
                X = position.X,
                Y = position.Y,
                Z = position.Z
            }).ToList() ?? new List<PlayerPositionData>();
        foreach (Node node in manager.GetTree().GetNodesInGroup("players"))
        {
            if (node is Player player && player.IsInsideTree() &&
                manager.TryGetPlayerNickname(player.GetMultiplayerAuthority(), out string nickname))
            {
                CapturePlayerInventory(player, nickname, persistInventories);
                UpsertPlayerPosition(data.PlayerPositions, player, nickname);
            }
        }
        data.PlayerInventories = ActiveWorld?.PlayerInventories ?? data.PlayerInventories;
        return data;
    }

    internal static Task<string> Autosave(NetworkManager manager)
    {
        var data = CaptureSnapshot(manager, false);
        // CapturePlayerInventory replaces Slots, never edits the previous list in place.
        data.PlayerInventories = data.PlayerInventories.Select(player => player with { }).ToList();
        string path = ProjectSettings.GlobalizePath(GetSavePath(data.Slot));
        return Task.Run(() =>
        {
            string temp = path + ".tmp";
            try
            {
                using (var stream = System.IO.File.Create(temp))
                    JsonSerializer.Serialize(stream, data, JsonOptions);
                System.IO.File.Move(temp, path, overwrite: true);
                return (string)null;
            }
            catch (Exception error)
            {
                return error.Message;
            }
        });
    }

    public static bool SaveWorld(NetworkManager manager, Image screenshot)
    {
        if (ActiveSlot < 1 || manager == null || !GodotObject.IsInstanceValid(manager))
            return false;

        WorldData data = CaptureSnapshot(manager, true);
        string directory = GetSlotDirectory(ActiveSlot);
        Error mkdir = DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(directory));
        if (mkdir != Error.Ok && mkdir != Error.AlreadyExists)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot create save directory '{directory}': {mkdir}.");
            return false;
        }

        if (screenshot != null && !screenshot.IsEmpty())
        {
            Error screenshotError = screenshot.SavePng(GetScreenshotPath(ActiveSlot));
            if (screenshotError != Error.Ok)
            {
                GameLogger.Error("WorldSaveStore", $"Cannot save screenshot for world slot {ActiveSlot}: {screenshotError}.");
                return false;
            }
        }

        string json = JsonSerializer.Serialize(data, JsonOptions);
        using FileAccess file = FileAccess.Open(GetSavePath(ActiveSlot), FileAccess.ModeFlags.Write);
        if (file == null)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot write world save for slot {ActiveSlot}: {FileAccess.GetOpenError()}.");
            return false;
        }

        file.StoreString(json);
        file.Flush();
        ActiveWorld = data;
        FriendlyFireEnabled = data.FriendlyFireEnabled;
        IsNewWorld = false;
        return true;
    }

    private static bool WriteWorldData(int slot, WorldData data)
    {
        string directory = GetSlotDirectory(slot);
        Error mkdir = DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(directory));
        if (mkdir != Error.Ok && mkdir != Error.AlreadyExists)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot create save directory '{directory}': {mkdir}.");
            return false;
        }

        using FileAccess file = FileAccess.Open(GetSavePath(slot), FileAccess.ModeFlags.Write);
        if (file == null)
        {
            GameLogger.Error("WorldSaveStore", $"Cannot write world save for slot {slot}: {FileAccess.GetOpenError()}.");
            return false;
        }

        file.StoreString(JsonSerializer.Serialize(data, JsonOptions));
        file.Flush();
        return true;
    }

    public static void RestoreWorld(NetworkManager manager)
    {
        if (manager == null || ActiveWorld == null || IsNewWorld)
            return;

        Node worldRoot = manager.GetTree().CurrentScene ?? manager;

        foreach (string path in ActiveWorld.DeadEntities)
        {
            manager.RegisterRestoredDeadEntity(path);
            Node deadEntity = worldRoot.GetNodeOrNull(new NodePath(path));
            if (deadEntity != null && !deadEntity.IsQueuedForDeletion())
                deadEntity.QueueFree();
        }

        foreach (EntityData savedEntity in ActiveWorld.Entities)
        {
            Node savedParent = string.IsNullOrEmpty(savedEntity.ParentPath)
                ? worldRoot
                : worldRoot.GetNodeOrNull(new NodePath(savedEntity.ParentPath));
            if (manager.BuildingsContainer != null && savedParent != null &&
                IsWithinNode(savedParent, manager.BuildingsContainer))
                continue;

            Entity entity = worldRoot.GetNodeOrNull<Entity>(new NodePath(savedEntity.Path));
            if (entity == null && !string.IsNullOrEmpty(savedEntity.ScenePath))
                entity = RecreateEntity(worldRoot, savedEntity);
            if (entity == null)
                continue;

            entity.GlobalPosition = new Vector3(savedEntity.X, savedEntity.Y, savedEntity.Z);
            entity.GlobalRotation = new Vector3(savedEntity.RotX, savedEntity.RotY, savedEntity.RotZ);
            if (savedEntity.Health >= 0)
                entity.Health?.SetReplicatedHealth(savedEntity.Health);
            if (entity is Player player && savedEntity.Money >= 0)
                player.SetMoney(savedEntity.Money);
        }

        // Built containers must exist before resolving their saved inventory paths.
        foreach (BuildingData buildingData in ActiveWorld.Buildings)
            manager.RestoreBuilding(buildingData);

        foreach (InventoryData inventoryData in ActiveWorld.Inventories)
        {
            InventoryComponent inventory = worldRoot.GetNodeOrNull<InventoryComponent>(
                new NodePath(inventoryData.Path));
            if (inventory == null)
                continue;

            inventory.MaxSlots = inventoryData.MaxSlots;
            inventory.Slots = RestoreSlots(inventoryData.MaxSlots, inventoryData.Slots);
            inventory.NotifyChanged();
        }

        manager.Harvest.Restore(ActiveWorld);
        RestorePickups(manager, ActiveWorld.Pickups);
    }

    public static Texture2D LoadScreenshot(string path)
    {
        if (string.IsNullOrEmpty(path) || !FileAccess.FileExists(path))
            return null;

        Image image = Image.LoadFromFile(ProjectSettings.GlobalizePath(path));
        return image == null || image.IsEmpty() ? null : ImageTexture.CreateFromImage(image);
    }

    private static WorldData CaptureWorld(
        NetworkManager manager,
        int slot,
        string worldName)
    {
        Node worldRoot = manager.GetTree().CurrentScene ?? manager;
        var data = new WorldData
        {
            Slot = slot,
            WorldName = string.IsNullOrWhiteSpace(worldName) ? $"Мир {slot}" : worldName,
            Seed = ActiveWorld?.Seed ?? 0,
            SimulationDistance = ActiveWorld?.SimulationDistance ?? DefaultSimulationDistance,
            Rules = ActiveWorld?.Rules ?? new GameRules(),
            TimeSeconds = manager.Clock.Seconds,
            HarvestSeconds = manager.Harvest.Elapsed,
            Harvest = manager.Harvest.Capture(),
            FriendlyFireEnabled = FriendlyFireEnabled
        };

        foreach (Node node in manager.GetTree().GetNodesInGroup("entities"))
        {
            if (node is not Entity entity || entity is Player || !entity.IsInsideTree() ||
                entity.IsQueuedForDeletion() || entity.Health?.CurrentHealth <= 0 ||
                manager.BuildingsContainer != null &&
                IsWithinNode(entity, manager.BuildingsContainer))
                continue;

            Vector3 position = entity.GlobalPosition;
            Vector3 rotation = entity.GlobalRotation;
            data.Entities.Add(new EntityData
            {
                Path = worldRoot.GetPathTo(entity).ToString(),
                ScenePath = entity.SceneFilePath,
                ParentPath = worldRoot.GetPathTo(entity.GetParent()).ToString(),
                NodeName = entity.Name,
                X = position.X,
                Y = position.Y,
                Z = position.Z,
                RotX = rotation.X,
                RotY = rotation.Y,
                RotZ = rotation.Z,
                Health = entity.Health?.CurrentHealth ?? -1,
                Money = entity is Player player ? player.Money : -1
            });
        }

        foreach (Node node in manager.GetTree().GetNodesInGroup("inventories"))
        {
            if (node is not InventoryComponent inventory || !inventory.IsInsideTree())
                continue;

            var inventoryData = new InventoryData
            {
                Path = worldRoot.GetPathTo(inventory).ToString(),
                MaxSlots = inventory.MaxSlots
            };
            inventoryData.Slots = CaptureSlots(inventory.Slots);
            data.Inventories.Add(inventoryData);
        }

        foreach (Node node in manager.GetTree().GetNodesInGroup("pickups"))
        {
            if (node is not PickUpObj pickup || pickup.Slot?.Item == null || !pickup.IsInsideTree())
                continue;

            Vector3 position = pickup.GlobalPosition;
            data.Pickups.Add(new PickupData
            {
                Name = pickup.Name,
                ItemPath = pickup.Slot.Item.ResourcePath,
                Count = pickup.Slot.ItemCount,
                X = position.X,
                Y = position.Y,
                Z = position.Z
            });
        }

        data.Buildings = manager.CaptureBuildings();
        return data;
    }

    private static bool IsWithinNode(Node node, Node ancestor) =>
        node == ancestor || ancestor.IsAncestorOf(node);

    private static Entity RecreateEntity(Node worldRoot, EntityData savedEntity)
    {
        if (string.IsNullOrEmpty(savedEntity.ScenePath))
            return null;

        Node parent = string.IsNullOrEmpty(savedEntity.ParentPath)
            ? worldRoot
            : worldRoot.GetNodeOrNull(new NodePath(savedEntity.ParentPath));
        PackedScene scene = GD.Load<PackedScene>(savedEntity.ScenePath);
        if (parent == null || scene == null)
        {
            GameLogger.Warning("WorldSaveStore", $"Skipping saved entity '{savedEntity.Path}': its parent or scene is unavailable.");
            return null;
        }

        Entity entity = scene.Instantiate<Entity>();
        if (entity == null)
            return null;

        entity.Name = savedEntity.NodeName;
        parent.AddChild(entity, true);
        return entity;
    }

    private static void RestorePickups(NetworkManager manager, IEnumerable<PickupData> savedPickups)
    {
        foreach (Node node in manager.GetTree().GetNodesInGroup("pickups"))
        {
            if (node is PickUpObj pickup)
                pickup.QueueFree();
        }

        foreach (PickupData data in savedPickups)
        {
            Item item = GD.Load<Item>(data.ItemPath);
            if (item == null)
            {
                GameLogger.Warning("WorldSaveStore", $"Skipping saved pickup '{data.Name}': item '{data.ItemPath}' is unavailable.");
                continue;
            }

            manager.RestorePickup(data.Name, data.ItemPath, data.Count,
                new Vector3(data.X, data.Y, data.Z));
        }

    }

    private static bool TryReadSlot(int slot, out WorldData data)
    {
        data = null;
        string path = GetSavePath(slot);
        if (!FileAccess.FileExists(path))
            return false;

        using FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            GameLogger.Warning("WorldSaveStore", $"Cannot open world save '{path}': {FileAccess.GetOpenError()}.");
            return false;
        }

        try
        {
            data = JsonSerializer.Deserialize<WorldData>(file.GetAsText());
            if (data == null || data.Version != CurrentVersion || data.Slot != slot ||
                string.IsNullOrWhiteSpace(data.WorldName))
            {
                GameLogger.Warning("WorldSaveStore", $"World save '{path}' is invalid or uses an unsupported version.");
                data = null;
                return false;
            }

            data.Entities ??= new();
            data.SimulationDistance = Math.Clamp(data.SimulationDistance, 30, 140);
            data.Rules ??= new GameRules();
            data.DeadEntities ??= new();
            data.Inventories ??= new();
            data.Buildings ??= new();
            data.Pickups ??= new();
            data.PlayerInventories ??= new();
            data.PlayerPositions ??= new();
            return true;
        }
        catch (JsonException exception)
        {
            GameLogger.Warning("WorldSaveStore", $"World save '{path}' is corrupted: {exception.Message}");
            data = null;
            return false;
        }
        catch (System.IO.IOException exception)
        {
            GameLogger.Warning("WorldSaveStore", $"Cannot read world save '{path}': {exception.Message}");
            data = null;
            return false;
        }
    }

    private static bool IsValidSlot(int slot) => slot >= 1 && slot <= SlotCount;
    private static string GetSlotDirectory(int slot) => $"{SaveDirectory}/slot_{slot}";
    private static string GetSavePath(int slot) => $"{GetSlotDirectory(slot)}/{JsonName}";
    private static string GetScreenshotPath(int slot) => $"{GetSlotDirectory(slot)}/{ScreenshotName}";
    private static string GetPlayerInventoryPath(string nickname)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(nickname.ToUpperInvariant()));
        string key = Convert.ToHexString(hash);
        return $"{GetSlotDirectory(ActiveSlot)}/players/{key}.json";
    }
}
