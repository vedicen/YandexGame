using Godot;

// Each instance owns a contiguous range of shapes, one owner per part.
public partial class PhysicalInstanceBatch : StaticBody3D
{
	protected MultiMesh Instances { get; private set; }
	protected int Parts { get; set; }

	public override void _Ready() => Instances = GetParent<MultiMeshInstance3D>().Multimesh;

	protected int SlotForShape(long shape) =>
		shape < 0 || Parts <= 0 ? -1 : (int)(shape / Parts);

	protected void SetEnabled(int slot, Transform3D pose, bool enabled)
	{
		for (int i = 0; i < Parts; i++)
			ShapeOwnerSetDisabled(ShapeFindOwner(slot * Parts + i), !enabled);
		Instances.SetInstanceTransform(slot, enabled ? pose : new Transform3D(default, pose.Origin));
	}
}
