using Godot;
using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

public partial class NetworkGameMenu : Control
{
    public event Action BackPressed;
    public event Action<string> ServerSelected;

    private VBoxContainer _servers;
    private Label _status;
    private Button _refreshButton;
    private int _scanGeneration;

    public override void _Ready()
    {
        _servers = GetNode<VBoxContainer>("Center/Content/ServerList/Servers");
        _status = GetNode<Label>("Center/Content/Status");
        _refreshButton = GetNode<Button>("Center/Content/Actions/RefreshButton");
        GetNode<Button>("Center/Content/Actions/BackButton").Pressed += () => BackPressed?.Invoke();
        GetNode<Button>("Center/Content/Actions/LocalhostButton").Pressed +=
            () => ServerSelected?.Invoke("127.0.0.1");
        _refreshButton.Pressed += RefreshServers;
        RefreshServers();
    }

    private async void RefreshServers()
    {
        int generation = ++_scanGeneration;
        _refreshButton.Disabled = true;
        _status.Text = "Поиск серверов в локальной сети...";
        ClearServerRows();

        try
        {
            LanServerInfo[] servers = await LanServerDiscovery.ScanAsync();
            if (!GodotObject.IsInstanceValid(this) || generation != _scanGeneration)
                return;

            bool hasLocalServer = Array.Exists(servers, server =>
                IPAddress.TryParse(server.Address, out var address) && IPAddress.IsLoopback(address));

            foreach (LanServerInfo server in servers)
                AddServerRow(server);

            if (!hasLocalServer)
            {
                AddServerRow(new LanServerInfo
                {
                    Id = "localhost",
                    Address = "127.0.0.1",
                    HostName = "localhost",
                    WorldName = "Данные будут показаны после подключения",
                    PlayerCount = -1,
                    MaxPlayers = -1,
                    PingMilliseconds = -1,
                    IsDirectLocalEntry = true
                });
            }

            _status.Text = servers.Length == 0
                ? "Серверы в локальной сети не найдены. Для подключения к игре на этом компьютере выберите localhost."
                : $"Найдено серверов: {servers.Length}";
        }
        catch (SocketException exception)
        {
            if (GodotObject.IsInstanceValid(this) && generation == _scanGeneration)
                _status.Text = $"Не удалось выполнить поиск: {exception.Message}";
            GameLogger.Error("NetworkGameMenu", $"LAN server scan failed: {exception.Message}");
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this) && generation == _scanGeneration)
                _refreshButton.Disabled = false;
        }
    }

    private void AddServerRow(LanServerInfo server)
    {
        var row = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 124),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var content = new HBoxContainer();
        content.AddThemeConstantOverride("separation", 16);
        row.AddChild(content);

        var icon = new TextureRect
        {
            CustomMinimumSize = new Vector2(100, 100),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        content.AddChild(icon);

        var details = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        content.AddChild(details);
        details.AddChild(new Label
        {
            Text = server.IsDirectLocalEntry ? "Хост: localhost (этот компьютер)" : $"Хост: {server.HostName}"
        });
        details.AddChild(new Label
        {
            Text = server.IsDirectLocalEntry ? "Мир: данные недоступны через поиск" : $"Мир: {server.WorldName}"
        });
        details.AddChild(new Label
        {
            Text = server.IsDirectLocalEntry
                ? "Игроки: будут показаны при подключении"
                : $"Игроки: {server.PlayerCount}/{server.MaxPlayers}"
        });
        details.AddChild(new Label
        {
            Text = server.IsDirectLocalEntry ? "Пинг: —" : $"Пинг: {server.PingMilliseconds} мс"
        });

        var joinButton = new Button
        {
            Text = server.IsDirectLocalEntry ? "Подключиться" : "Присоединиться",
            CustomMinimumSize = new Vector2(170, 48),
            Disabled = server.PlayerCount >= server.MaxPlayers
        };
        joinButton.Pressed += () => ServerSelected?.Invoke(server.Address);
        content.AddChild(joinButton);
        _servers.AddChild(row);

        if (!server.IsDirectLocalEntry)
            _ = LoadServerIconAsync(server, icon);
    }

    private async Task LoadServerIconAsync(LanServerInfo server, TextureRect target)
    {
        try
        {
            byte[] data = await LanServerDiscovery.LoadIconAsync(server);
            if (data.Length == 0 || !GodotObject.IsInstanceValid(target))
                return;

            Image image = new();
            Error error = image.LoadJpgFromBuffer(data);
            if (error != Error.Ok)
            {
                GameLogger.Warning("NetworkGameMenu", $"Could not decode icon for server '{server.Id}': {error}.");
                return;
            }

            target.Texture = ImageTexture.CreateFromImage(image);
        }
        catch (SocketException exception)
        {
            GameLogger.Warning("NetworkGameMenu", $"Could not load icon for server '{server.Id}': {exception.Message}");
        }
    }

    private void ClearServerRows()
    {
        foreach (Node child in _servers.GetChildren())
        {
            _servers.RemoveChild(child);
            child.QueueFree();
        }
    }
}
