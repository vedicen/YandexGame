using System.Collections.Generic;
using Godot;

public partial class PlayerInteractionController : Node
{
    private Player _player;
    private VBoxContainer _buttonContainer;
    private PackedScene _buttonScene;
    private readonly record struct Target(Node Source, int Attempt = -1)
    {
        public string Label => Source switch
        {
            PickupHarvestBatch batch => batch.Drop.DisplayName,
            AnimatedEnemy mob => $"{(string.IsNullOrEmpty(mob.DisplayName) ? mob is EnemySkeleton ? "Скелет" : "Союзник" : mob.Tr(mob.DisplayName))} · " + (Attempt switch
            {
                0 => "Построить дом",
                1 => "Доставить 50 брёвен",
                2 => "Узнать ход работы",
                3 => "Отменить поручения",
                _ => "Дать поручение"
            }),
            _ => ((interact_obj)Source).interaction_name
        };
    }

    private readonly List<Target> _nearbyInteractables = new();
    private readonly HashSet<(PickupHarvestBatch Batch, int Attempt)> _pickups = new();
    private double _pickupCheck;
    private readonly List<Button> _buttons = new();
    private int _selectedIndex;
    private AnimatedEnemy _expanded;
    private Label _reply;
    private double _replyTime;

    internal void ShowReply(string message)
    {
        if (_reply == null)
        {
            _reply = new Label { HorizontalAlignment = HorizontalAlignment.Center };
            _player.GetNode("UI").AddChild(_reply);
            _reply.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
            _reply.GrowHorizontal = Control.GrowDirection.Both;
            _reply.Position += Vector2.Down * 80;
        }
        _reply.Text = message;
        _reply.Show();
        _replyTime = 5;
    }

    public bool CanCycle => _nearbyInteractables.Count > 1;

    public void Configure(Player player, VBoxContainer buttonContainer, PackedScene buttonScene)
    {
        _player = player;
        _buttonContainer = buttonContainer;
        _buttonScene = buttonScene;
        SetProcess(player.playerInputComponent.HasInputAuthority);
    }

    public override void _Process(double delta)
    {
        if (_replyTime > 0 && (_replyTime -= delta) <= 0) _reply.Hide();
        _pickupCheck -= delta;
        if (_pickupCheck > 0) return;
        _pickupCheck = 0.12;
        _pickups.Clear();
        if (_expanded != null && !NetworkManager.CanCommand(_player, _expanded)) _expanded = null;
        if (!_player.AwaitingRespawn && GetTree().CurrentScene is NetworkManager world)
        {
            world.Harvest.FindPickups(_player.GlobalPosition, _pickups);
            foreach (var node in GetTree().GetNodesInGroup("commandable"))
                if (node is AnimatedEnemy mob && mob.GetParent() == world.EnemiesContainer &&
                    NetworkManager.CanCommand(_player, mob) && mob != _expanded &&
                    !_nearbyInteractables.Contains(new Target(mob))) Add(new Target(mob));
        }
        for (int i = _nearbyInteractables.Count - 1; i >= 0; i--)
        {
            var target = _nearbyInteractables[i];
            if (target.Source is AnimatedEnemy enemy && (!NetworkManager.CanCommand(_player, enemy) ||
                    (target.Attempt >= 0) != (enemy == _expanded)) ||
                target.Source is PickupHarvestBatch batch && !_pickups.Remove((batch, target.Attempt)))
                RemoveAt(i);
        }
        foreach (var (batch, attempt) in _pickups)
            Add(new Target(batch, attempt));
    }

    public void Show(interact_obj interactable)
    {
        if (_player?.playerInputComponent?.HasInputAuthority != true ||
            !GodotObject.IsInstanceValid(interactable) ||
            _nearbyInteractables.Contains(new Target(interactable)))
            return;

        Add(new Target(interactable));
    }

    private void Add(Target target)
    {
        _nearbyInteractables.Add(target);
        _buttons.Add(null);
        if (_nearbyInteractables.Count == 1)
            _selectedIndex = 0;
        RefreshButtons();
    }

    public void Hide(interact_obj source = null)
    {
        if (source == null)
        {
            foreach (Button button in _buttons)
                FreeButton(button);

            _nearbyInteractables.Clear();
            _selectedIndex = 0;
            _buttons.Clear();
            RefreshButtons();
            return;
        }

        int index = _nearbyInteractables.IndexOf(new Target(source));
        if (index < 0)
            return;
        RemoveAt(index);
    }

