using Godot;
using System.Collections.Generic;
using System.Linq;

public partial class EquipmentPreview : TextureRect
{
    internal Player Player;
    internal Label Hint;
    internal event System.Action<int> GearSelected;
    private const float PickRadius = 0.30f;
    private readonly List<(int Slot, MeshInstance3D Mesh)> _pieces = new();
    private readonly List<(int Slot, BoneAttachment3D Anchor, Vector3[] Centers)> _targets = new();
    private SubViewport _view;
    private Camera3D _camera;
    private Skeleton3D _skeleton;
    private ShaderMaterial _outline;
    private int _hover = -1;
    private Vector2? _pointer;
    private bool _dirty = true;
    private bool _framePending;

    public override void _Ready()
    {
        ExpandMode = ExpandModeEnum.IgnoreSize;
        MouseFilter = MouseFilterEnum.Stop;
        Player.Equipment.Changed += MarkDirty;
        MouseExited += ClearHover;
        VisibilityChanged += () =>
        {
            if (!IsVisibleInTree()) ClearHover();
            if (_view != null) _view.ProcessMode = IsVisibleInTree() ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        };
    }

    public override void _ExitTree()
    {
        if (IsInstanceValid(Player.Equipment)) Player.Equipment.Changed -= MarkDirty;
    }

    private void MarkDirty() => _dirty = true;

