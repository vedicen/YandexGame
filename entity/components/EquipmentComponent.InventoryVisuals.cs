using Godot;
using System.Collections.Generic;

public partial class EquipmentComponent
{
    private enum InventoryVisualSlot
    {
        Back,
        Belt
    }

    private readonly Dictionary<InventoryVisualSlot, BoneAttachment3D> _inventoryVisualAttachments = new();
    private readonly Dictionary<InventoryVisualSlot, Node3D> _inventoryVisualNodes = new();

    private void RefreshInventoryVisuals()
    {
        if (!IsInsideTree() || Slots == null)
            return;

        VisualStuff.Clear();
        HandItem backItem = FindFirstStowedHandItem();
        UsableItem beltItem = FindFirstUsableItem();
        if (backItem != null)
            VisualStuff.Add(backItem);
        if (beltItem != null)
            VisualStuff.Add(beltItem);

        ClearInventoryVisualNodes();
        if (!Initialize())
            return;

        AddInventoryVisual(InventoryVisualSlot.Back, MixamoBone.Spine2, backItem);
        AddInventoryVisual(InventoryVisualSlot.Belt, MixamoBone.Hips, beltItem);
    }

    private HandItem FindFirstStowedHandItem()
    {
        for (int i = FirstItemSlot; i < ItemSlotEnd; i++)
        {
            Stack stack = Slots[i];
            if (stack?.Item is not HandItem handItem || stack.ItemCount <= 0 ||
                IsSameItemResource(handItem, EquippedHandItem))
                continue;

            return handItem;
        }

        return null;
    }

    private UsableItem FindFirstUsableItem()
    {
        for (int i = FirstItemSlot; i < ItemSlotEnd; i++)
        {
            Stack stack = Slots[i];
            if (stack?.Item is UsableItem usableItem && stack.ItemCount > 0)
                return usableItem;
        }

        return null;
    }

    private void AddInventoryVisual(InventoryVisualSlot slot, MixamoBone bone, VisualStuff item)
    {
        if (item == null)
            return;

        if (item.Model == null)
        {
            GameLogger.Error("EquipmentComponent.InventoryVisuals", $"EquipmentComponent: inventory visual '{item.DisplayName}' has no Model scene.");
            return;
        }

        BoneAttachment3D attachment = GetOrCreateInventoryVisualAttachment(slot, bone);
        if (attachment == null)
            return;

        Node instance = item.Model.Instantiate();
        if (instance is not Node3D visual)
        {
            GameLogger.Error("EquipmentComponent.InventoryVisuals", $"EquipmentComponent: inventory visual scene '{item.Model.ResourcePath}' root must be Node3D.");
            instance?.QueueFree();
            return;
        }

        visual.Name = $"InventoryVisual_{slot}_{item.DisplayName}";
        if (slot == InventoryVisualSlot.Back)
        {
            visual.Position = VisualHandItemPosition;
            visual.RotationDegrees = VisualHandItemRotationDegrees;
            visual.Scale = VisualHandItemScale;
        }
        else
        {
            visual.Position = VisualUseItemPosition;
            visual.RotationDegrees = VisualUseItemRotationDegrees;
            visual.Scale = VisualUseItemScale;
        }
        attachment.AddChild(visual);
        _inventoryVisualNodes[slot] = visual;
    }

    private BoneAttachment3D GetOrCreateInventoryVisualAttachment(InventoryVisualSlot slot, MixamoBone bone)
    {
        if (_inventoryVisualAttachments.TryGetValue(slot, out BoneAttachment3D existing) &&
            GodotObject.IsInstanceValid(existing))
            return existing;

        if (_skeleton == null || !TryResolveBoneName(bone, out string boneName))
        {
            GameLogger.Error("EquipmentComponent.InventoryVisuals", $"EquipmentComponent: bone '{bone.ToMixamoName()}' was not found; inventory visual was skipped.");
            return null;
        }

        var attachment = new BoneAttachment3D
        {
            Name = $"InventoryVisual_{slot}Attachment",
            BoneName = boneName
        };
        _skeleton.AddChild(attachment);
        _inventoryVisualAttachments[slot] = attachment;
        return attachment;
    }

    private void ClearInventoryVisualNodes()
    {
        foreach (Node3D visual in _inventoryVisualNodes.Values)
        {
            if (GodotObject.IsInstanceValid(visual))
            {
                visual.GetParent()?.RemoveChild(visual);
                visual.QueueFree();
            }
        }
        _inventoryVisualNodes.Clear();

        foreach (BoneAttachment3D attachment in _inventoryVisualAttachments.Values)
        {
            if (GodotObject.IsInstanceValid(attachment))
            {
                attachment.GetParent()?.RemoveChild(attachment);
                attachment.QueueFree();
            }
        }
        _inventoryVisualAttachments.Clear();
    }
}
