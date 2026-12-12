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
    private LineEdit _addressInput;
    private Label _directConnectStatus;
    private int _scanGeneration;

    [Export] public PackedScene ServerListItemScene { get; set; }

    public override void _Ready()
    {
        _servers = GetNode<VBoxContainer>("Center/Content/ServerList/Servers");
        _status = GetNode<Label>("Center/Content/Status");
        _refreshButton = GetNode<Button>("Center/Content/Actions/RefreshButton");
        _addressInput = GetNode<LineEdit>("Center/Content/DirectConnect/AddressInput");
        _directConnectStatus = GetNode<Label>("Center/Content/DirectConnectStatus");
        GetNode<Button>("Center/Content/Actions/BackButton").Pressed += () => BackPressed?.Invoke();
        GetNode<Button>("Center/Content/Actions/LocalhostButton").Pressed +=
            () => ServerSelected?.Invoke("127.0.0.1");
        GetNode<Button>("Center/Content/DirectConnect/ConnectButton").Pressed += ConnectDirectly;
        _addressInput.TextSubmitted += _ => ConnectDirectly();
        _refreshButton.Pressed += RefreshServers;
        RefreshServers();
    }

    private void ConnectDirectly()
    {
        string address = _addressInput.Text.Trim();
        if (!TryValidateAddress(address, out string error))
        {
            _directConnectStatus.Text = error;
            return;
        }

        _directConnectStatus.Text = $"Подключение к {address}…";
        ServerSelected?.Invoke(address);
    }

    private static bool TryValidateAddress(string address, out string error)
    {
        error = "Укажите адрес в формате IP:порт, например 192.168.1.10:7000.";
        string host;
        string portText;
        if (address.StartsWith("[", StringComparison.Ordinal))
        {
            int closingBracket = address.IndexOf(']');
            if (closingBracket <= 1 || closingBracket + 2 >= address.Length || address[closingBracket + 1] != ':')
                return false;
            host = address[1..closingBracket];
            portText = address[(closingBracket + 2)..];
            if (!IPAddress.TryParse(host, out IPAddress parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
            {
                error = "IPv6-адрес нужно указывать в квадратных скобках, например [::1]:7000.";
                return false;
            }
        }
        else
        {
            int separator = address.LastIndexOf(':');
            if (separator <= 0 || separator == address.Length - 1 || address.IndexOf(':') != separator)
                return false;
            host = address[..separator].Trim();
            portText = address[(separator + 1)..].Trim();
        }

        if (string.IsNullOrWhiteSpace(host) || !int.TryParse(portText, out int port) || port is < 1 or > 65535)
        {
            error = "Проверьте адрес и порт (порт должен быть от 1 до 65535).";
            return false;
        }

        error = "";
        return true;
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
