using Godot;

public partial class CloudGallery : Node3D
{
	private Camera3D _camera;
	private VBoxContainer _controls;
	private readonly OptionButton _styles = new();
	private readonly CheckButton _volume = new() { Text = "Объёмные облака   ·   V" };

	public override void _Ready()
	{
		Input.MouseMode = Input.MouseModeEnum.Visible;
		_camera = GetNode<Camera3D>("Camera3D");
		_controls = GetNode<VBoxContainer>("Panel/Margin/Controls");
		var weather = GetNode<EnviromentManager>("EnviromentManager");
		var title = new Label { Text = "Облака" };
		title.AddThemeFontSizeOverride("font_size", 24);
		_controls.AddChild(title);
		string[] names = { "Кучевые", "Перистые", "Барашки", "Грозовой фронт", "Вихрь" };
		_styles.AddItem("0   Авто");
		foreach (string name in names)
			_styles.AddItem($"{_styles.ItemCount}   {name}");
		void Refresh() => _styles.SetItemText(0, $"0   Авто · {names[(int)weather.AutomaticCloudForm]}");
		_styles.ItemSelected += index =>
		{
			weather.CloudStyle = index == 0 ? EnviromentManager.CloudForm.Auto : (EnviromentManager.CloudForm)(index-1);
			if (index == 0) Refresh();
		};
		_controls.AddChild(_styles);
		bool hurricane = System.Array.Exists(OS.GetCmdlineUserArgs(), arg => arg == "--hurricane");
		bool flight = System.Array.Exists(OS.GetCmdlineUserArgs(), arg => arg == "--flight");
		AddSlider("Влажность", flight ? 1f : hurricane ? 0.86f : weather.Humidity, value => { weather.PreviewHumidity(value); Refresh(); });
		AddSlider("Эфирность", hurricane ? 1f : weather.Ether, value => { weather.Ether = value; Refresh(); });
		_volume.ButtonPressed = GraphicsSettings.VolumetricClouds;
		_volume.Toggled += weather.SetVolumetricClouds;
		_controls.AddChild(_volume);
		var hours = new OptionButton();
		foreach (string time in new[] { "Утро", "День", "Закат", "Ночь" }) hours.AddItem(time);
		hours.Select(1);
		hours.ItemSelected += i => weather.Start(new[] { 680, 1200, 1710, 0 }[i], false);
		_controls.AddChild(hours);
		if (flight) AddFlightView();
		_controls.AddChild(new Label { Text = "ПКМ  Обзор     H  Скрыть панель" });
	}

	private void AddFlightView()
	{
		GetNode<EnviromentManager>("EnviromentManager").SetFogEnabled(false);
		_camera.Rotation = new Vector3(-0.15f, 0, 0);
		var height = new Label();
		var slider = new HSlider { MaxValue = 550, Step = 1 };
		_controls.AddChild(height);
		_controls.AddChild(slider);
		slider.ValueChanged += y =>
		{
			_camera.Position = Vector3.Up * (float)y;
			height.Text = $"Высота   {y:F0} м";
		};
		slider.Value = 260;
		// Distance markers: the same towers are visible above and below the deck.
		var stone = new StandardMaterial3D { AlbedoColor = new Color("536581") };
		var beacon = new StandardMaterial3D
		{
			AlbedoColor = new Color("ffac41"), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
		};
		void Box(Vector3 center, Vector3 size, Material material) =>
			AddChild(new MeshInstance3D { Position = center, Mesh = new BoxMesh { Size = size, Material = material } });
		Box(Vector3.Down, new Vector3(3000, 2, 3000), stone);
		foreach (int distance in new[] { 8, 24, 64, 160, 360 })
		{
			float x = distance * (0.30f * Mathf.Log(distance / 64f));
			float width = 0.13f * distance;
			Box(new Vector3(x, 210, -distance), new Vector3(width, 420, width), stone);
			for (int y = 20; y <= 420; y += 20)
				Box(new Vector3(x, y, -distance), new Vector3(width + 0.1f, 1, width + 0.1f), beacon);
		}
	}

	private void AddSlider(string title, float initial, System.Action<float> change)
	{
		var label = new Label();
		var slider = new HSlider { MaxValue = 1, Step = 0.01 };
		_controls.AddChild(label);
		_controls.AddChild(slider);
		slider.ValueChanged += value =>
		{
			label.Text = $"{title}   {value:F2}";
			change((float)value);
		};
		slider.Value = initial;
	}

	public override void _UnhandledInput(InputEvent input)
	{
		if (input is InputEventMouseMotion motion && motion.ButtonMask.HasFlag(MouseButtonMask.Right))
		{
			var angles = _camera.Rotation;
			angles.X = Mathf.Clamp(angles.X - motion.Relative.Y * 0.005f, -1.56f, 1.56f);
			angles.Y -= motion.Relative.X * 0.005f;
			_camera.Rotation = angles;
		}
		if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
		int index = (int)key.PhysicalKeycode - (int)Key.Key0;
		if (index is >= 0 and <= 5)
		{
			_styles.Select(index);
			_styles.EmitSignal(OptionButton.SignalName.ItemSelected, index);
		}
		if (key.PhysicalKeycode == Key.V) _volume.ButtonPressed = !_volume.ButtonPressed;
		if (key.PhysicalKeycode == Key.H) GetNode<Control>("Panel").Visible ^= true;
	}
}
