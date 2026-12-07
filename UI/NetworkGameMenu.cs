using Godot;
using System;
using System.Net;
using System.Net.Sockets;

public partial class NetworkGameMenu : Control
{
    public event Action BackPressed;
    public event Action<string> ServerSelected;

    private VBoxContainer _servers;
    private Label _status;
    private Button _refreshButton;
    private int _scanGeneration;

    [Export] public PackedScene ServerListItemScene { get; set; }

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
        catch (Exception exception)
        {
            if (GodotObject.IsInstanceValid(this) && generation == _scanGeneration)
                _status.Text = $"Не удалось выполнить поиск: {exception.Message}";
            GameLogger.Error("NetworkGameMenu", $"LAN server scan failed: {exception}");
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this) && generation == _scanGeneration)
                _refreshButton.Disabled = false;
        }
    }

    private void AddServerRow(LanServerInfo server)
    {
        if (ServerListItemScene == null)
        {
            GameLogger.Error("NetworkGameMenu", "ServerListItemScene is not assigned.");
            return;
        }

        ServerListItem row = ServerListItemScene.Instantiate<ServerListItem>();
        row.Configure(server);
        row.ServerSelected += address => ServerSelected?.Invoke(address);
        _servers.AddChild(row);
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
