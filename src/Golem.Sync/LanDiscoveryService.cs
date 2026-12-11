using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Golem.Sync;

public sealed class LanDiscoveryService : IDisposable
{
    private readonly string _peerId;
    private readonly Func<PeerAnnouncement> _localAnnouncementFactory;
    private readonly ConcurrentDictionary<string, PeerAnnouncement> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private UdpClient? _udpClient;
    private Task? _listenTask;
    private Task? _broadcastTask;
    private bool _started;
    private bool _disposed;

    public event Action? PeersChanged;
    public string PeerId => _peerId;
    public string? LastError { get; private set; }

    public LanDiscoveryService(Func<PeerAnnouncement> localAnnouncementFactory, string? peerId = null)
    {
        _peerId = string.IsNullOrWhiteSpace(peerId) ? Guid.NewGuid().ToString("N")[..12] : peerId;
        _localAnnouncementFactory = localAnnouncementFactory;
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;

        try
        {
            var client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.EnableBroadcast = true;
            client.ExclusiveAddressUse = false;
            client.Client.Bind(new IPEndPoint(IPAddress.Any, GolemSyncDefaults.DiscoveryPort));
            client.MulticastLoopback = true;

            IPAddress multicastIp = IPAddress.Parse(GolemSyncDefaults.MulticastAddress);
            bool joinedAny = false;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        try
                        {
                            client.JoinMulticastGroup(multicastIp, uni.Address);
                            joinedAny = true;
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }

            if (!joinedAny)
            {
                try { client.JoinMulticastGroup(multicastIp); } catch { }
            }

            _udpClient = client;
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            _broadcastTask = Task.Run(() => BroadcastLoopAsync(_cts.Token));
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public IReadOnlyList<PeerAnnouncement> GetPeers()
    {
        PruneStalePeers();
        return _peers.Values
            .OrderBy(p => p.Alias, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.HostIp, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task SendImmediateAnnounceAsync(bool requestReplies = true)
    {
        UdpClient? client = _udpClient;
        if (client is null || _disposed) return;

        try
        {
            PeerAnnouncement payload = BuildLocalAnnouncement(requestReplies);
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, GolemSyncDefaults.CompactJsonOptions));
            var endpoint = new IPEndPoint(IPAddress.Parse(GolemSyncDefaults.MulticastAddress), GolemSyncDefaults.DiscoveryPort);
            await client.SendAsync(bytes, bytes.Length, endpoint).ConfigureAwait(false);

            var broadcastTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                string desc = ni.Description.ToLowerInvariant();
                if (desc.Contains("virtual", StringComparison.Ordinal) || desc.Contains("hyper-v", StringComparison.Ordinal))
                    continue;
                try
                {
                    foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null) continue;
                        byte[] ipBytes = uni.Address.GetAddressBytes();
                        byte[] maskBytes = uni.IPv4Mask.GetAddressBytes();
                        if (ipBytes.Length == 4 && maskBytes.Length == 4)
                        {
                            byte[] bcastBytes = new byte[4];
                            for (int i = 0; i < 4; i++)
                            {
                                bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                            }
                            broadcastTargets.Add(new IPAddress(bcastBytes).ToString());
                        }
                    }
                }
                catch
                {
                }
            }
            broadcastTargets.Add("255.255.255.255");

            foreach (string targetIp in broadcastTargets)
            {
                try
                {
                    var bcastEp = new IPEndPoint(IPAddress.Parse(targetIp), GolemSyncDefaults.DiscoveryPort);
                    await client.SendAsync(bytes, bytes.Length, bcastEp).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private PeerAnnouncement BuildLocalAnnouncement(bool announce)
    {
        PeerAnnouncement dto = _localAnnouncementFactory();
        dto.Protocol = GolemSyncDefaults.ProtocolId;
        dto.PeerId = _peerId;
        if (string.IsNullOrWhiteSpace(dto.HostIp))
        {
            dto.HostIp = GetPrimaryLocalIp();
        }
        dto.Platform = OperatingSystem.IsLinux() ? "linux-x64" : OperatingSystem.IsWindows() ? "win-x64" : "other";
        dto.Announce = announce;
        dto.LastSeenUtc = DateTime.UtcNow;
        return dto;
    }

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        await SendImmediateAnnounceAsync(requestReplies: true).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await SendImmediateAnnounceAsync(requestReplies: false).ConfigureAwait(false);
                if (PruneStalePeers())
                {
                    PeersChanged?.Invoke();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        UdpClient? client = _udpClient;
        if (client is null) return;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                string text = Encoding.UTF8.GetString(result.Buffer);
                PeerAnnouncement? incoming = JsonSerializer.Deserialize<PeerAnnouncement>(text, GolemSyncDefaults.CompactJsonOptions);
                if (incoming is null || !string.Equals(incoming.Protocol, GolemSyncDefaults.ProtocolId, StringComparison.Ordinal))
                {
                    continue;
                }
                if (string.Equals(incoming.PeerId, _peerId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string remoteIp = result.RemoteEndPoint.Address.MapToIPv4().ToString();
                if (!IPAddress.IsLoopback(result.RemoteEndPoint.Address) && !string.IsNullOrWhiteSpace(remoteIp))
                {
                    incoming.HostIp = remoteIp;
                }
                incoming.LastSeenUtc = DateTime.UtcNow;

                bool changed = !_peers.TryGetValue(incoming.PeerId, out PeerAnnouncement? existing)
                    || !string.Equals(existing.HostIp, incoming.HostIp, StringComparison.Ordinal)
                    || existing.HttpPort != incoming.HttpPort
                    || existing.DeveloperMode != incoming.DeveloperMode
                    || !string.Equals(existing.Alias, incoming.Alias, StringComparison.Ordinal);

                _peers[incoming.PeerId] = incoming;
                if (changed)
                {
                    PeersChanged?.Invoke();
                }

                if (incoming.Announce)
                {
                    _ = SendImmediateAnnounceAsync(requestReplies: false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    private bool PruneStalePeers()
    {
        DateTime cutoff = DateTime.UtcNow.AddSeconds(-14);
        bool removed = false;
        foreach (var kv in _peers)
        {
            if (kv.Value.LastSeenUtc < cutoff && _peers.TryRemove(kv.Key, out _))
            {
                removed = true;
            }
        }
        return removed;
    }

    public static string GetPrimaryLocalIp()
    {
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                string desc = ni.Description.ToLowerInvariant();
                if (desc.Contains("virtual", StringComparison.Ordinal) || desc.Contains("hyper-v", StringComparison.Ordinal))
                    continue;

                IPInterfaceProperties props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(uni.Address))
                    {
                        return uni.Address.ToString();
                    }
                }
            }

            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(uni.Address))
                    {
                        return uni.Address.ToString();
                    }
                }
            }
        }
        catch
        {
        }
        return "127.0.0.1";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _udpClient?.Dispose(); } catch { }
        _cts.Dispose();
    }
}
