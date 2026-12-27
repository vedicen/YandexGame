using Godot;
using System;

public partial class AnimatedEntity : Entity
{
	private WeaponScene _naturalWeaponScene;
	private WeaponScene _swingScene;

	private WeaponScene GetNaturalWeaponScene(NaturalWeapon weapon)
	{
		if (GodotObject.IsInstanceValid(_naturalWeaponScene))
		{
			if (_naturalWeaponScene.Weapon == weapon)
				return _naturalWeaponScene;
			_naturalWeaponScene.QueueFree();
		}

		Node3D attachment = weapon.AttachToHand ? Equipment.GetRightHandAttachment() : _modelRoot;
		if (attachment == null || weapon.HandItemScene == null)
			return null;

		_naturalWeaponScene = weapon.HandItemScene.Instantiate<WeaponScene>();
		attachment.AddChild(_naturalWeaponScene);
		_naturalWeaponScene.ConfigureCombat(this, weapon);
		return _naturalWeaponScene;
	}

	internal void EndMeleeSwing()
	{
		if (GodotObject.IsInstanceValid(_swingScene))
			_swingScene.EndSwing();
		_swingScene = null;
	}

	private void OnEquipmentChanged()
	{
		if (GodotObject.IsInstanceValid(_swingScene) && _swingScene.Weapon != ActiveWeapon)
			EndMeleeSwing();
		SyncEquippedArmor();
		Stack weaponStack = _equipmentComponent?.Valid(0) == true
			? _equipmentComponent.Slots[0]
			: null;
		if (weaponStack == null)
		{
			if (EquippedHandItem != null)
			{
				EnsureEquipmentComponent().EquipWeapon(null);
				RefreshWeaponAttackAnimations();
			}
			return;
		}

		if (weaponStack.Item is not HandItem handItem)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' equipment slot only accepts HandItem items.");
			return;
		}

		if (!CanUseHandItem(handItem))
		{
			if (EquippedHandItem != null || EquippedWeapon != null)
			{
				EnsureEquipmentComponent().EquipWeapon(null);
				RefreshWeaponAttackAnimations();
			}
			return;
		}

		if (ReferenceEquals(EquippedHandItem, handItem) ||
			(!string.IsNullOrEmpty(EquippedHandItem?.ResourcePath) &&
			 EquippedHandItem.ResourcePath == handItem.ResourcePath))
			return;

