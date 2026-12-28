using Godot;
using System.Collections.Generic;

public partial class EquipmentComponent : InventoryComponent
{
    public override int FirstItemSlot => 1;

    public enum Slot
    {
        Head,
        Chest,
        Legs,
        Feet,
        Hands,
        Weapon,
        RangedWeapon
    }

    private Node3D _modelRoot;
    private Skeleton3D _skeleton;

    private readonly Dictionary<Slot, Node3D> _slots = new();
    private readonly Dictionary<Slot, Node> _equipped = new();
    private readonly Dictionary<Slot, PackedScene> _pendingEquipment = new();
    private bool _initialized;
    [ExportGroup("Starting Equipment")]
    [Export] public Weapon EquippedWeapon { get; set; }
    [Export] public Helmet EquippedHelmet { get; set; }
    [Export] public Chestplate EquippedChestplate { get; set; }
    [Export] public Boots EquippedBoots { get; set; }
    [ExportGroup("Inventory Visuals")]
    [Export] public Vector3 VisualHandItemPosition { get; set; } = new(0.0f, 0.12f, 0.18f);
    [Export] public Vector3 VisualHandItemRotationDegrees { get; set; } = new(0.0f, 0.0f, 45.0f);
    [Export] public Vector3 VisualHandItemScale { get; set; } = new(0.35f, 0.35f, 0.35f);
    [Export] public Vector3 VisualUseItemPosition { get; set; } = new(0.16f, -0.05f, 0.1f);
    [Export] public Vector3 VisualUseItemRotationDegrees { get; set; } = Vector3.Zero;
    [Export] public Vector3 VisualUseItemScale { get; set; } = new(0.35f, 0.35f, 0.35f);
    public Godot.Collections.Array<VisualStuff> VisualStuff { get; private set; } = new();
    public HandItem EquippedHandItem { get; private set; }

    public override void _Ready()
    {
        base._Ready();
        Changed += RefreshInventoryVisuals;
        InitializeConfiguredEquipmentSlots();
        Callable.From(InitializePendingEquipment).CallDeferred();
    }

    public override void _ExitTree()
    {
        Changed -= RefreshInventoryVisuals;
        base._ExitTree();
    }

    private void InitializeConfiguredEquipmentSlots()
    {
        if (EquippedWeapon != null)
            StoreConfiguredEquipment(0, EquippedWeapon, "weapon");

        StoreConfiguredArmor(EquippedHelmet);
        StoreConfiguredArmor(EquippedChestplate);
        StoreConfiguredArmor(EquippedBoots);
    }

    private void StoreConfiguredArmor(Armor armor)
    {
        if (armor == null)
            return;

        int index = GetArmorSlotIndex(armor.Kind);
        if (!TryGetArmorSlot(index, out ArmorSlot slot) || slot != armor.Kind)
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: cannot initialize {armor.Kind} armor; its inventory slot is unavailable.");
            return;
        }

