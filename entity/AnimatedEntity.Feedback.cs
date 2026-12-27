using Godot;
using System.Collections.Generic;

public partial class AnimatedEntity
{
	private ShaderMaterial _hitFlash;
	private Tween _flashTween;
	private readonly List<MeshInstance3D> _flashingMeshes = new();
	private int _numberSide = 1;

	private void ShowHealthChange(float change, bool critical)
	{
		if (change == 0 || !IsInsideTree()) return;
		bool local = this is Player player && player.playerInputComponent?.HasInputAuthority == true;
		if (change < 0)
		{
			if (local)
				GetNodeOrNull<CameraArm>("CameraPivot/SpringArm3D")?.ShakeOnDamage(-change / Health.MaxHealth);
			FlashModel();
		}

		var camera = GetViewport().GetCamera3D();
		if (camera == null || camera.GlobalPosition.DistanceSquaredTo(GlobalPosition) > 100 * 100)
			return;

		float amount = Mathf.Abs(change);
		var label = new Label3D
		{
			Name = "CombatNumber",
			Text = (change > 0 ? "+" : "") + (amount < 1 ? amount.ToString("0.##") : Mathf.RoundToInt(amount).ToString()),
			Modulate = change > 0 ? new Color("52ff82") : new Color("ff4242"),
			OutlineModulate = Colors.Black,
			OutlineSize = 5,
			FontSize = critical ? 54 : 36,
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			FixedSize = true,
			PixelSize = 0.0016f,
			TopLevel = true
		};
		// Keep the number in world space even if the victim moves or despawns.
		(GetTree().CurrentScene ?? GetParent()).AddChild(label);
		var side = camera.GlobalBasis.X * _numberSide;
		_numberSide *= -1;
		label.GlobalPosition = GlobalPosition + Vector3.Up * (local ? 0.55f : 1.05f)
			+ side * (local ? 0.62f : 0.22f);
		var tween = label.CreateTween();
		tween.TweenProperty(label, "global_position", label.GlobalPosition + Vector3.Up * 0.75f + side * 0.24f, 0.85)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
		tween.Parallel().TweenProperty(label, "modulate:a", 0f, 0.35).SetDelay(0.5);
		tween.Parallel().TweenProperty(label, "outline_modulate:a", 0f, 0.35).SetDelay(0.5);
		tween.TweenCallback(Callable.From(label.QueueFree));
	}

	private void FlashModel()
	{
		if (_modelRoot == null) return;
		_hitFlash ??= new ShaderMaterial { Shader = GD.Load<Shader>("res://VFX/hit_flash.gdshader") };
		_flashTween?.Kill();
		foreach (Node node in _modelRoot.FindChildren("*", "MeshInstance3D", true, false))
		{
			if (node is not MeshInstance3D mesh || mesh.MaterialOverlay != null) continue;
			mesh.MaterialOverlay = _hitFlash;
			_flashingMeshes.Add(mesh);
		}
		_hitFlash.SetShaderParameter("intensity", 1f);
		_flashTween = CreateTween();
		_flashTween.TweenProperty(_hitFlash, "shader_parameter/intensity", 0f, 0.16);
		_flashTween.TweenCallback(Callable.From(() =>
		{
			foreach (var mesh in _flashingMeshes)
				if (IsInstanceValid(mesh) && mesh.MaterialOverlay == _hitFlash)
					mesh.MaterialOverlay = null;
			_flashingMeshes.Clear();
			_flashTween = null;
		}));
	}
}
