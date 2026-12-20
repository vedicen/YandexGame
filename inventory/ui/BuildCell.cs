using Godot;
using System.Linq;

public partial class BuildCell : Button
{
    private SubViewport _preview;
    private Label _title;
    private Label _cost;
    private Blueprint _recipe;
    private Node3D _model;
    public Blueprint Blueprint => _recipe;

    public override void _Ready()
    {
        _preview = GetNode<SubViewport>("VBox/PreviewContainer/Preview");
        _title = GetNode<Label>("VBox/Title");
        _cost = GetNode<Label>("VBox/Cost");
    }

    public void Bind(Blueprint recipe, bool available)
    {
        _recipe = recipe;
        _title.Text = Tr(recipe?.DisplayName ?? "BUILDING");
        _cost.Text = string.Join("\n", recipe?.Costs?.Where(s => s?.Item != null)
            .Select(s => $"{s.Item.LocalizedName}: {s.ItemCount}") ?? System.Array.Empty<string>());
        Disabled = !available;
        TooltipText = $"{_title.Text}\n{_cost.Text}" + (available ? "" : Tr("BUILD_MISSING"));
        Modulate = available ? Colors.White : new Color(0.76f, 0.78f, 0.82f);
        if (!available)
            _cost.AddThemeColorOverride("font_color", new Color(1f, 0.79f, 0.62f));
        else
            _cost.RemoveThemeColorOverride("font_color");
        MouseDefaultCursorShape = available ? CursorShape.PointingHand : CursorShape.Arrow;
        if (recipe?.BuildingScene == null) return;
        if (_model != null)
        {
            _preview.RemoveChild(_model);
            _model.QueueFree();
        }

        Node3D model = recipe.BuildingScene.Instantiate<Node3D>();
        model.ProcessMode = ProcessModeEnum.Disabled;
        _preview.AddChild(model);
        model.Position = Vector3.Zero;
        _model = model;
        // CSG meshes finish building after entering the tree.
        Callable.From(FramePreview).CallDeferred();
    }

    private void FramePreview()
    {
        if (!IsInsideTree() || !IsInstanceValid(_model)) return;
        Aabb? bounds = null;
        foreach (GeometryInstance3D mesh in _model.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (!mesh.IsVisibleInTree()) continue;
            Aabb box = mesh.GlobalTransform * mesh.GetAabb();
            if (box.Size.IsZeroApprox()) continue;
            bounds = bounds?.Merge(box) ?? box;
        }
        Vector3 center = bounds?.GetCenter() ?? Vector3.Up * 0.5f;
        Camera3D camera = _preview.GetNode<Camera3D>("Camera3D");
        camera.LookAtFromPosition(center + new Vector3(4, 3, 6), center);
        if (bounds is Aabb visible)
        {
            Vector3 size = (camera.GlobalTransform.AffineInverse() * visible).Size;
            camera.Size = Mathf.Max(size.Y, size.X * 86f / 158f) * 1.18f;
        }
        else
            camera.Size = 3f;
    }
}