		EnsureEquipmentComponent().EquipHandItem(handItem);
		RefreshWeaponAttackAnimations();
	}

	protected void RefreshWeaponAttackAnimations()
	{
		if (_runtimeAnimationLibrary == null)
			return;
		bool rangedWeaponStateChanged = _animationTree != null &&
			_animationTreeHasRangedWeapon != (EquippedWeapon is RangedWeapon);

		MeleeWeapon meleeWeapon = ActiveWeapon as MeleeWeapon;
		ReplaceWeaponAttackAnimation("Attack1", Attack1AnimationScene, meleeWeapon?.Attack1AnimationScene);
		ReplaceWeaponAttackAnimation("Attack2", Attack2AnimationScene, meleeWeapon?.Attack2AnimationScene);
		AddRangedWeaponAnimations(_runtimeAnimationLibrary, EquippedWeapon as RangedWeapon);
		if (_runtimeAnimationLibrary.HasAnimation("ItemAction"))
			_runtimeAnimationLibrary.RemoveAnimation("ItemAction");
		AddUpperBodyAnimation(_runtimeAnimationLibrary, EquippedHandItem?.ActionAnimationScene, "ItemAction");

		if (_animationTree != null)
		{
			if (rangedWeaponStateChanged)
			{
				BuildAnimationTree();
				ApplyAnimation(_replicatedAnimation);
				if (_replicatedBowState != "Idle")
					ApplyBowState(_replicatedBowState);
			}
		}
	}

	public bool HasProjectileInInventory(WeaponProjectile requiredProjectile)
	{
		if (requiredProjectile == null || Inventory?.Slots == null)
			return false;

		for (int i = Inventory.FirstItemSlot; i < Inventory.ItemSlotEnd; i++)
		{
			Stack stack = Inventory.Slots[i];
			if (stack?.Item is WeaponProjectile projectile &&
				(projectile == requiredProjectile || projectile.ResourcePath == requiredProjectile.ResourcePath) &&
				stack.ItemCount > 0)
				return true;
		}

		return false;
	}

	public bool TryConsumeProjectileFromInventory(WeaponProjectile requiredProjectile)
	{
		if (requiredProjectile == null || Inventory?.Slots == null)
			return false;

		for (int i = Inventory.FirstItemSlot; i < Inventory.ItemSlotEnd; i++)
		{
			Stack stack = Inventory.Slots[i];
			if (stack?.Item is not WeaponProjectile projectile ||
				(projectile != requiredProjectile && projectile.ResourcePath != requiredProjectile.ResourcePath) ||
				stack.ItemCount <= 0)
				continue;

			stack.ItemCount--;
			stack.Collected = Math.Min(stack.Collected, stack.ItemCount);
			if (stack.ItemCount == 0)
				Inventory.Slots[i] = null;
			Inventory.NotifyChanged();
			return true;
		}

		return false;
	}

	public bool TryFireBowAt(Vector3 targetPosition, float chargeTime, Vector3? flightDirection = null)
	{
		if (Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer())
			return false;

		if (EquippedWeapon is not RangedWeapon bow || !bow.HasValidConfiguration)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' cannot fire: no valid ranged weapon is equipped.");
			return false;
		}

		if (!float.IsFinite(chargeTime) || chargeTime < bow.MinChargeTime)
		{
			GameLogger.Warning("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' cannot fire: charge time {chargeTime} is below the weapon minimum.");
			return false;
		}

		Vector3 originDirection = (targetPosition - GlobalPosition).Normalized();
		Marker3D projectileSpawn = _equipmentComponent?.GetEquippedProjectileSpawn();
		Vector3 origin = projectileSpawn != null
			? projectileSpawn.GlobalPosition
			: GlobalPosition + Vector3.Up * 1.35f + originDirection * 0.8f;
		Vector3 direction = flightDirection ?? targetPosition - origin;
		if (direction.LengthSquared() <= 0.0001f)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' cannot fire: target position is too close to the projectile origin.");
			return false;
		}

		if (!TryConsumeProjectileFromInventory(bow.RequiredProjectile))
			return false;

		float clampedCharge = Mathf.Clamp(chargeTime, bow.MinChargeTime, bow.MaxChargeTime);
		float chargePercent = Mathf.Clamp(
			(clampedCharge - bow.MinChargeTime) / (bow.MaxChargeTime - bow.MinChargeTime),
			0.0f,
			1.0f);
		float damage = bow.Damage * (0.5f + 0.5f * chargePercent);
		string projectileName = $"{Name}_Arrow_{Time.GetTicksMsec()}";

		BroadcastBowAnimationState("Shooting");
		InventoryService.Instance?.Publish();
		if (Multiplayer.HasMultiplayerPeer())
		{
			Rpc(nameof(SpawnNpcBowProjectile), projectileName, bow.ResourcePath,
				bow.RequiredProjectile.ResourcePath, origin, direction.Normalized(), damage);
			return true;
		}

		WeaponProjectileScene instance = bow.SpawnProjectile(
			this, GetTree().CurrentScene, projectileName, bow.RequiredProjectile,
			origin, direction.Normalized(), damage);
		if (instance == null)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' failed to spawn projectile '{projectileName}'.");
			return false;
		}

		return true;
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SpawnNpcBowProjectile(
		string projectileName,
		string weaponResourcePath,
		string projectileResourcePath,
		Vector3 origin,
		Vector3 direction,
		float damage)
	{
		if (Multiplayer.HasMultiplayerPeer())
		{
			long sender = Multiplayer.GetRemoteSenderId();
			if (sender != 0 && sender != 1)
				return;
		}

		RangedWeapon bow = GD.Load<RangedWeapon>(weaponResourcePath);
		WeaponProjectile projectile = GD.Load<WeaponProjectile>(projectileResourcePath);
		if (bow == null || projectile == null)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' failed to load projectile resources for '{projectileName}'.");
			return;
		}

		WeaponProjectileScene instance = bow.SpawnProjectile(
			this, GetTree().CurrentScene, projectileName, projectile, origin, direction, damage);
		if (instance == null)
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' failed to spawn replicated projectile '{projectileName}'.");
	}

	public virtual bool TryEquipWeaponFromInventory(int inventorySlot)
	{
		return Inventory?.Valid(inventorySlot) == true && inventorySlot >= Inventory.FirstItemSlot &&
			Inventory.Slots[inventorySlot]?.Item is Weapon &&
			TryEquipHandItemFromInventory(inventorySlot);
	}

	public virtual bool CanUseHandItem(HandItem item) => item != null;

	public bool TryEquipHandItemFromInventory(int inventorySlot)
	{
		if (Inventory == null || _equipmentComponent?.Valid(0) != true ||
			!Inventory.Valid(inventorySlot) || inventorySlot < Inventory.FirstItemSlot ||
			inventorySlot >= Inventory.ItemSlotEnd ||
			Inventory.Slots[inventorySlot]?.Item is not HandItem handItem || !CanUseHandItem(handItem))
			return false;

		PackedScene model = handItem.Model;
		if (model == null)
		{
			GameLogger.Error("AnimatedEntity.Equipment", $"AnimatedEntity '{Name}' cannot equip hand item '{handItem.DisplayName}' without a model.");
			return false;
		}

		return Inventory.Transfer(inventorySlot, _equipmentComponent, 0);
	}

	public bool TryStowEquippedRangedWeaponWithoutAmmo()
	{
		if (EquippedWeapon is not RangedWeapon bow ||
			HasProjectileInInventory(bow.RequiredProjectile) ||
			Inventory == null || _equipmentComponent?.Valid(0) != true ||
			!Inventory.CanAdd(bow, 1))
			return false;

		if (Inventory.AddUnits(bow, 1, _equipmentComponent.Slots[0]?.Collected ?? 0) != 0)
			return false;
		_equipmentComponent.Slots[0] = null;
		_equipmentComponent.NotifyChanged();
		return true;
	}

	public void TryAutoEquipRangedWeaponWithAmmo()
	{
		if (Inventory?.Slots == null)
			return;

		Weapon heldWeapon = EquippedWeapon;
		int bestSlot = -1;
		Rarity bestRarity = heldWeapon?.Rarity ?? (Rarity)(-1);

		for (int i = Inventory.FirstItemSlot; i < Inventory.ItemSlotEnd; i++)
		{
			if (Inventory.Slots[i]?.Item is not RangedWeapon bow ||
				bow.Model == null ||
				!HasProjectileInInventory(bow.RequiredProjectile) ||
				bow.Rarity <= bestRarity)
				continue;

			bestSlot = i;
			bestRarity = bow.Rarity;
		}

		if (bestSlot >= 0)
			TryEquipWeaponFromInventory(bestSlot);
	}

	public bool IsWeaponUpgrade(Weapon weapon) =>
		weapon != null && (EquippedWeapon == null || weapon.Rarity > EquippedWeapon.Rarity);

	private EquipmentComponent EnsureEquipmentComponent()
	{
		_equipmentComponent ??= GetNodeOrNull<EquipmentComponent>("EquipmentComponent");
		if (_equipmentComponent != null)
			return _equipmentComponent;

		_equipmentComponent = new EquipmentComponent { Name = "EquipmentComponent" };
		AddChild(_equipmentComponent);
		return _equipmentComponent;
	}


	private void SyncEquippedArmor()
	{
		EquipmentComponent equipment = EnsureEquipmentComponent();
		foreach (ArmorSlot slot in Enum.GetValues<ArmorSlot>())
		{
			int index = equipment.GetArmorSlotIndex(slot);
			Armor armor = equipment.Valid(index) ? equipment.Slots[index]?.Item as Armor : null;
			Attributes.SetArmor(slot, armor?.Kind == slot ? armor.Defense : 0);
			if (armor == null || armor.Kind != slot)
			{
				equipment.ClearArmor(slot);
				continue;
			}

			equipment.EquipArmor(armor);
		}
	}

}
