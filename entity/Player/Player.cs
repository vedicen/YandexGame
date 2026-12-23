using Godot;
using System;

public partial class Player : AnimatedEntity
{
    protected override bool HandlesMovement => true;

    public PlayerStateMachine States { get; private set; }
    public InventoryUI InventoryUI { get; private set; }
    [Export] public PackedScene PlayerHUDScene { get; set; }
    public TradingStand ActiveTradingStand => _tradingStand;
    [Export] public PackedScene InventoryUIScene { get; set; }
    [Export] public PackedScene BuildMenuScene { get; set; }
    [Export] public PackedScene PauseMenuScene { get; set; }
    [Export] public PackedScene GameConsoleScene { get; set; }
    [Export] public PackedScene InteractButtonScene { get; set; }
    
    private Chest _openChest;
    private TradingStand _tradingStand;
    private interact_obj _inputLockSource;
    private Node _tradeDialog;
    private PlayerBowController _bowController;
    private PauseMenu _pauseMenu;
    private PlayerBuildingController _buildingController;
    private bool _lastPhysicsHadRangedWeapon;
    [Export(PropertyHint.Range, "0,1000000")]
    public int StartingMoney { get; set; } = 500;
    public int Money { get; private set; }
    public event Action<int> MoneyChanged;
    public override void _EnterTree()
    {
        if (int.TryParse(Name, out int peer)) SetMultiplayerAuthority(peer, true);
    }
    [ExportGroup("Movement")]

    [Export] public PlayerInputComponent playerInputComponent;
    public float Speed => Attributes.MoveSpeed;
    [Export] public float JumpVelocity { get; set; } = 4.5f;
    [Export] public float CrouchSpeedMultiplier { get; set; } = 0.5f;

    [ExportGroup("Camera Sensitivity")]
    [Export] public float MouseSensitivity { get; set; } = 0.003f;
    [Export] public float MinPitch { get; set; } = -80.0f; // Ограничение взгляда вниз (в градусах)
    [Export] public float MaxPitch { get; set; } = 60.0f;  // Ограничение взгляда вверх (в градусах)


    private Node3D _cameraPivot;
    private Camera3D _camera;
    private float _cameraRotationY;

    private PlayerInteractionController _interactionController;
    private float _cameraRotationX = 0f;
    private Control _tempUi;
    private BuildMenu _buildMenu;
    private PlayerHUD _playerHUD;
    private GameConsole _gameConsole;
    private double _buildInputLogTimer;
    public bool IsBuildPlacementActive => _buildingController?.IsActive == true;
    internal float BuildViewYaw => _cameraRotationY;
    public bool IsPauseMenuOpen => GodotObject.IsInstanceValid(_pauseMenu) && _pauseMenu.IsOpen;
    public bool IsConsoleOpen => _gameConsole?.IsOpen == true;
    public void CloseConsole() => _gameConsole?.Close();
    private readonly Item[] _hotbarItems = new Item[4];
    public event System.Action<int> HotbarChanged;
    

