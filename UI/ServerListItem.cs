using Godot;
using System;
using System.Net.Sockets;
using System.Threading.Tasks;

public partial class ServerListItem : PanelContainer
{
    public event Action<string> ServerSelected;

    private LanServerInfo _server;
    private TextureRect _icon;

    public void Configure(LanServerInfo server)
    {
        _server = server;
        _icon = GetNode<TextureRect>("Content/Icon");
        GetNode<Label>("Content/Details/Host").Text = server.IsDirectLocalEntry
            ? Tr("HOST_LOCAL")
            : L10n.Format("HOST_NAME", server.HostName);
        GetNode<Label>("Content/Details/World").Text = server.IsDirectLocalEntry
            ? Tr("WORLD_UNKNOWN")
            : L10n.Format("WORLD_TITLE", server.WorldName);
        GetNode<Label>("Content/Details/Players").Text = server.IsDirectLocalEntry
            ? Tr("PLAYERS_UNKNOWN")
            : L10n.Format("PLAYER_COUNT", server.PlayerCount, server.MaxPlayers);
        GetNode<Label>("Content/Details/Ping").Text = server.IsDirectLocalEntry
            ? Tr("PING_UNKNOWN")
            : L10n.Format("PING", server.PingMilliseconds);

        Button joinButton = GetNode<Button>("Content/JoinButton");
        joinButton.Text = server.IsDirectLocalEntry ? Tr("CONNECT") : Tr("JOIN");
        joinButton.Disabled = server.PlayerCount >= server.MaxPlayers;
        joinButton.Pressed += () => ServerSelected?.Invoke(server.Address);

        if (!_server.IsDirectLocalEntry)
            _ = LoadServerIconAsync(_server);
    }

    private async Task LoadServerIconAsync(LanServerInfo server)
    {
        try
        {
            byte[] data = await LanServerDiscovery.LoadIconAsync(server);
            if (data.Length == 0 || !GodotObject.IsInstanceValid(this))
                return;

            Image image = new();
            Error error = image.LoadJpgFromBuffer(data);
            if (error != Error.Ok)
            {
                GameLogger.Warning("ServerListItem", $"Could not decode icon for server '{server.Id}': {error}.");
                return;
            }

            _icon.Texture = ImageTexture.CreateFromImage(image);
        }
        catch (SocketException exception)
        {
            GameLogger.Warning("ServerListItem", $"Could not load icon for server '{server.Id}': {exception.Message}");
        }
    }
}
