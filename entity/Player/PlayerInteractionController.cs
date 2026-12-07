using System.Collections.Generic;
using Godot;

public partial class PlayerInteractionController : Node
{
    private Player _player;
    private VBoxContainer _buttonContainer;
    private PackedScene _buttonScene;
    private readonly List<interact_obj> _nearbyInteractables = new();
    private readonly List<Button> _buttons = new();
    private int _selectedIndex;
    private interact_obj _currentInteractable;

    public bool CanCycle => _nearbyInteractables.Count > 1;

    public void Configure(Player player, VBoxContainer buttonContainer, PackedScene buttonScene)
    {
        _player = player;
        _buttonContainer = buttonContainer;
        _buttonScene = buttonScene;
    }

    public void Show(interact_obj interactable)
    {
        if (_player?.playerInputComponent?.HasInputAuthority != true ||
            !GodotObject.IsInstanceValid(interactable) ||
            _nearbyInteractables.Contains(interactable))
            return;

        _nearbyInteractables.Add(interactable);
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
            _currentInteractable = null;
            _selectedIndex = 0;
            _buttons.Clear();
            RefreshButtons();
            return;
        }

        int index = _nearbyInteractables.IndexOf(source);
        if (index < 0)
            return;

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
        _currentInteractable = _nearbyInteractables[_selectedIndex];
        RefreshButtons();
    }

    public void Interact()
    {
        if (_player.States.Current != PlayerStateMachine.State.Locomotion ||
            _player.IsBuildPlacementActive ||
            !GodotObject.IsInstanceValid(_currentInteractable))
            return;

        if (_currentInteractable.disable_input_on_interact &&
            _currentInteractable is not Chest &&
            !_player.BeginInteraction(_currentInteractable))
            return;

        _currentInteractable.interact(_player);
    }

    public override void _ExitTree()
    {
        foreach (Button button in _buttons)
            FreeButton(button);
        _buttons.Clear();
        _nearbyInteractables.Clear();
        _currentInteractable = null;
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

            interact_obj interactable = _nearbyInteractables[i];
            button.Text = $"{interactable.interaction_name}  [E]";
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

        _currentInteractable = _nearbyInteractables.Count > 0
            ? _nearbyInteractables[_selectedIndex]
            : null;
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
            _currentInteractable = _nearbyInteractables[index];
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
