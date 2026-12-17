using Godot;
using System;

public partial class CraftDetails : PanelContainer
{
    private ItemUI _selected;
    private VBoxContainer _info;
    private Node3D _pivot;
    private HSlider _amount;
    private Button _create;
    private ProgressBar _progress;

    public override void _Ready()
    {
        _info = GetNode<VBoxContainer>("Info");
        _pivot = _info.GetNode<Node3D>("Preview/View/Pivot");
        _amount = _info.GetNode<HSlider>("Amount");
        _create = _info.GetNode<Button>("Create");
        _progress = _info.GetNode<ProgressBar>("Progress");
        _amount.ValueChanged += _ => UpdateOrder();
        _create.Pressed += Create;
    }

    internal void ClearSelection()
    {
        _selected = null;
        _info.Hide();
        GetNode<Label>("Empty").Show();
    }

    internal void SelectRecipe(ItemUI cell)
    {
        if (_selected == cell) return;
        _selected?.SetSelected(false);
        _selected = cell;
        cell.SetSelected(true);
        GetNode<Label>("Empty").Hide();
        _info.Show();
        var item = cell.Recipe.Result;
        var title = _info.GetNode<Label>("Title");
        title.Text = item.DisplayName;
        title.Modulate = item.LightColor;
        _info.GetNode<Label>("Stats").Text =
            $"{ItemUI.RarityName(item.Rarity)}  •  Вес: {item.Weight:0.##}" +
            (item is Weapon weapon ? $"  •  Урон: {weapon.Damage:0.#}" : "") +
            (string.IsNullOrWhiteSpace(item.Description) ? "" : "\n" + item.Description);
        foreach (Node child in _pivot.GetChildren())
        {
            _pivot.RemoveChild(child);
            child.QueueFree();
        }
        _pivot.Rotation = Vector3.Zero;
        if (item.Model != null) _pivot.AddChild(item.Model.Instantiate<Node3D>());
        _info.GetNode<Camera3D>("Preview/View/Camera").LookAt(new Vector3(0, 0.16f, 0));
        _amount.SetValueNoSignal(1);
        RefreshSelection();
    }

    internal void RefreshSelection()
    {
        if (_selected == null) return;
        bool busy = _selected.Station is Furnace { Occupied: true };
        _amount.Visible = !busy;
        _progress.Visible = busy;
        _info.GetNode<RichTextLabel>("Costs").Visible = !busy;
        if (busy)
        {
            RefreshFurnace((Furnace)_selected.Station);
            return;
        }
        int max = _selected.MaxCrafts;
        _amount.MaxValue = Math.Max(1, max);
        _amount.Editable = max > 1;
        if (max > 0 && Status() != InventoryService.CraftStatus.Ready)
            _amount.SetValueNoSignal(max);
        UpdateOrder();
    }

    private InventoryService.CraftStatus Status() => InventoryService.CheckCraft(
        _selected.Player.Inventory, _selected.Recipe, _selected.Costs, (int)_amount.Value);

    private void UpdateOrder()
    {
        if (_selected == null) return;
        int count = (int)_amount.Value;
        var costs = _info.GetNode<RichTextLabel>("Costs");
        costs.Clear();
        foreach (var cost in _selected.Costs)
        {
            int needed = cost.Total(count);
            if (costs.GetParsedText().Length > 0) costs.Newline();
            costs.PushColor(needed > cost.Owned ? new Color("ff9985") : new Color("96e0c3"));
            string fuel = cost.Seconds > 0 ? $"  (запас: {cost.Credit} с)" : "";
            costs.AddText($"{cost.Item.DisplayName}    {needed} / {cost.Owned}{fuel}");
            costs.Pop();
        }
        _info.GetNode<Label>("Quantity").Text =
            $"Количество: {count}  •  Макс.: {_selected.MaxCrafts}  •  Итого: {count * _selected.Recipe.ResultCount} шт.";
        var reason = _info.GetNode<Label>("Reason");
        reason.Text = Status() switch
        {
            InventoryService.CraftStatus.Missing => "Не хватает материалов",
            InventoryService.CraftStatus.Full => "Нет места в рюкзаке",
            _ => ""
        };
        reason.Visible = reason.Text.Length > 0;
        _create.Disabled = reason.Visible;
        _create.Text = _selected.Station is Furnace
            ? $"Переплавить • {count * _selected.Recipe.SmeltingTime} с" : "Создать";
    }

    private void RefreshFurnace(Furnace furnace)
    {
        var state = furnace.State;
        int perBatch = _selected.Recipe.ResultCount;
        int output = furnace.Available * perBatch;
        bool ready = output > 0;
        _progress.Value = 1 - state.Remaining / state.Duration;
        _info.GetNode<Label>("Quantity").Text =
            $"Выплавлено: {furnace.Completed * perBatch} из {state.Count * perBatch}  •  Топливо: {state.Fuel} с";
        var reason = _info.GetNode<Label>("Reason");
        reason.Visible = ready && !_selected.Player.Inventory.CanAdd(_selected.Recipe.Result, output);
        reason.Text = "Нет места в рюкзаке";
        _create.Text = ready ? $"Забрать × {output}" : $"Осталось: {Math.Ceiling(state.Remaining)} с";
        _create.Disabled = !ready || reason.Visible;
    }

    private void Create()
    {
        if (_selected == null || _create.Disabled) return;
        var station = _selected.Station;
        if (station != null && (!IsInstanceValid(station) || !station.IsInsideTree())) return;
        string action = _progress.Visible ? "collect_smelt" : "craft";
        InventoryService.Instance?.Send(action, _selected.Player, _selected.Recipe.ResourcePath,
            (int)_amount.Value, station?.GetPath().ToString() ?? "");
    }

    public override void _Process(double delta)
    {
        if (!_info.IsVisibleInTree()) return;
        _pivot.RotateY((float)delta * 0.65f);
        if (_progress.Visible && _selected?.Station is Furnace { Occupied: true } furnace)
            RefreshFurnace(furnace);
    }
}