    public override void _Ready()
    {
        base._Ready();
        if (GodotObject.IsInstanceValid(Inventory))
            Inventory.Changed += ReconcileHotbarItems;
        
        playerInputComponent ??= GetNodeOrNull<PlayerInputComponent>("PlayerInputComponent");
        GameLogger.Info("Player", $"[BowDebug] Player ready: player={Name}, inputAuthority={playerInputComponent?.HasInputAuthority}, " +
            $"inputEnabled={playerInputComponent?.IsInputEnabled}, inventorySlots={Inventory?.Slots?.Count ?? 0}, " +
            $"equipmentSlots={Equipment?.Slots?.Count ?? 0}.");
        Money = StartingMoney;
        States = new PlayerStateMachine { Name = "States" };
        AddChild(States);
        if (playerInputComponent == null)
        {
            GameLogger.Error("Player", "Player requires a PlayerInputComponent child.");
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }

        AddToGroup("players");
        _interactionController = new PlayerInteractionController { Name = "InteractionController" };
        AddChild(_interactionController);
        VBoxContainer interactKeyList = GetNodeOrNull<VBoxContainer>("UI/InteractKeys");
        _interactionController.Configure(this, interactKeyList, InteractButtonScene);
        if (interactKeyList == null)
            GameLogger.Error("Player", "Player requires an InteractKeys container under UI.");
        else
            interactKeyList.Hide();

        _cameraPivot = GetNode<Node3D>("CameraPivot");
        _cameraRotationY = _cameraPivot.Rotation.Y;
        _camera = GetNode<Camera3D>("CameraPivot/SpringArm3D/Camera3D");
        _buildingController = new PlayerBuildingController();
        _buildingController.Configure(this, _camera);
        _bowController = new PlayerBowController { Name = "BowController" };
        AddChild(_bowController);
        _bowController.Configure(this, _camera);
        _tempUi = GetNodeOrNull<Control>("UI/tempUI");

        if (playerInputComponent.HasInputAuthority)
        {
            _camera.Current = true;
            _deathScreen = DeathScreenScene.Instantiate<DeathScreen>();
            // Terrain3D streams around the camera. Preload the spawn under black.
            _deathScreen.BlackedOut += () => _camera.GlobalPosition = RespawnPosition;
            AddChild(_deathScreen);
            _gameConsole = GameConsoleScene.Instantiate<GameConsole>();
            AddChild(_gameConsole);
            _gameConsole.Configure(this);
            if (InventoryUIScene == null)
            {
                GameLogger.Error("Player", "Player requires an InventoryUIScene.");
                return;
            }

            InventoryUI = InventoryUIScene.Instantiate<InventoryUI>();
            InventoryUI.Player = this;
            AddChild(InventoryUI);
            if (PlayerHUDScene != null)
            {
                _playerHUD = PlayerHUDScene.Instantiate<PlayerHUD>();
                _playerHUD.Player = this;
                GetNode<Control>("UI").AddChild(_playerHUD);
            }
            if (PauseMenuScene == null)
                GameLogger.Error("Player", "Player requires a PauseMenuScene.");
            else
            {
                _pauseMenu = PauseMenuScene.Instantiate<PauseMenu>();
                if (_pauseMenu == null)
                    GameLogger.Error("Player", "Player could not instantiate its PauseMenuScene as PauseMenu.");
                else
                {
                    _pauseMenu.Configure(this, !Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer());
                    GetNode<Control>("UI").AddChild(_pauseMenu);
                }
            }
            Equipment.Changed += OnBuildEquipmentChanged;
            if (BuildMenuScene != null && _tempUi != null)
            {
                _buildMenu = BuildMenuScene.Instantiate<BuildMenu>();
                _tempUi.AddChild(_buildMenu);
            }
            Callable.From(() => InventoryService.Instance?.RequestSnapshot()).CallDeferred();
        }
        else
        {
            _camera.Current = false;
            SetPhysicsProcess(false);
            GetNode<Control>("UI").Hide();
        }
    }

    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(Inventory))
            Inventory.Changed -= ReconcileHotbarItems;
        if (GodotObject.IsInstanceValid(Equipment))
            Equipment.Changed -= OnBuildEquipmentChanged;
        base._ExitTree();
    }

    private void ReconcileHotbarItems()
    {
        for (int i = 0; i < _hotbarItems.Length; i++)
        {
            Item item = _hotbarItems[i];
            if (item != null && FindInventoryItemSlot(item) < 0 && !SameItem(EquippedHandItem, item))
                SetHotbarItem(i, null);
        }
    }

    public void TogglePauseMenu()
    {
        if (playerInputComponent?.HasInputAuthority != true || States?.CanLook != true)
            return;

        if (!GodotObject.IsInstanceValid(_pauseMenu))
        {
            GameLogger.Error("Player", "Cannot toggle pause menu: PauseMenuScene was not instantiated.");
            return;
        }

        _pauseMenu.Toggle();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);

        if (playerInputComponent == null || !playerInputComponent.HasInputAuthority)
            return;

        Vector2 mouseMotion = playerInputComponent.ConsumeLookMotion();
        _buildingController?.NotifyMouseMotion(mouseMotion);
        if (!States.CanLook) return;
        if (playerInputComponent.IsMouseCaptured && mouseMotion != Vector2.Zero)
        {
            _cameraRotationY = Mathf.Wrap(
                _cameraRotationY - mouseMotion.X * MouseSensitivity,
                -Mathf.Pi,
                Mathf.Pi);

            _cameraRotationX -= mouseMotion.Y * MouseSensitivity;
            _cameraRotationX = Mathf.Clamp(_cameraRotationX, Mathf.DegToRad(MinPitch), Mathf.DegToRad(MaxPitch));

            Vector3 pivotRotation = _cameraPivot.Rotation;
            pivotRotation.Y = _cameraRotationY;
            pivotRotation.X = _cameraRotationX;
            _cameraPivot.Rotation = pivotRotation;
        }

        ReplicatedBowAimPitch = Mathf.Clamp(
            _cameraRotationX,
            -Mathf.DegToRad(45.0f),
            Mathf.DegToRad(45.0f));
    }

    public override void _PhysicsProcess(double delta)
    {
        base._PhysicsProcess(delta);

        if (playerInputComponent == null || !playerInputComponent.HasInputAuthority)
            return;

        _buildingController?.Update((float)delta);

        if (IsBuildPlacementActive)
        {
            _buildInputLogTimer += delta;
            if (_buildInputLogTimer >= 1.0)
            {
                _buildInputLogTimer = 0;
                GameLogger.Info("Player", $"[BuildDebug][Movement] state={States.Current}, canMove={States.CanMove}, " +
                    $"inputEnabled={playerInputComponent.IsInputEnabled}, movement={playerInputComponent.Movement}, " +
                    $"velocity={Velocity}, position={GlobalPosition}, " +
                    $"ghostValid={GodotObject.IsInstanceValid(_buildingController?.Ghost)}.");
            }
        }
        else
            _buildInputLogTimer = 0;

        if (!States.CanMove)
        {
            playerInputComponent.ClearAttack1Events();
            Velocity = new Vector3(0, Velocity.Y, 0);
            MoveEntity();
            States.UpdateMotion(IsOnFloor(), false, false);
            return;
        }

        Vector3 velocity = Velocity;


        if (playerInputComponent.JumpPressed && IsOnFloor())
            velocity.Y = JumpVelocity;

        Vector2 inputDir = playerInputComponent.Movement;
        Vector3 localDirection = new Basis(Vector3.Up, _cameraRotationY) * new Vector3(inputDir.X, 0, inputDir.Y);
        localDirection.Y = 0;
        localDirection = localDirection.Normalized();
        Vector3 direction = (Transform.Basis * localDirection).Normalized();
        if (localDirection != Vector3.Zero && !_bowController.IsCharging)
            FaceMoveDirection(localDirection);
        bool crouching = playerInputComponent.Crouching;
        bool running = playerInputComponent.Running && !crouching && direction != Vector3.Zero;
        float movementSpeed = Speed * (crouching
            ? CrouchSpeedMultiplier
            : running ? RunMultiplier : 1.0f);

        if (direction != Vector3.Zero)
        {
            velocity.X = direction.X * movementSpeed;
            velocity.Z = direction.Z * movementSpeed;
        }
        else
        {
            velocity.X = Mathf.MoveToward(Velocity.X, 0, Speed);
            velocity.Z = Mathf.MoveToward(Velocity.Z, 0, Speed);
        }

        Velocity = velocity;
        MoveEntity();
        if (AwaitingRespawn) return;

        States.UpdateMotion(IsOnFloor(), direction != Vector3.Zero, crouching, running);

        if (!IsOnFloor())
        {
            PlayJumping();
        }
        else if (crouching)
        {
            if (direction == Vector3.Zero)
                PlayCrouchedIdle();
            else
                PlayCrouchedWalk();
        }
        else if (direction == Vector3.Zero)
        {
            PlayIdle();
        }
        else if (running)
        {
            PlayRunForEquippedWeapon();
        }
        else
        {
            PlayWalk();
        }

        RangedWeapon bow = Equipment?.EquippedWeapon as RangedWeapon;
        if ((bow != null) != _lastPhysicsHadRangedWeapon)
        {
            _lastPhysicsHadRangedWeapon = bow != null;
            GameLogger.Info("Player", $"[BowDebug] Ranged weapon input path {(bow != null ? "enabled" : "disabled")}: " +
                $"player={Name}, equippedType={Equipment?.EquippedWeapon?.GetType().Name ?? "<none>"}, " +
                $"equippedName={Equipment?.EquippedWeapon?.DisplayName ?? "<none>"}.");
        }

        if (bow != null)
        {
            _bowController.Process(bow, (float)delta);
            if (_bowController.IsCharging)
                FaceMoveDirection(new Basis(Vector3.Up, _cameraRotationY) * Vector3.Forward);
        }
        else
        {
            _bowController.Cancel();
            playerInputComponent.ClearAttack1Events();
            if (States.CanAttack && playerInputComponent.Attack1Pressed)
                PlayAttack1();
            else if (States.CanAttack && playerInputComponent.Attack2Pressed)
                PlayAttack2();
        }
    }

    private Tween _unarmedHit;

    internal void StartUnarmedHit()
    {
        if (!Multiplayer.IsServer() || AwaitingRespawn || _unarmedHit?.IsRunning() == true)
            return;

        _unarmedHit = CreateTween().SetProcessMode(Tween.TweenProcessMode.Physics);
        _unarmedHit.TweenInterval(0.15);
        _unarmedHit.TweenCallback(Callable.From(ApplyUnarmedHit));
        _unarmedHit.TweenInterval(0.3);
    }

    private void ApplyUnarmedHit()
    {
        if (AwaitingRespawn || EquippedHandItem != null || EquippedWeapon != null) return;
        Vector3 forward = GlobalBasis * Vector3.Forward.Rotated(Vector3.Up, ReplicatedModelFacing);
        Vector3 center = GlobalPosition + forward * 0.9f;
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = new SphereShape3D { Radius = 0.65f },
            Transform = new Transform3D(Basis.Identity, center),
            CollisionMask = 3,
            CollideWithAreas = true,
            CollideWithBodies = true,
        };
        PhysicsBody3D closest = null;
        BuildingInstance block = null;
        float best = float.PositiveInfinity;
        foreach (var hit in GetWorld3D().DirectSpaceState.IntersectShape(query))
        {
            if (hit["collider"].AsGodotObject() is BuildingBatch batch)
            {
                int shape = hit["shape"].AsInt32();
                var pose = batch.ShapeOwnerGetTransform(batch.ShapeFindOwner(shape));
                float d = batch.ToGlobal(pose.Origin).DistanceSquaredTo(center);
                if (d >= best) continue;
                best = d;
                block = batch.FromShape(shape);
                closest = null;
                continue;
            }
            if (hit["collider"].AsGodotObject() is not BoneHitbox box) continue;
            PhysicsBody3D target = box.TargetEntity;
            if (target == this || target?.State()?.Health == null || target.State().Health.CurrentHealth <= 0 ||
                (target is Player && !WorldSaveStore.FriendlyFireEnabled)) continue;
            float distance = box.GlobalPosition.DistanceSquaredTo(center);
            if (distance >= best) continue;
            closest = target;
            block = null;
            best = distance;
        }
        if (block != null) block.Batch.Hit(block, 5f, ToolType.None);
        else if (closest?.State()?.Health.TakeDamageFrom(this, 5f) == true)
            InventoryService.Instance?.Publish();
    }

    private void pressed_interact_key()
    {
        _interactionController?.Interact();
    }

    public void interact_show(interact_obj interactable) => _interactionController?.Show(interactable);

    public void interact_hide(interact_obj source = null) => _interactionController?.Hide(source);

    public override void _Input(InputEvent ev)
    {
        if (playerInputComponent?.HasInputAuthority != true) return;
        if (ev.IsActionPressed("console") && !ev.IsEcho())
        {
            _gameConsole?.Toggle();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_gameConsole?.IsOpen == true)
            return;
        if (InventoryUI?.IsOpen == true)
        {
            for (int i = 0; i < 4; i++)
            {
                if (!ev.IsActionPressed($"hotbar{i + 1}") || ev.IsEcho())
                    continue;

                Control hovered = GetViewport().GuiGetHoveredControl();
                while (hovered != null && hovered is not ItemUI)
                    hovered = hovered.GetParent() as Control;
                if (hovered is ItemUI itemUI && itemUI.Inventory == Inventory &&
                    Inventory.Valid(itemUI.Index) &&
                    IsHotbarItemType(Inventory.Slots[itemUI.Index]?.Item))
                {
                    SetHotbarItem(i, Inventory.Slots[itemUI.Index].Item);
                    GetViewport().SetInputAsHandled();
                    return;
                }
            }
        }
        if (playerInputComponent.IsInputEnabled && States.CanMove)
        {
            for (int i = 0; i < 4; i++)
            {
                if (!ev.IsActionPressed($"hotbar{i + 1}") || ev.IsEcho())
                    continue;
                // Changing hotbar item cancels the active placement before the
                // equipment update arrives, so the ghost cannot linger.
                if (IsBuildPlacementActive)
                {
                    _buildingController.Clear();
                }
                ActivateHotbarSlot(i);
                GetViewport().SetInputAsHandled();
                return;
            }
        }
        if (States.Current == PlayerStateMachine.State.Trading)
        {
            if (ev is InputEventKey { Pressed: true, Echo: false } tradeKey &&
                (tradeKey.PhysicalKeycode == Key.Tab || tradeKey.Keycode == Key.Escape))
            {
                CloseInventory();
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } &&
            playerInputComponent.IsInputEnabled &&
            States.Current == PlayerStateMachine.State.Locomotion &&
            (EquippedHandItem is Hammer hammer && hammer.Blueprints?.Count > 0))
        {
            GameLogger.Info("Player", $"[BuildDebug][Input] RMB opens menu; player={Name}, item={EquippedHandItem?.DisplayName}, " +
                $"state={States.Current}, inputEnabled={playerInputComponent.IsInputEnabled}.");
            States.Transition(PlayerStateMachine.State.BuildMenu);
            _buildMenu?.Open(this, (Hammer)EquippedHandItem);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } &&
            States.Current == PlayerStateMachine.State.Locomotion && _buildingController.SelectedBuilding != null)
        {
            Node3D buildingGhost = _buildingController.Ghost;
            Blueprint selectedBuilding = _buildingController.SelectedBuilding;
            if (buildingGhost == null || !GodotObject.IsInstanceValid(buildingGhost) || !buildingGhost.IsInsideTree())
                GameLogger.Warning("Player", "[BuildDebug][Place] Cannot place: building ghost is missing or outside the scene tree.");
            else if (!_buildingController.CanAfford(selectedBuilding))
                GameLogger.Warning("Player", $"[BuildDebug][Place] Not enough materials for '{selectedBuilding.DisplayName}'.");
            else
            {
                GameLogger.Info("Player", $"[BuildDebug][Place] request='{selectedBuilding.DisplayName}', position={buildingGhost.GlobalPosition}, " +
                    $"rotationY={buildingGhost.GlobalRotation.Y}, inventoryService={GodotObject.IsInstanceValid(InventoryService.Instance)}.");
                PlayAttack1();
                InventoryService.Instance?.RequestBuild(this, selectedBuilding,
                    buildingGhost.GlobalPosition, buildingGhost.GlobalRotation.Y);
            }
            GetViewport().SetInputAsHandled();
            return;
        }

        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp })
        {
            if (IsBuildPlacementActive &&
                States.Current == PlayerStateMachine.State.Locomotion &&
                playerInputComponent.IsInputEnabled)
            {
                _buildingController.Rotate(1);
                GetViewport().SetInputAsHandled();
            }
            else if (States.Current == PlayerStateMachine.State.Locomotion &&
                playerInputComponent.IsInputEnabled && _interactionController?.CanCycle == true)
            {
                _interactionController.Cycle(-1);
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown })
        {
            if (IsBuildPlacementActive &&
                States.Current == PlayerStateMachine.State.Locomotion &&
                playerInputComponent.IsInputEnabled)
            {
                _buildingController.Rotate(-1);
                GetViewport().SetInputAsHandled();
            }
            else if (States.Current == PlayerStateMachine.State.Locomotion &&
                playerInputComponent.IsInputEnabled && _interactionController?.CanCycle == true)
            {
                _interactionController.Cycle(1);
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        if (ev is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode == Key.Escape && States.Current == PlayerStateMachine.State.BuildMenu)
        {
            _buildMenu?.Hide();
            States.Transition(PlayerStateMachine.State.Locomotion);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (key.Keycode == Key.Escape && States.Current == PlayerStateMachine.State.Locomotion &&
            _buildingController.SelectedBuilding != null)
        {
            _buildingController.Clear();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (key.PhysicalKeycode == Key.Tab && States.Current == PlayerStateMachine.State.BuildMenu)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        bool closeOpenInventory =
            key.PhysicalKeycode == Key.Tab ||
            key.Keycode == Key.Escape && !States.CanMove;
        if (!playerInputComponent.IsInputEnabled)
        {
            if (closeOpenInventory &&
                States.Current is PlayerStateMachine.State.Chest or PlayerStateMachine.State.Inventory)
            {
                CloseInventory();
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        if (key.PhysicalKeycode == Key.Tab || key.Keycode == Key.Escape && !States.CanMove)
        {
            if (States.CanMove) { States.Transition(PlayerStateMachine.State.Inventory); InventoryUI.Open(null); }
            else CloseInventory();
            GetViewport().SetInputAsHandled();
        }
        else if (key.PhysicalKeycode == Key.E && States.Current == PlayerStateMachine.State.Locomotion &&
            !IsBuildPlacementActive)
        {
            pressed_interact_key();
            GetViewport().SetInputAsHandled();
        }
    }
    public void SelectBuilding(Blueprint blueprint) => _buildingController?.Select(blueprint);

    private void OnBuildEquipmentChanged() => _buildingController?.OnEquipmentChanged();

    internal void HideBuildMenuForPlacement() => _buildMenu?.Hide();

    internal static bool SameItem(Item left, Item right) => left == right ||
        (!string.IsNullOrEmpty(left?.ResourcePath) && left.ResourcePath == right?.ResourcePath);

    public void SetChest(Chest chest)
    {
        if (_openChest == chest) return;
        Chest previousChest = _openChest;
        _openChest = chest;
        if (chest != null)
        {
            if (playerInputComponent?.HasInputAuthority == true)
                BeginInteraction(chest);
            States.Transition(PlayerStateMachine.State.Chest);
            InventoryUI?.Open(chest);
        }
        else if (States.Current == PlayerStateMachine.State.Chest)
        {
            States.Transition(PlayerStateMachine.State.Locomotion);
            InventoryUI?.Close();
            if (_inputLockSource == previousChest)
                EndInteraction(previousChest);
        }
    }

    public bool BeginTrading(TradingStand stand)
    {
        if (stand == null || States.Current != PlayerStateMachine.State.Locomotion ||
            IsBuildPlacementActive || _tradingStand != null)
            return false;

        _tradingStand = stand;
        if (States.Transition(PlayerStateMachine.State.Trading))
            return true;

        _tradingStand = null;
        return false;
    }

    public bool BeginInteraction(interact_obj source)
    {
        if (source == null || !GodotObject.IsInstanceValid(source) ||
            playerInputComponent?.HasInputAuthority != true || _inputLockSource != null)
            return false;

        _inputLockSource = source;
        playerInputComponent.SetInputEnabled(false);
        return true;
    }

    public void EndInteraction(interact_obj source)
    {
        if (_inputLockSource != source)
            return;

        _inputLockSource = null;
        playerInputComponent?.SetInputEnabled(true);
    }

    public void SetTradeDialog(Node dialog)
    {
        _tradeDialog = dialog;
    }

    public void ShowTradeOffer(string itemPaths, int price, string itemNames)
    {
        if (GodotObject.IsInstanceValid(_tradeDialog))
            _tradeDialog.Call("show_trade_offer", itemPaths, price, itemNames);
    }

    public void ShowTradeResult(string message, bool closeOffer)
    {
        if (GodotObject.IsInstanceValid(_tradeDialog))
            _tradeDialog.Call("show_trade_result", message, closeOffer);
    }

    public void SetMoney(int amount)
    {
        if (Money == amount) return;
        Money = amount;
        MoneyChanged?.Invoke(Money);
    }

    public void EndTrading(TradingStand stand)
    {
        if (_tradingStand != stand)
            return;

        _tradingStand = null;
        _tradeDialog = null;
        if (States.Current == PlayerStateMachine.State.Trading)
            States.Transition(PlayerStateMachine.State.Locomotion);
    }

    public void CloseTradingFromServer(TradingStand stand)
    {
        if (_tradingStand == stand)
            stand?.CloseFallbackMenu(this);
    }

    public void CloseInventory()
    {
        if (States.Current == PlayerStateMachine.State.Trading)
        {
            _tradingStand?.CloseFallbackMenu(this);
            return;
        }

        InventoryService.Instance?.Send("close", this);
        Chest previousChest = _openChest;
        _openChest = null;
        if (States.Current is PlayerStateMachine.State.Chest or PlayerStateMachine.State.Inventory)
        {
            States.Transition(PlayerStateMachine.State.Locomotion);
            GameLogger.Info("Player", $"[BuildDebug][Inventory] closed; state={States.Current}, " +
                $"placementActive={IsBuildPlacementActive}, " +
                $"ghostValid={GodotObject.IsInstanceValid(_buildingController?.Ghost)}.");
        }
        InventoryUI?.Close();
        if (_inputLockSource == previousChest && previousChest != null)
            EndInteraction(previousChest);
    }

    public Item GetHotbarItem(int index) => index >= 0 && index < _hotbarItems.Length ? _hotbarItems[index] : null;

    public bool IsHotbarItemType(Item item) => item is HandItem or UsableItem;

    public void SetHotbarItem(int index, Item item)
    {
        if (index < 0 || index >= _hotbarItems.Length || item != null && !IsHotbarItemType(item))
            return;
        _hotbarItems[index] = item;
        HotbarChanged?.Invoke(index);
    }

    public int CountInInventory(Item item)
    {
        if (item == null || Inventory?.Slots == null)
            return 0;
        int count = 0;
        for (int i = 0; i < Inventory.ItemSlotEnd; i++)
            if (SameItem(Inventory.Slots[i]?.Item, item))
                count += Inventory.Slots[i].ItemCount;
        return count;
    }

    private void ActivateHotbarSlot(int index)
    {
        Item item = GetHotbarItem(index);
        if (item == null || Inventory?.Slots == null || InventoryService.Instance == null)
            return;

        if (item is HandItem handItem)
        {
            if (SameItem(EquippedHandItem, handItem))
                return;
            int sourceIndex = FindInventoryItemSlot(item);
            if (sourceIndex >= Inventory.FirstItemSlot && Equipment.Valid(0))
                InventoryService.Instance.Send("move", this, Inventory.GetPath().ToString(), sourceIndex,
                    Equipment.GetPath().ToString(), 0);
            return;
        }

        if (item is UsableItem)
        {
            int sourceIndex = FindInventoryItemSlot(item);
            if (sourceIndex >= Inventory.FirstItemSlot)
                InventoryService.Instance.Send("use", this, Inventory.GetPath().ToString(), sourceIndex);
        }
    }

    private int FindInventoryItemSlot(Item item)
    {
        for (int i = Inventory.FirstItemSlot; i < Inventory.ItemSlotEnd; i++)
            if (SameItem(Inventory.Slots[i]?.Item, item))
                return i;
        return -1;
    }

    public int FindHotbarItemSlot(Item item)
    {
        if (SameItem(EquippedHandItem, item))
            return 0;
        return FindInventoryItemSlot(item);
    }


}