    private void CreatePreview()
    {
        _view = new SubViewport
        {
            OwnWorld3D = true, TransparentBg = true, GuiDisableInput = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible
        };
        AddChild(_view);
        Texture = _view.GetTexture();
        _camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 2.25f, Current = true };
        _view.AddChild(_camera);
        _camera.LookAtFromPosition(new Vector3(0, 1.08f, 4), Vector3.Up * 0.86f);
        _view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 30, 0), LightEnergy = 1.5f });
        _view.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-18, -115, 0), LightColor = new Color("a1dfff"), LightEnergy = 1.2f
        });
        _outline = new ShaderMaterial { Shader = GD.Load<Shader>("res://inventory/ui/styles/equipment_outline.gdshader") };
        var model = Player.ModelScene.Instantiate<Node3D>();
        _view.AddChild(model);
        model.RotateY(-0.4f);
        _skeleton = model.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().FirstOrDefault();
        var animator = model.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().FirstOrDefault();
        var source = Player.GetNode<Node>("Model").FindChildren("*", "AnimationPlayer", true, false)
            .OfType<AnimationPlayer>().FirstOrDefault(a => a.HasAnimation("entity_runtime/Idle"));
        if (animator != null && source != null)
        {
            var library = new AnimationLibrary();
            library.AddAnimation("idle", source.GetAnimation("entity_runtime/Idle"));
            animator.AddAnimationLibrary("preview", library);
            animator.Play("preview/idle");
            animator.Advance(0);
        }
    }

    private void RefreshEquipment()
    {
        Highlight(-1);
        _dirty = false;
        _framePending = true;
        foreach (var target in _targets) target.Anchor.QueueFree();
        _targets.Clear();
        _pieces.Clear();
        // Copy only render geometry, never the combat scripts, hitboxes or physics bodies.
        foreach (var (index, visual) in Player.Equipment.WornVisuals())
        {
            if (visual.GetParent() is not BoneAttachment3D bone) continue;
            var anchor = new BoneAttachment3D { BoneName = bone.BoneName };
            _skeleton.AddChild(anchor);
            var inverse = bone.GlobalTransform.AffineInverse();
            Aabb? bounds = null;
            foreach (var source in visual.FindChildren("*", "MeshInstance3D", true, false).Prepend(visual).OfType<MeshInstance3D>())
            {
                // The slash trail is world-space geometry, not part of the held weapon.
                if (source is SwordTrail || source.Mesh == null || !source.Visible) continue;
                var mesh = new MeshInstance3D
                {
                    Mesh = source.Mesh, MaterialOverride = source.MaterialOverride,
                    Transform = inverse * source.GlobalTransform
                };
                for (int i = 0; i < source.Mesh.GetSurfaceCount(); i++)
                    mesh.SetSurfaceOverrideMaterial(i, source.GetSurfaceOverrideMaterial(i));
                anchor.AddChild(mesh);
                _pieces.Add((index, mesh));
                var box = mesh.Transform * mesh.GetAabb();
                bounds = bounds?.Merge(box) ?? box;
            }
            if (!bounds.HasValue)
            {
                anchor.QueueFree();
                continue;
            }
            var centers = new List<Vector3> { bounds.Value.GetCenter() };
            if (index == 0)
            {
                // The parent bone is the actual grip hand, including left-handed weapons.
                centers.Add(Vector3.Zero);
                if (visual is WeaponScene weapon &&
                    weapon.GetNodeOrNull<Node3D>(weapon.BladeBasePath) is { } start &&
                    weapon.GetNodeOrNull<Node3D>(weapon.BladeTipPath) is { } end)
                {
                    int steps = Mathf.Max(1, Mathf.CeilToInt(start.GlobalPosition.DistanceTo(end.GlobalPosition) / PickRadius));
                    for (int i = 0; i <= steps; i++)
                        centers.Add(inverse * start.GlobalPosition.Lerp(end.GlobalPosition, (float)i / steps));
                }
            }
            _targets.Add((index, anchor, centers.ToArray()));
        }
    }

    private void FrameWeapon()
    {
        // Frame the body and the held item together after the bone attachments have updated.
        float left = -0.5f, right = 0.5f, halfHeight = 1.125f;
        foreach (var piece in _pieces)
        {
            if (piece.Slot != 0) continue;
            var transform = piece.Mesh.GlobalTransform;
            foreach (var vertex in piece.Mesh.Mesh.GetFaces())
            {
                var point = transform * vertex;
                left = Mathf.Min(left, point.X - 0.09f);
                right = Mathf.Max(right, point.X + 0.09f);
                halfHeight = Mathf.Max(halfHeight, Mathf.Abs(point.Y - 0.86f) + 0.1f);
            }
        }
        float width = Mathf.Max(right - left, 2 * halfHeight * Size.X / Size.Y);
        _camera.Size = width * Size.Y / Size.X;
        float center = Mathf.Clamp(0, right - width / 2, left + width / 2);
        _camera.Position = new Vector3(center, 1.08f, 4);
        _framePending = false;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || Size.X < 2 || Size.Y < 2 || Player.ModelScene == null) return;
        if (_view == null) CreatePreview();
        var resolution = (Vector2I)(Size * 2);
        if (_view.Size != resolution)
        {
            _view.Size = resolution;
            _framePending = true;
        }
        if (_dirty && _skeleton != null) RefreshEquipment();
        else if (_framePending) FrameWeapon();
        if (_pointer is Vector2 point && !GetViewport().GuiIsDragging())
            Highlight(Pick(point));
    }

    private void ClearHover()
    {
        _pointer = null;
        Highlight(-1);
    }

    private int Pick(Vector2 point)
    {
        if (_camera == null || _dirty) return -1;
        Vector2 pixel = point * (Vector2)_view.Size / Size;
        Vector3 eye = _camera.ProjectRayOrigin(pixel);
        Vector3 direction = _camera.ProjectRayNormal(pixel);
        int slot = -1;
        float nearest = PickRadius * PickRadius;
        float nearestDepth = float.PositiveInfinity;
        foreach (var target in _targets)
        {
            var transform = target.Anchor.GlobalTransform;
            foreach (var center in target.Centers)
            {
                Vector3 offset = transform * center - eye;
                float depth = offset.Dot(direction);
                if (depth < 0) continue;
                float distance = (offset - direction * depth).LengthSquared();
                if (distance > nearest || (distance == nearest && depth >= nearestDepth)) continue;
                nearest = distance;
                nearestDepth = depth;
                slot = target.Slot;
            }
        }
        return slot;
    }

    private void Highlight(int slot)
    {
        if (_hover == slot) return;
        _hover = slot;
        foreach (var piece in _pieces)
            piece.Mesh.MaterialOverlay = piece.Slot == slot ? _outline : null;
        Hint.Text = slot < 0 ? "INV_DRESS" : "INV_UNEQUIP_HINT";
        TooltipText = slot < 0 ? "" : Player.Equipment.Slots[slot]?.Item?.LocalizedName ?? "";
        MouseDefaultCursorShape = slot < 0 ? CursorShape.Arrow : CursorShape.PointingHand;
    }

    public override void _GuiInput(InputEvent ev)
    {
        if (ev is InputEventMouseMotion motion)
        {
            _pointer = motion.Position;
            return;
        }
        if (ev is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } mouse) return;
        int index = Pick(mouse.Position);
        if (index < 0) return;
        if (mouse.ButtonIndex == MouseButton.Left)
            GearSelected?.Invoke(index);
        else
            InventoryService.Instance?.Send("quick_move", Player, Player.Equipment.GetPath(), index);
        AcceptEvent();
    }

    public override Variant _GetDragData(Vector2 position)
    {
        int index = Pick(position);
        if (index < 0 || Player.Equipment.Slots[index]?.Item is not Item item) return default;
        var label = UIDragPreview.Create(item.LocalizedName);
        if (label == null) return default;
        SetDragPreview(label);
        return new Godot.Collections.Dictionary
        {
            ["source"] = Player.Equipment.GetPath().ToString(), ["index"] = index,
            ["revision"] = InventoryService.Instance.Revision, ["is_hand_item"] = item is HandItem,
            ["armor_kind"] = item is Armor armor ? (int)armor.Kind : -1
        };
    }

    private int Destination(Variant data)
    {
        if (!ItemUI.IsStackDrag(data)) return -1;
        var drag = data.AsGodotDictionary();
        var bag = Player.Equipment;
        int index = drag["index"].AsInt32();
        if (drag["source"].AsString() != bag.GetPath().ToString() || index < bag.FirstItemSlot || index >= bag.ItemSlotEnd)
            return -1;
        return bag.Slots[index]?.Item switch
        {
            Armor armor => bag.GetArmorSlotIndex(armor.Kind),
            HandItem => 0,
            _ => -1
        };
    }

    public override bool _CanDropData(Vector2 position, Variant data) => Destination(data) >= 0;

    public override void _DropData(Vector2 position, Variant data)
    {
        int target = Destination(data);
        if (target < 0) return;
        var drag = data.AsGodotDictionary();
        var path = Player.Equipment.GetPath();
        InventoryService.Instance?.Send("move", Player, path, drag["index"].AsInt32(), path, target, drag["revision"].AsInt32());
    }
}
