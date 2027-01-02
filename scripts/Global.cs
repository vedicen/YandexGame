using Godot;

public partial class Global : Node
{
	[Export] public Shader SkeletonDissolveShader { get; set; }
	[Export] public PackedScene DeathLootChest { get; set; }
	[Export] public PackedScene DeathLootPickup { get; set; }

	public override void _Ready()
	{
		L10n.Initialize();
		AudioSettings.Load();
		// Older versions stored the preference only in settings.cfg.
		if (GraphicsSettings.StartupRenderer == GraphicsSettings.RenderingMethod.Auto &&
			GraphicsSettings.Renderer != GraphicsSettings.RenderingMethod.Auto &&
			GraphicsSettings.SaveRenderer(GraphicsSettings.Renderer) != Error.Ok)
			GD.PushWarning("Не удалось перенести настройку графического API.");
	}
}
