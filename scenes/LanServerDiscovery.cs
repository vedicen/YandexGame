using Godot;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public sealed class LanServerInfo
{
    public string Id { get; init; } = "";
    public string Address { get; init; } = "";
    public string HostName { get; init; } = "";
    public string WorldName { get; init; } = "";
    public int PlayerCount { get; init; }
    public int MaxPlayers { get; init; }
    public int PingMilliseconds { get; init; }
    public bool IsDirectLocalEntry { get; init; }
}

public static class LanServerDiscovery
{
    private const int DiscoveryPort = 7001;
    private const string DiscoveryPrefix = "VENILICT_DISCOVER|";
    private const string IconPrefix = "VENILICT_ICON|";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class Advertisement
    {
        public string Id { get; set; } = "";
        public string RequestId { get; set; } = "";
        public string HostName { get; set; } = "";
        public string WorldName { get; set; } = "";
        public int PlayerCount { get; set; }
        public int MaxPlayers { get; set; }
    }

    public static async Task<LanServerInfo[]> ScanAsync()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        udp.EnableBroadcast = true;
        var servers = new ConcurrentDictionary<string, LanServerInfo>();
        var requestTimes = new ConcurrentDictionary<string, long>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Task receiver = ReceiveResponsesAsync(udp, servers, requestTimes, timeout.Token);

        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string requestId = Guid.NewGuid().ToString("N");
                requestTimes[requestId] = Stopwatch.GetTimestamp();
                byte[] request = Encoding.UTF8.GetBytes(DiscoveryPrefix + requestId);
                await udp.SendAsync(request, request.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
                await udp.SendAsync(request, request.Length, new IPEndPoint(IPAddress.Loopback, DiscoveryPort));
                await Task.Delay(400, timeout.Token);
            }
            await Task.Delay(1200, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
        }
        finally
        {
            timeout.Cancel();
            await receiver;
        }

        return servers.Values.OrderBy(server => server.WorldName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static async Task ReceiveResponsesAsync(
        UdpClient udp,
        ConcurrentDictionary<string, LanServerInfo> servers,
        ConcurrentDictionary<string, long> requestTimes,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Advertisement advertisement;
            try
            {
                advertisement = JsonSerializer.Deserialize<Advertisement>(result.Buffer, JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (advertisement == null || string.IsNullOrWhiteSpace(advertisement.Id) ||
                !requestTimes.TryGetValue(advertisement.RequestId, out long sentAt))
                continue;

            int ping = (int)Math.Round(Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
            var info = new LanServerInfo
            {
                Id = advertisement.Id,
                Address = result.RemoteEndPoint.Address.ToString(),
                HostName = advertisement.HostName,
                WorldName = advertisement.WorldName,
                PlayerCount = advertisement.PlayerCount,
                MaxPlayers = advertisement.MaxPlayers,
                PingMilliseconds = ping
            };

            // Prefer the loopback address when the host advertises on several
            // local interfaces (e.g. VPN adapters), so the same PC always
            // connects through 127.0.0.1 and no duplicate entry is needed.
            if (servers.TryGetValue(info.Id, out LanServerInfo existing) &&
                IsLoopbackAddress(existing.Address) &&
                !IsLoopbackAddress(info.Address))
                continue;

            servers[info.Id] = info;
        }
    }

    private static bool IsLoopbackAddress(string address)
    {
        return IPAddress.TryParse(address, out IPAddress parsed) && IPAddress.IsLoopback(parsed);
    }

    public static async Task<byte[]> LoadIconAsync(LanServerInfo server)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        byte[] request = Encoding.UTF8.GetBytes(IconPrefix + server.Id);
        await udp.SendAsync(
            request,
            request.Length,
            new IPEndPoint(IPAddress.Parse(server.Address), DiscoveryPort));

        try
        {
            UdpReceiveResult response = await udp.ReceiveAsync(timeout.Token);
            return response.Buffer;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return Array.Empty<byte>();
        }
    }

    public static byte[] EncodeWorldIcon(Image source)
    {
        if (source == null || source.IsEmpty())
            return Array.Empty<byte>();

        Image thumbnail = (Image)source.Duplicate();
        thumbnail.Resize(100, 100, Image.Interpolation.Lanczos);
        return thumbnail.SaveJpgToBuffer(0.75f);
    }

    public sealed class HostResponder : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly string _serverId = Guid.NewGuid().ToString("N");
        private Advertisement _advertisement = new();
        private byte[] _icon = Array.Empty<byte>();
        private bool _disposed;

        internal HostResponder()
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _ = ListenAsync();
        }

        public void Update(string hostName, string worldName, int playerCount, byte[] icon)
        {
            Volatile.Write(ref _advertisement, new Advertisement
            {
                Id = _serverId,
                HostName = hostName,
                WorldName = worldName,
                PlayerCount = playerCount,
                MaxPlayers = 32
            });
            Volatile.Write(ref _icon, icon ?? Array.Empty<byte>());
        }

        private async Task ListenAsync()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                UdpReceiveResult request;
                try
                {
                    request = await _udp.ReceiveAsync(_cancellation.Token);
                }
                catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException) when (_disposed)
                {
                    return;
                }
                catch (SocketException exception) when (!_disposed)
                {
                    GameLogger.Warning("LanServerDiscovery", $"LAN discovery listener failed: {exception.Message}");
                    continue;
                }

                string message = Encoding.UTF8.GetString(request.Buffer);
                if (message.StartsWith(DiscoveryPrefix, StringComparison.Ordinal))
                {
                    string requestId = message.Substring(DiscoveryPrefix.Length);
                    if (requestId.Length > 64)
                        continue;

                    Advertisement current = Volatile.Read(ref _advertisement);
                    byte[] response = JsonSerializer.SerializeToUtf8Bytes(new Advertisement
                    {
                        Id = current.Id,
                        RequestId = requestId,
                        HostName = current.HostName,
                        WorldName = current.WorldName,
                        PlayerCount = current.PlayerCount,
                        MaxPlayers = current.MaxPlayers
                    });
                    try
                    {
                        await _udp.SendAsync(response, response.Length, request.RemoteEndPoint);
                    }
                    catch (SocketException exception) when (!_disposed)
                    {
                        GameLogger.Warning("LanServerDiscovery", $"Could not answer LAN discovery: {exception.Message}");
                    }
                }
                else if (message == IconPrefix + _serverId)
                {
                    byte[] icon = Volatile.Read(ref _icon);
                    if (icon.Length == 0)
                        continue;

                    try
                    {
                        await _udp.SendAsync(icon, icon.Length, request.RemoteEndPoint);
                    }
                    catch (SocketException exception) when (!_disposed)
                    {
                        GameLogger.Warning("LanServerDiscovery", $"Could not send world icon: {exception.Message}");
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _cancellation.Cancel();
            _udp.Dispose();
            _cancellation.Dispose();
        }
    }

    public static HostResponder StartHost()
    {
        try
        {
            return new HostResponder();
        }
        catch (SocketException exception)
        {
            GameLogger.Error("LanServerDiscovery", $"Could not start LAN discovery: {exception.Message}");
            return null;
        }
    }
}
