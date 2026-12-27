using Godot;

public partial class AnimatedEntity : Entity
{
	private const float SafeFallSpeed = 8f;

	protected override void MoveEntity()
	{
		float fallSpeed = -Velocity.Y;
		bool airborne = !IsOnFloor();
		base.MoveEntity();
		if (!airborne || fallSpeed <= SafeFallSpeed || !IsOnFloor() || !IsMultiplayerAuthority())
			return;

		if (Multiplayer.IsServer())
			ApplyFallDamage(fallSpeed);
		else if (this is Player)
			RpcId(1, nameof(ReportLanding), fallSpeed);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReportLanding(float fallSpeed)
	{
		if (Multiplayer.IsServer() && this is Player && Multiplayer.GetRemoteSenderId() == GetMultiplayerAuthority())
			ApplyFallDamage(fallSpeed);
	}

	internal void ApplyFallDamage(float fallSpeed)
	{
		if (fallSpeed <= SafeFallSpeed || !float.IsFinite(fallSpeed) || Attributes == null || !Multiplayer.IsServer())
			return;

		float excess = fallSpeed - SafeFallSpeed;
		Health.TakeDirectDamage(Attributes.FallDamageMultiplier * excess * excess);
	}

	[Export] public float DeathDissolveDuration { get; set; } = 1.5f;
	[Export(PropertyHint.Range, "0,5,0.1")] public float DeathSinkDepth { get; set; } = 2f;
	[ExportGroup("Hitboxes")]
	[Export(PropertyHint.Range, "0.01,1.0,0.01")]
	public float HeadHitboxRadius { get; set; } = 0.208f;
	[Export(PropertyHint.Range, "0.01,1.0,0.01")]
	public float FootHitboxRadius { get; set; } = 0.13f;
	[Export(PropertyHint.Range, "0.01,1.0,0.01")]
	public float DefaultHitboxRadius { get; set; } = 0.169f;
	private Skeleton3D _skeleton;
	private bool _deathDissolveStarted;
	private readonly System.Collections.Generic.List<(MeshInstance3D Mesh, int Surface, Material Original, ShaderMaterial Fade)> _dissolveMaterials = new();
	private Tween _dissolveTween;
	private float _modelRestY;
	private float _dissolveAmount;

	private Shader GetDissolveShader() => GetNodeOrNull<Global>("/root/Global")?.SkeletonDissolveShader;

	protected void PlayAppearanceDissolve()
	{
		if (_modelRoot == null) return;
		if (_deathDissolveStarted)
		{
			_modelRoot.Position = _modelRoot.Position with { Y = _modelRestY };
			_modelRoot.Show();
			_deathDissolveStarted = false;
		}
		StartDissolve(1f, 0f, 1.5f);
		_dissolveTween.TweenCallback(Callable.From(RestoreMaterials));
	}

	protected void PlayDeathDissolve()
	{
		_deathDissolveStarted = true;
		float duration = Mathf.Max(0.05f, DeathDissolveDuration);
		StartDissolve(_dissolveAmount, 1f, duration);
		if (_modelRoot != null)
		{
			_modelRestY = _modelRoot.Position.Y;
			_dissolveTween.Parallel().TweenProperty(_modelRoot, "position:y", _modelRestY - DeathSinkDepth, duration)
				.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
		}
		_dissolveTween.TweenCallback(Callable.From(() =>
		{
			_modelRoot?.Hide();
			RestoreMaterials();
		}));
	}

	private void StartDissolve(float from, float to, float duration)
	{
		_dissolveTween?.Kill();
		RestoreMaterials();
		if (_modelRoot != null && GetDissolveShader() is Shader shader)
			PrepareDissolveMaterials(_modelRoot, shader);
		SetDissolve(from);
		_dissolveTween = CreateTween();
		_dissolveTween.TweenMethod(Callable.From<float>(SetDissolve), from, to, duration);
	}

	private void PrepareDissolveMaterials(Node node, Shader shader)
	{
		if (node is MeshInstance3D mesh && mesh.Mesh != null)
		{
			for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
			{
				Material original = mesh.GetSurfaceOverrideMaterial(surface);
				ShaderMaterial fade = CreateDissolveMaterial(shader, mesh.GetActiveMaterial(surface));
				_dissolveMaterials.Add((mesh, surface, original, fade));
				mesh.SetSurfaceOverrideMaterial(surface, fade);
			}
		}
		foreach (Node child in node.GetChildren())
			PrepareDissolveMaterials(child, shader);
	}

	private void SetDissolve(float value)
	{
		_dissolveAmount = value;
		foreach (var entry in _dissolveMaterials)
			if (GodotObject.IsInstanceValid(entry.Fade))
				entry.Fade.SetShaderParameter("dissolve_amount", value);
	}

	private void RestoreMaterials()
	{
		foreach (var entry in _dissolveMaterials)
			if (GodotObject.IsInstanceValid(entry.Mesh) && entry.Mesh.GetSurfaceOverrideMaterial(entry.Surface) == entry.Fade)
				entry.Mesh.SetSurfaceOverrideMaterial(entry.Surface, entry.Original);
		_dissolveMaterials.Clear();
		_dissolveTween = null;
	}

	protected void PlayDeathAnimation()
	{
		EndMeleeSwing();
		_replicatedAttack = "";
		_attackWasActive = false;
		if (_animationPlayer?.HasAnimation(RuntimeLibraryPrefix + "Death") != true) return;
		_animationTree.Active = false;
		_animationPlayer.Play(RuntimeLibraryPrefix + "Death", 0.1);
	}

	protected void ResumeAnimation()
	{
		if (_animationTree == null) return;
		_animationPlayer.Stop();
		_animationTree.Active = true;
		_animationTree.Set("parameters/OneShot/request", (int)AnimationNodeOneShot.OneShotRequest.Abort);
		PlayIdle();
	}

	public override void OnDied()
	{
		if (_deathDissolveStarted)
			return;
		WorldSaveStore.MarkEntityDead(this);
		SetPhysicsProcess(false);
		SetProcess(false);
		PlayDeathAnimation();
		PlayDeathDissolve();
		// EnemySpawner removes replicas when the server despawns the mob.
		if (!IsMultiplayerAuthority() && GetTree().CurrentScene is NetworkManager world &&
			GetParent() == world.EnemiesContainer)
			return;
		_dissolveTween.TweenCallback(Callable.From(QueueFree));
	}

	private static ShaderMaterial CreateDissolveMaterial(Shader shader, Material source)
	{
		var fadeMaterial = new ShaderMaterial { Shader = shader };
		if (source is BaseMaterial3D baseMaterial)
		{
			fadeMaterial.SetShaderParameter("base_color", baseMaterial.AlbedoColor);
			fadeMaterial.SetShaderParameter("albedo_texture", baseMaterial.AlbedoTexture);
			fadeMaterial.SetShaderParameter("roughness", baseMaterial.Roughness);
			fadeMaterial.SetShaderParameter("metallic", baseMaterial.Metallic);
			fadeMaterial.SetShaderParameter("normal_texture", baseMaterial.NormalTexture);
			fadeMaterial.SetShaderParameter("normal_scale", baseMaterial.NormalScale);
			fadeMaterial.SetShaderParameter("ao_texture", baseMaterial.AOTexture);
			fadeMaterial.SetShaderParameter("emission_texture", baseMaterial.EmissionTexture);
			fadeMaterial.SetShaderParameter("emission_color", baseMaterial.Emission);
		}
		return fadeMaterial;
	}

	private void ReplicateHealth(float currentHealth, float change, bool critical)
	{
		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.IsServer())
			Rpc(nameof(ReceiveReplicatedHealth), currentHealth, Attributes.RegenTime, change, critical);
		ShowHealthChange(change, critical);
	}

