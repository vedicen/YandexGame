using Godot;

internal static class BreakParticles
{
	internal static void Emit(Node3D parent, Vector3 position, Texture2D texture)
	{
		var chips = new CpuParticles3D
		{
			Position = position, OneShot = true, Amount = 12, Lifetime = 0.5,
			Direction = Vector3.Up, Spread = 85, InitialVelocityMin = 2, InitialVelocityMax = 4,
			Explosiveness = 1, AngularVelocityMax = 720,
			Mesh = new BoxMesh { Size = new Vector3(0.035f, 0.09f, 0.025f),
				Material = new StandardMaterial3D { AlbedoTexture = texture } }
		};
		parent.AddChild(chips);
		chips.Finished += chips.QueueFree;
		chips.Restart();
	}
}
