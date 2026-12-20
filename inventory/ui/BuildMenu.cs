using Godot;
using System.Collections.Generic;
using System.Linq;

public partial class BuildMenu : PanelContainer
{
    [Export] public PackedScene CellScene { get; set; }
    private TabContainer _tabs;
    private HFlowContainer _all;
    private HFlowContainer _construction;
    private HFlowContainer _crafting;
    private readonly List<BuildCell> _cells = new();

    public override void _Ready()
    {
        _tabs = GetNode<TabContainer>("Margin/VBox/Tabs");
        _tabs.SetTabTitle(0, "ALL");
        _tabs.SetTabTitle(1, "CONSTRUCTION");
        _tabs.SetTabTitle(2, "PRODUCTION");
        _all = _tabs.GetNode<HFlowContainer>("Все/Grid");
        _construction = _tabs.GetNode<HFlowContainer>("Строительство/Grid");
        _crafting = _tabs.GetNode<HFlowContainer>("Создание/Grid");
        _tabs.TabChanged += ArrangeCards;
        Hide();
    }

    private void ArrangeCards(long tab)
    {
        // Share each 3D preview between the overview and its category.
        bool showAll = _tabs.GetTabControl((int)tab) == _all.GetParent();
        foreach (BuildCell cell in _cells)
        {
            var category = cell.Blueprint.Category == Blueprint.BuildCategory.Crafting ? _crafting : _construction;
            var grid = showAll ? _all : category;
            if (cell.GetParent() != grid)
                cell.Reparent(grid, false);
        }
    }

    public void Open(Player player, Hammer hammer)
    {
        foreach (BuildCell cell in _cells)
        {
            cell.GetParent().RemoveChild(cell);
            cell.QueueFree();
        }
        _cells.Clear();
        _tabs.CurrentTab = 0;
        foreach (ScrollContainer page in _tabs.GetChildren())
            page.ScrollVertical = 0;
        var recipes = hammer?.Blueprints?.Where(r => r?.BuildingScene != null)
            .Select(r => (Recipe: r, Available: r.CanAfford(player.Inventory)))
            .OrderByDescending(entry => entry.Available)
            .ThenBy(entry => Tr(entry.Recipe.DisplayName)).ToArray() ?? System.Array.Empty<(Blueprint, bool)>();
        foreach (var (recipe, available) in recipes)
        {
            if (CellScene == null)
            {
                GameLogger.Error("BuildMenu", "BuildMenu requires a BuildCell scene.");
                return;
            }
            BuildCell cell = CellScene.Instantiate<BuildCell>();
            _all.AddChild(cell);
            _cells.Add(cell);
            cell.Bind(recipe, available);
            cell.Pressed += () => player.SelectBuilding(recipe);
        }
        Show();
    }
}