	private void SyncAttributes()
	{
		if (GetTree().CurrentScene is NetworkManager world && Multiplayer.IsServer())
			world.SyncAttributes(this);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ReceiveReplicatedHealth(float currentHealth, double regenTime, float change, bool critical)
	{
		if (Multiplayer.IsServer() || Multiplayer.GetRemoteSenderId() != 1)
		{
			GameLogger.Warning("AnimatedEntity.Health", $"[Combat] Rejected health update from peer {Multiplayer.GetRemoteSenderId()} for {GetPath()}.");
			return;
		}

		Attributes.SyncRegenPreview(regenTime);
		ShowHealthChange(change, critical);
		Health?.SetReplicatedHealth(currentHealth);
	}

	public void RequestHealthSync()
	{
		if (!Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer())
			return;

		RpcId(1, nameof(RequestReplicatedHealth));
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestReplicatedHealth()
	{
		if (!Multiplayer.IsServer() || Health == null)
			return;

		long peerId = Multiplayer.GetRemoteSenderId();
		if (peerId > 1)
			RpcId(peerId, nameof(ReceiveReplicatedHealth), Health.CurrentHealth, Attributes.RegenTime, 0f, false);
	}

	private void GenerateBoneHitboxes()
	{
		_skeleton = FindSkeleton(_modelRoot);
		if (_skeleton == null)
		{
			GameLogger.Warning("AnimatedEntity.Health", $"AnimatedEntity '{Name}' has no Skeleton3D; bone hitboxes were not created.");
			return;
		}

		for (int i = 0; i < _skeleton.GetBoneCount(); i++)
		{
			string boneName = _skeleton.GetBoneName(i).ToString();
			if (!BoneHitbox.ShouldCreateForBone(boneName))
				continue;

			var attachment = new BoneAttachment3D
			{
				Name = $"HitboxAttachment_{i}",
				BoneName = boneName
			};
			_skeleton.AddChild(attachment);
			var hitbox = new BoneHitbox
			{
				Name = $"Hitbox_{i}"
			};
			hitbox.Initialize(this, boneName, GetBoneHitboxRadius(boneName));
			attachment.AddChild(hitbox);
		}
	}

	private float GetBoneHitboxRadius(string boneName)
	{
		if (boneName.Contains("head", System.StringComparison.OrdinalIgnoreCase))
			return HeadHitboxRadius;
		if (boneName.Contains("foot", System.StringComparison.OrdinalIgnoreCase))
			return FootHitboxRadius;
		return DefaultHitboxRadius;
	}

	private static Skeleton3D FindSkeleton(Node node)
	{
		if (node is Skeleton3D skeleton)
			return skeleton;

		foreach (Node child in node.GetChildren())
		{
			Skeleton3D result = FindSkeleton(child);
			if (result != null)
				return result;
		}

		return null;
	}

}
