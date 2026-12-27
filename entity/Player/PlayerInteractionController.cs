using System.Collections.Generic;
using Godot;

public partial class PlayerInteractionController : Node
{
    private Player _player;
    private VBoxContainer _buttonContainer;
    private PackedScene _buttonScene;
    private readonly record struct Target(Node Source, int Attempt = -1)
    {
        public string Label => Source is PickupHarvestBatch batch
            ? batch.Drop.DisplayName : ((interact_obj)Source).interaction_name;
    }

    private readonly List<Target> _nearbyInteractables = new();
    private readonly HashSet<(PickupHarvestBatch Batch, int Attempt)> _pickups = new();
    private double _pickupCheck;
    private readonly List<Button> _buttons = new();
    private int _selectedIndex;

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
        _pickupCheck -= delta;
        if (_pickupCheck > 0) return;
        _pickupCheck = 0.12;
        _pickups.Clear();
        if (!_player.AwaitingRespawn && GetTree().CurrentScene is NetworkManager world)
            world.Harvest.FindPickups(_player.GlobalPosition, _pickups);
        for (int i = _nearbyInteractables.Count - 1; i >= 0; i--)
        {
            var target = _nearbyInteractables[i];
            if (target.Source is PickupHarvestBatch batch && !_pickups.Remove((batch, target.Attempt)))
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