    private void RemoveAt(int index)
    {
        if (index < _buttons.Count)
        {
            Button button = _buttons[index];
            _buttons.RemoveAt(index);
            FreeButton(button);
        }

        _nearbyInteractables.RemoveAt(index);
        if (_nearbyInteractables.Count == 0)
            _selectedIndex = 0;
        else
        {
            if (index < _selectedIndex)
                _selectedIndex--;
            _selectedIndex = Mathf.Clamp(_selectedIndex, 0, _nearbyInteractables.Count - 1);
        }
        RefreshButtons();
    }

    public void Cycle(int direction)
    {
        if (!CanCycle)
            return;

        _selectedIndex = (_selectedIndex + direction + _nearbyInteractables.Count)
            % _nearbyInteractables.Count;
        RefreshButtons();
    }

    public bool Interact()
    {
        if (_player.States.Current != PlayerStateMachine.State.Locomotion ||
            !_player.playerInputComponent.IsInputEnabled || _nearbyInteractables.Count == 0)
            return false;

        var target = _nearbyInteractables[_selectedIndex];
        if (!GodotObject.IsInstanceValid(target.Source) || target.Source.IsQueuedForDeletion())
            return false;
        if (_player.IsBuildPlacementActive)
            _player.CancelBuildPlacement();
        if (target.Source is AnimatedEnemy mob && GetTree().CurrentScene is NetworkManager world)
        {
            if (!NetworkManager.CanCommand(_player, mob)) return false;
            _expanded = target.Attempt < 0 ? mob : null;
            if (_expanded != null)
            {
                _nearbyInteractables.RemoveAt(_selectedIndex);
                for (int i = 0; i < 4; i++)
                    _nearbyInteractables.Insert(_selectedIndex + i, new Target(mob, i));
                RefreshButtons();
            }
            else world.Order(mob, (NetworkManager.Command)target.Attempt);
            _pickupCheck = 0;
            return true;
        }
        if (target.Source is PickupHarvestBatch batch)
        {
            batch.Collect(target.Attempt);
            _pickupCheck = 0;
            return true;
        }
        var interactable = (interact_obj)target.Source;
        if (interactable.disable_input_on_interact &&
            interactable is not Chest &&
            !_player.BeginInteraction(interactable))
            return false;

        interactable.interact(_player);
        return true;
    }

    public override void _ExitTree()
    {
        foreach (Button button in _buttons)
            FreeButton(button);
        _buttons.Clear();
        _nearbyInteractables.Clear();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationTranslationChanged && IsNodeReady()) RefreshButtons();
    }

    private void RefreshButtons()
    {
        if (_buttonContainer == null)
            return;

        while (_buttons.Count < _nearbyInteractables.Count)
            _buttons.Add(null);

        for (int i = 0; i < _buttons.Count; i++)
        {
            Button button = _buttons[i];
            if (button != null && !GodotObject.IsInstanceValid(button))
                button = null;

            if (button == null)
            {
                if (_buttonScene == null)
                {
                    GameLogger.Error("PlayerInteractionController", "Player requires an InteractButtonScene.");
                    return;
                }

                button = _buttonScene.Instantiate<Button>();
                if (button == null)
                {
                    GameLogger.Error("PlayerInteractionController",
                        "Player could not instantiate its InteractButtonScene as a Button.");
                    return;
                }

                Button createdButton = button;
                button.Pressed += () => OnButtonPressed(createdButton);
                _buttons[i] = button;
                _buttonContainer.AddChild(button);
            }

            button.Text = $"{Tr(_nearbyInteractables[i].Label)}  [E]";
            button.SelfModulate = i == _selectedIndex
                ? new Color(1.0f, 0.82f, 0.2f)
                : Colors.White;
            button.Show();
        }

        for (int i = _buttons.Count - 1; i >= _nearbyInteractables.Count; i--)
        {
            Button button = _buttons[i];
            _buttons.RemoveAt(i);
            FreeButton(button);
        }

        _buttonContainer.Visible = _nearbyInteractables.Count > 0;
    }

    private void OnButtonPressed(Button button)
    {
        int index = _buttons.IndexOf(button);
        if (index < 0)
            return;

        if (index != _selectedIndex)
        {
            _selectedIndex = index;
            RefreshButtons();
            return;
        }

        Interact();
    }

    private void FreeButton(Button button)
    {
        if (!GodotObject.IsInstanceValid(button))
            return;

        _buttonContainer?.RemoveChild(button);
        button.QueueFree();
    }
}