        StoreConfiguredEquipment(index, armor, $"{armor.Kind} armor");
    }

    private void StoreConfiguredEquipment(int index, Item item, string equipmentName)
    {
        if (!Valid(index))
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: cannot initialize {equipmentName}; inventory slot {index} is unavailable.");
            return;
        }

        Stack current = Slots[index];
        if (current?.Item != null)
        {
            if (IsSameItemResource(current.Item, item))
                return;

            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: cannot initialize {equipmentName}; inventory slot {index} already contains '{current.Item.DisplayName}'.");
            return;
        }

        Slots[index] = new Stack { Item = item, ItemCount = 1 };
    }

    private static bool IsSameItemResource(Item current, Item next) =>
        System.Object.ReferenceEquals(current, next) ||
        (!string.IsNullOrEmpty(current?.ResourcePath) &&
         current.ResourcePath == next?.ResourcePath);

    private bool Initialize()
    {
        if (_initialized)
            return true;

        _modelRoot = GetNodeOrNull<Node3D>("../Model");

        if (_modelRoot == null)
            return false;

        _skeleton = FindSkeleton(_modelRoot);

        foreach (Slot slot in System.Enum.GetValues(typeof(Slot)))
        {
            Node3D slotNode;
            string footBone = _skeleton == null ? string.Empty : FindFootBone();
            string handBone = _skeleton == null
                ? string.Empty
                : slot switch
                {
                    Slot.Weapon => FindRightHandBone(),
                    Slot.RangedWeapon => FindLeftHandBone(),
                    _ => string.Empty
                };
            if (_skeleton != null && slot == Slot.Feet && !string.IsNullOrEmpty(footBone))
            {
                var attachment = new BoneAttachment3D
                {
                    Name = $"{slot}Slot",
                    BoneName = footBone
                };
                _skeleton.AddChild(attachment);
                slotNode = attachment;
                
            }
            else if (_skeleton != null &&
                slot is Slot.Weapon or Slot.RangedWeapon &&
                !string.IsNullOrEmpty(handBone))
            {
                var attachment = new BoneAttachment3D
                {
                    Name = $"{slot}Slot",
                    BoneName = handBone
                };
                _skeleton.AddChild(attachment);
                slotNode = attachment;
                
            }
            else if (slot is Slot.Weapon or Slot.RangedWeapon)
            {
                if (slot == Slot.RangedWeapon)
                    GameLogger.Error("EquipmentComponent", "EquipmentComponent: Could not find a left-hand bone; ranged weapon slot is unavailable.");
                else
                    GameLogger.Error("EquipmentComponent", "EquipmentComponent: Could not find a right-hand bone; weapon slot is unavailable.");
                continue;
            }
            else
            {
                slotNode = new Node3D { Name = $"{slot}Slot" };
                _modelRoot.AddChild(slotNode);
                if (slot == Slot.Feet && _skeleton != null)
                    GameLogger.Warning("EquipmentComponent", "EquipmentComponent: No foot bone found; Feet slot is attached to the model root.");
            }

            _slots[slot] = slotNode;
        }

        _initialized = true;
        return true;
    }

    private string FindFootBone()
    {
        string fallback = string.Empty;
        for (int i = 0; i < _skeleton.GetBoneCount(); i++)
        {
            string boneName = _skeleton.GetBoneName(i).ToString();
            string normalized = boneName.Replace("_", "").Replace(".", "").Replace("-", "").Replace(" ", "");
            if (!normalized.Contains("foot", System.StringComparison.OrdinalIgnoreCase))
                continue;

            if (normalized.Contains("right", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("rfoot", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("footr", System.StringComparison.OrdinalIgnoreCase))
                return boneName;

            if (string.IsNullOrEmpty(fallback))
                fallback = boneName;
        }

        return fallback;
    }

    private string FindRightHandBone()
    {
        for (int i = 0; i < _skeleton.GetBoneCount(); i++)
        {
            string boneName = _skeleton.GetBoneName(i).ToString();
            string normalized = boneName.Replace("_", "").Replace(".", "")
                .Replace("-", "").Replace(" ", "").Replace(":", "");
            if ((normalized.Contains("right", System.StringComparison.OrdinalIgnoreCase) &&
                 normalized.Contains("hand", System.StringComparison.OrdinalIgnoreCase)) ||
                normalized.Contains("righthand", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("handr", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("rhand", System.StringComparison.OrdinalIgnoreCase))
                return boneName;
        }

        return string.Empty;
    }

    private string FindLeftHandBone()
    {
        for (int i = 0; i < _skeleton.GetBoneCount(); i++)
        {
            string boneName = _skeleton.GetBoneName(i).ToString();
            string normalized = boneName.Replace("_", "").Replace(".", "")
                .Replace("-", "").Replace(" ", "").Replace(":", "");
            if ((normalized.Contains("left", System.StringComparison.OrdinalIgnoreCase) &&
                 normalized.Contains("hand", System.StringComparison.OrdinalIgnoreCase)) ||
                normalized.Contains("lefthand", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("handl", System.StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("lhand", System.StringComparison.OrdinalIgnoreCase))
                return boneName;
        }

        return string.Empty;
    }

    private void InitializePendingEquipment()
    {
        if (!Initialize())
        {
            if (_pendingEquipment.Count > 0)
            {
                GameLogger.Warning("EquipmentComponent", "EquipmentComponent: Model or Skeleton3D is not ready yet; queued equipment will be applied when Equip is called again.");
            }
            return;
        }

        ApplyPendingEquipment();
        RefreshInventoryVisuals();
    }

    private void ApplyPendingEquipment()
    {
        foreach (var entry in _pendingEquipment)
            EquipNow(entry.Key, entry.Value);
        _pendingEquipment.Clear();
        if (_pendingWeapon != null)
        {
            Weapon weapon = _pendingWeapon;
            _pendingWeapon = null;
            EquipWeaponNow(weapon);
        }
        if (_pendingHandItem != null)
        {
            HandItem item = _pendingHandItem;
            _pendingHandItem = null;
            EquipHandItemNow(item);
        }
        ApplyPendingArmor();
    }

    private Weapon _pendingWeapon;
    private HandItem _pendingHandItem;

    public void Equip(Slot slot, PackedScene clothingScene)
    {
        if (clothingScene == null)
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: No scene provided for {slot}.");
            return;
        }

        if (!Initialize())
        {
            _pendingEquipment[slot] = clothingScene;
            
            Callable.From(InitializePendingEquipment).CallDeferred();
            return;
        }

        ApplyPendingEquipment();
        EquipNow(slot, clothingScene);
    }

    private void EquipNow(Slot slot, PackedScene clothingScene)
    {
        if (!_slots.TryGetValue(slot, out Node3D slotNode))
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: Slot {slot} is not ready; check that the model root exists.");
            return;
        }

        Node clothing = clothingScene.Instantiate();
        if (clothing == null)
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: Could not instantiate equipment scene for {slot}.");
            return;
        }

        slotNode.AddChild(clothing);
        if (_skeleton != null)
            BindMeshes(clothing);

        Unequip(slot);
        _equipped[slot] = clothing;
        
    }

    public void Unequip(Slot slot)
    {
        if (slot is Slot.Weapon or Slot.RangedWeapon)
            (GetParent() as AnimatedEntity)?.EndMeleeSwing();
        if (!_equipped.TryGetValue(slot, out Node clothing))
            return;

        clothing.QueueFree();
        _equipped.Remove(slot);
    }

    public void EquipWeapon(Weapon weapon)
    {
        if (weapon == null)
        {
            
            Unequip(Slot.Weapon);
            Unequip(Slot.RangedWeapon);
            EquippedWeapon = null;
            EquippedHandItem = null;
            _pendingWeapon = null;
            _pendingHandItem = null;
            RefreshInventoryVisuals();
            return;
        }

        
        EquippedWeapon = weapon;
        EquippedHandItem = weapon;
        _pendingHandItem = null;
        if (!Initialize())
        {
            _pendingWeapon = weapon;
            Callable.From(InitializePendingEquipment).CallDeferred();
            return;
        }

        ApplyPendingEquipment();
        EquipWeaponNow(weapon);
    }

    private void EquipWeaponNow(Weapon weapon)
    {
        Slot weaponSlot = GetHandSlot(weapon);
        if (!_slots.TryGetValue(weaponSlot, out Node3D slotNode) || slotNode == null)
        {
            GameLogger.Error("EquipmentComponent", $"EquipmentComponent: {weaponSlot} is unavailable; check the corresponding hand bone.");
            return;
        }

        Node3D instance = CreateHandItemVisual(weapon);
        if (instance == null) return;
        Unequip(Slot.Weapon);
        Unequip(Slot.RangedWeapon);
        slotNode.AddChild(instance);
        if (instance is WeaponScene meleeScene)
            meleeScene.ConfigureCombat(GetParent() as AnimatedEntity, weapon);
        if (_skeleton != null) BindMeshes(instance);
        _equipped[weaponSlot] = instance;
        EquippedWeapon = weapon;
        EquippedHandItem = weapon;
        RefreshInventoryVisuals();
       
    }

    public void EquipHandItem(HandItem item)
    {
        if (item == null)
        {
            EquipWeapon(null);
            return;
        }
        if (item is Weapon weapon)
        {
            EquipWeapon(weapon);
            return;
        }
        if (!Initialize())
        {
            EquippedHandItem = item;
            EquippedWeapon = null;
            _pendingWeapon = null;
            _pendingHandItem = item;
            Callable.From(InitializePendingEquipment).CallDeferred();
            return;
        }
        ApplyPendingEquipment();
        EquipHandItemNow(item);
    }

    private void EquipHandItemNow(HandItem item)
    {
        Slot handSlot = GetHandSlot(item);
        if (!_slots.TryGetValue(handSlot, out Node3D slotNode))
            return;
        Unequip(Slot.Weapon);
        Unequip(Slot.RangedWeapon);
        Node3D instance = CreateHandItemVisual(item);
        if (instance == null) return;
        slotNode.AddChild(instance);
        if (_skeleton != null) BindMeshes(instance);
        _equipped[handSlot] = instance;
        EquippedHandItem = item;
        EquippedWeapon = null;
        RefreshInventoryVisuals();
    }

    internal IEnumerable<(int Index, Node3D Visual)> WornVisuals()
    {
        if (EquippedHandItem != null && _equipped.TryGetValue(GetHandSlot(EquippedHandItem), out Node hand)
            && hand is Node3D visual)
            yield return (0, visual);
        foreach (var (slot, pieces) in _armorNodes)
            foreach (var piece in pieces)
                yield return (GetArmorSlotIndex(slot), piece);
    }

    private static Node3D CreateHandItemVisual(HandItem item)
    {
        Node3D visual;
        if (item.HandItemScene != null)
        {
            Node instance = item.HandItemScene.Instantiate();
            if (instance is not Node3D sceneRoot)
            {
                GameLogger.Error("EquipmentComponent", $"Hand item scene '{item.HandItemScene.ResourcePath}' root must be Node3D.");
                instance?.QueueFree();
                return null;
            }
            visual = sceneRoot;
        }
        else if (item.Model != null)
        {
            visual = item.Model.Instantiate<Node3D>();
        }
        else
        {
            GameLogger.Error("EquipmentComponent", $"Hand item '{item.DisplayName}' has neither HandItemScene nor Model.");
            return null;
        }

        visual.Position = item.EquipPosition;
        visual.RotationDegrees = item.EquipRotationDegrees;
        Vector3 equipScale = item.EquipScale;
        if (Mathf.IsZeroApprox(equipScale.X) || Mathf.IsZeroApprox(equipScale.Y) ||
            Mathf.IsZeroApprox(equipScale.Z))
        {
            GameLogger.Warning("EquipmentComponent",
                $"Hand item '{item.DisplayName}' has a zero EquipScale; using Vector3.One.");
            equipScale = Vector3.One;
        }
        visual.Scale = equipScale;
        return visual;
    }

    private static Slot GetHandSlot(HandItem item) => item?.RequiredHand switch
    {
        HandItem.HandRequirement.BothAttachToLeft or HandItem.HandRequirement.Left => Slot.RangedWeapon,
        _ => Slot.Weapon
    };

    public WeaponScene GetEquippedWeaponScene()
    {
        if (EquippedWeapon is not MeleeWeapon) return null;
        Slot weaponSlot = GetHandSlot(EquippedHandItem ?? (HandItem)EquippedWeapon);
        if (_equipped.TryGetValue(weaponSlot, out Node equipped) &&
            GodotObject.IsInstanceValid(equipped) &&
            !equipped.IsQueuedForDeletion() &&
            equipped is WeaponScene weaponScene)
            return weaponScene;

        foreach (Slot slot in new[] { Slot.Weapon, Slot.RangedWeapon })
        {
            if (!_slots.TryGetValue(slot, out Node3D slotNode) ||
                !GodotObject.IsInstanceValid(slotNode))
                continue;

            foreach (Node child in slotNode.GetChildren())
            {
                if (child is WeaponScene attachedWeapon && attachedWeapon.Weapon == EquippedWeapon &&
                    !child.IsQueuedForDeletion())
                {
                    _equipped[slot] = attachedWeapon;
                    GameLogger.Warning("EquipmentComponent", $"[Combat] Recovered equipped weapon reference from slot: {attachedWeapon.GetPath()}.");
                    return attachedWeapon;
                }
            }
        }

        return null;
    }

    public Marker3D GetEquippedProjectileSpawn()
    {
        foreach (Slot slot in new[] { Slot.Weapon, Slot.RangedWeapon })
        {
            if (_equipped.TryGetValue(slot, out Node node) &&
                node is RangedWeaponScene rangedScene &&
                GodotObject.IsInstanceValid(rangedScene) &&
                !rangedScene.IsQueuedForDeletion())
                return rangedScene.ProjectileSpawn;
        }

        return null;
    }

    public Node3D GetRightHandAttachment()
    {
        if (!Initialize())
            return null;

        return _slots.TryGetValue(Slot.Weapon, out Node3D attachment) ? attachment : null;
    }

    private void BindMeshes(Node node)
    {
        if (node is MeshInstance3D mesh)
            mesh.Skeleton = mesh.GetPathTo(_skeleton);

        foreach (Node child in node.GetChildren())
            BindMeshes(child);
    }

    private static Skeleton3D FindSkeleton(Node node)
    {
        if (node is Skeleton3D skeleton)
            return skeleton;

        foreach (Node child in node.GetChildren())
        {
            Skeleton3D result = FindSkeleton(child);

            if (result != null)
                return result;
        }

        return null;
    }
}
