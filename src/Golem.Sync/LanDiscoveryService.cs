using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Golem.Sync;

public sealed class LanDiscoveryService : IDisposable
{
    public const string DefaultUsbGadgetIp = "169.254.77.2";
    private const int ErrorInsufficientBuffer = 122;

    private static readonly string[] VirtualSkipKeywords =
    [
        "hyper-v", "virtualbox", "vmware", "wsl", "vethernet", "loopback", "tap-", "tun", "tailscale", "zerotier"
    ];

    private static readonly string[] WiredAdapterKeywords =
    [
        "usbncm", "rndis", "usb4", "thunderbolt", "usb gadget", "g_ether", "cdc", "ncm", "ecm", "usb0", "p2p",
        "usb gbe", "usb ethernet", "asix", "realtek usb"
    ];

    private readonly string _peerId;
    private readonly Func<PeerAnnouncement> _localAnnouncementFactory;
    private readonly ConcurrentDictionary<string, PeerAnnouncement> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _joinedMulticastIps = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private UdpClient? _udpClient;
    private Task? _listenTask;
    private Task? _broadcastTask;
    private bool _started;
    private bool _disposed;

    public event Action? PeersChanged;
    public event Action<PeerAnnouncement>? PeerAnnounced;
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

            _udpClient = client;
            RefreshMulticastMemberships(client);

            try
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            }
            catch
            {
            }

            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            _broadcastTask = Task.Run(() => BroadcastLoopAsync(_cts.Token));
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        UdpClient? client = _udpClient;
        if (client is null || _disposed) return;
        RefreshMulticastMemberships(client);
        _ = SendImmediateAnnounceAsync(requestReplies: true);
    }

    private void RefreshMulticastMemberships(UdpClient client)
    {
        IPAddress multicastIp = IPAddress.Parse(GolemSyncDefaults.MulticastAddress);
        bool joinedAny = false;
        foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try
            {
                IPInterfaceProperties props = ni.GetIPProperties();
                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ipStr = uni.Address.ToString();
                    if (_joinedMulticastIps.ContainsKey(ipStr))
                    {
                        joinedAny = true;
                        continue;
                    }
                    try
                    {
                        client.JoinMulticastGroup(multicastIp, uni.Address);
                        _joinedMulticastIps[ipStr] = 0;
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
    }

    public IReadOnlyList<PeerAnnouncement> GetPeers()
    {
        PruneStalePeers();
        return _peers.Values
            .OrderByDescending(p => p.IsDirectWired)
            .ThenBy(p => p.Alias, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.HostIp, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void InjectOrRefreshPeer(PeerAnnouncement peer)
    {
        if (peer is null || string.IsNullOrWhiteSpace(peer.PeerId)) return;
        if (string.Equals(peer.PeerId, _peerId, StringComparison.OrdinalIgnoreCase)) return;

        peer.LastSeenUtc = DateTime.UtcNow;
        bool changed = !_peers.TryGetValue(peer.PeerId, out PeerAnnouncement? existing)
            || !string.Equals(existing.HostIp, peer.HostIp, StringComparison.Ordinal)
            || existing.HttpPort != peer.HttpPort
            || existing.DeveloperMode != peer.DeveloperMode
            || existing.RequiresPin != peer.RequiresPin
            || existing.AwaitingPair != peer.AwaitingPair
            || !string.Equals(existing.Transport, peer.Transport, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(existing.Alias, peer.Alias, StringComparison.Ordinal)
            || !string.Equals(existing.PrimaryPlayPeerId, peer.PrimaryPlayPeerId, StringComparison.OrdinalIgnoreCase);

        _peers[peer.PeerId] = peer;
        if (changed)
        {
            PeersChanged?.Invoke();
        }
    }

    public bool RemovePeer(string peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId)) return false;
        if (_peers.TryRemove(peerId, out _))
        {
            PeersChanged?.Invoke();
            return true;
        }
        return false;
    }

    public async Task SendImmediateAnnounceAsync(bool requestReplies = true)
    {
        UdpClient? client = _udpClient;
        if (client is null || _disposed) return;

        try
        {
            RefreshMulticastMemberships(client);

            var multicastEp = new IPEndPoint(IPAddress.Parse(GolemSyncDefaults.MulticastAddress), GolemSyncDefaults.DiscoveryPort);
            bool sentPerInterface = false;
            var broadcastTargets = new HashSet<string>(StringComparer.Ordinal);

            foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (ShouldSkipVirtualAdapter(ni)) continue;

                try
                {
                    foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(uni.Address))
                            continue;

                        bool isWired = IsDirectWiredInterface(ni, uni.Address);
                        PeerAnnouncement payload = BuildLocalAnnouncement(
                            requestReplies,
                            hostIp: uni.Address.ToString(),
                            transport: isWired ? "wired" : "lan");
                        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, GolemSyncDefaults.CompactJsonOptions));

                        if (isWired)
                        {
                            // Bind a short-lived socket to the wired interface IP so Windows/Linux does not route multicast out the work NIC.
                            try
                            {
                                using var wiredUdp = new UdpClient(new IPEndPoint(uni.Address, 0));
                                wiredUdp.EnableBroadcast = true;
                                try
                                {
                                    wiredUdp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, uni.Address.GetAddressBytes());
                                }
                                catch
                                {
                                }
                                await wiredUdp.SendAsync(bytes, bytes.Length, multicastEp).ConfigureAwait(false);
                                if (TryComputeDirectedBroadcast(uni, out string? wiredBcast) && !string.IsNullOrWhiteSpace(wiredBcast))
                                {
                                    await wiredUdp.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse(wiredBcast), GolemSyncDefaults.DiscoveryPort)).ConfigureAwait(false);
                                }
                                sentPerInterface = true;
                            }
                            catch
                            {
                            }
                        }
                        else
                        {
                            await client.SendAsync(bytes, bytes.Length, multicastEp).ConfigureAwait(false);
                            sentPerInterface = true;
                            if (TryComputeDirectedBroadcast(uni, out string? bcast) && !string.IsNullOrWhiteSpace(bcast))
                            {
                                broadcastTargets.Add(bcast);
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            PeerAnnouncement fallbackPayload = BuildLocalAnnouncement(requestReplies);
            byte[] fallbackBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fallbackPayload, GolemSyncDefaults.CompactJsonOptions));
            if (!sentPerInterface)
            {
                await client.SendAsync(fallbackBytes, fallbackBytes.Length, multicastEp).ConfigureAwait(false);
            }

            broadcastTargets.Add("255.255.255.255");
            foreach (string targetIp in broadcastTargets)
            {
                try
                {
                    var bcastEp = new IPEndPoint(IPAddress.Parse(targetIp), GolemSyncDefaults.DiscoveryPort);
                    await client.SendAsync(fallbackBytes, fallbackBytes.Length, bcastEp).ConfigureAwait(false);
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

    private PeerAnnouncement BuildLocalAnnouncement(bool announce, string? hostIp = null, string? transport = null)
    {
        PeerAnnouncement dto = _localAnnouncementFactory();
        dto.Protocol = GolemSyncDefaults.ProtocolId;
        dto.PeerId = _peerId;
        if (!string.IsNullOrWhiteSpace(hostIp))
        {
            dto.HostIp = hostIp;
        }
        else if (string.IsNullOrWhiteSpace(dto.HostIp))
        {
            dto.HostIp = GetPrimaryLocalIp();
        }
        dto.Transport = !string.IsNullOrWhiteSpace(transport)
            ? transport
            : (IsLinkLocalIpv4(dto.HostIp) ? "wired" : "lan");
        dto.Platform = OperatingSystem.IsLinux() ? "linux-x64" : OperatingSystem.IsWindows() ? "win-x64" : "other";
        dto.Announce = announce;
        dto.LastSeenUtc = DateTime.UtcNow;
        return dto;
    }

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        await SendImmediateAnnounceAsync(requestReplies: true).ConfigureAwait(false);
        try
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            await SendImmediateAnnounceAsync(requestReplies: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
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

                IPAddress remoteAddr = result.RemoteEndPoint.Address.MapToIPv4();
                string remoteIp = remoteAddr.ToString();
                if (!IPAddress.IsLoopback(remoteAddr) && !string.IsNullOrWhiteSpace(remoteIp))
                {
                    incoming.HostIp = remoteIp;
                }

                if (IsLinkLocalIpv4(remoteAddr) || IsOnDirectWiredSubnet(remoteAddr))
                {
                    incoming.Transport = "wired";
                }
                else if (string.IsNullOrWhiteSpace(incoming.Transport))
                {
                    incoming.Transport = "lan";
                }

                incoming.LastSeenUtc = DateTime.UtcNow;

                bool changed = !_peers.TryGetValue(incoming.PeerId, out PeerAnnouncement? existing)
                    || !string.Equals(existing.HostIp, incoming.HostIp, StringComparison.Ordinal)
                    || existing.HttpPort != incoming.HttpPort
                    || existing.DeveloperMode != incoming.DeveloperMode
                    || existing.RequiresPin != incoming.RequiresPin
                    || existing.AwaitingPair != incoming.AwaitingPair
                    || !string.Equals(existing.Transport, incoming.Transport, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.Alias, incoming.Alias, StringComparison.Ordinal)
                    || !string.Equals(existing.PrimaryPlayPeerId, incoming.PrimaryPlayPeerId, StringComparison.OrdinalIgnoreCase);

                _peers[incoming.PeerId] = incoming;
                if (changed)
                {
                    PeersChanged?.Invoke();
                }

                if (incoming.Announce)
                {
                    PeerAnnounced?.Invoke(incoming);
                    _ = SendUnicastReplyAsync(remoteAddr, incoming.IsDirectWired);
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

    private async Task SendUnicastReplyAsync(IPAddress remoteAddr, bool isDirectWired)
    {
        UdpClient? client = _udpClient;
        if (client is null || _disposed || IPAddress.IsLoopback(remoteAddr)) return;

        try
        {
            string remoteIp = remoteAddr.ToString();
            string localIp = GetLocalIpForPeer(remoteIp);
            PeerAnnouncement reply = BuildLocalAnnouncement(
                announce: false,
                hostIp: localIp,
                transport: isDirectWired ? "wired" : "lan");
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, GolemSyncDefaults.CompactJsonOptions));
            var targetEp = new IPEndPoint(remoteAddr, GolemSyncDefaults.DiscoveryPort);
            await client.SendAsync(bytes, bytes.Length, targetEp).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private bool PruneStalePeers()
    {
        DateTime now = DateTime.UtcNow;
        bool removed = false;
        foreach (var kv in _peers)
        {
            TimeSpan maxAge = kv.Value.IsDirectWired ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(14);
            if ((now - kv.Value.LastSeenUtc) > maxAge && _peers.TryRemove(kv.Key, out _))
            {
                removed = true;
            }
        }
        return removed;
    }

    public static bool IsLinkLocalIpv4(string? ip)
        => !string.IsNullOrWhiteSpace(ip)
            && IPAddress.TryParse(ip.Trim(), out IPAddress? addr)
            && IsLinkLocalIpv4(addr);

    public static bool IsLinkLocalIpv4(IPAddress? addr)
    {
        if (addr is null) return false;
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        if (addr.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = addr.GetAddressBytes();
        return b[0] == 169 && b[1] == 254 && !(b[2] == 0 && b[3] == 0) && !(b[2] == 255 && b[3] == 255);
    }

    public static bool IsDirectWiredInterface(NetworkInterface ni, IPAddress? ip = null)
    {
        if (ip is not null && IsLinkLocalIpv4(ip)) return true;
        string meta = $"{ni.Name} {ni.Description}".ToLowerInvariant();
        foreach (string kw in WiredAdapterKeywords)
        {
            if (meta.Contains(kw, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool ShouldSkipVirtualAdapter(NetworkInterface ni)
    {
        string meta = $"{ni.Name} {ni.Description}".ToLowerInvariant();
        if (IsDirectWiredInterface(ni)) return false;
        foreach (string kw in VirtualSkipKeywords)
        {
            if (meta.Contains(kw, StringComparison.Ordinal)) return true;
        }
        return meta.Contains("virtual", StringComparison.Ordinal);
    }

    private static bool TryComputeDirectedBroadcast(UnicastIPAddressInformation uni, out string? broadcastIp)
    {
        broadcastIp = null;
        if (uni.IPv4Mask is null) return false;
        byte[] ipBytes = uni.Address.GetAddressBytes();
        byte[] maskBytes = uni.IPv4Mask.GetAddressBytes();
        if (ipBytes.Length != 4 || maskBytes.Length != 4) return false;
        byte[] bcastBytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        }
        broadcastIp = new IPAddress(bcastBytes).ToString();
        return true;
    }

    private static bool IsSameSubnet(IPAddress localIp, IPAddress mask, IPAddress targetIp)
    {
        byte[] a = localIp.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        byte[] b = targetIp.GetAddressBytes();
        if (a.Length != 4 || m.Length != 4 || b.Length != 4) return false;
        for (int i = 0; i < 4; i++)
        {
            if ((a[i] & m[i]) != (b[i] & m[i])) return false;
        }
        return true;
    }

    public static bool IsOnDirectWiredSubnet(IPAddress? targetIp)
    {
        if (targetIp is null) return false;
        if (targetIp.IsIPv4MappedToIPv6) targetIp = targetIp.MapToIPv4();
        if (targetIp.AddressFamily != AddressFamily.InterNetwork) return false;

        foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null) continue;
                    if (!IsDirectWiredInterface(ni, uni.Address)) continue;
                    if (IsSameSubnet(uni.Address, uni.IPv4Mask, targetIp)) return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    public static string GetLocalIpForPeer(string? remoteIp)
    {
        if (!string.IsNullOrWhiteSpace(remoteIp) && IPAddress.TryParse(remoteIp.Trim(), out IPAddress? target))
        {
            if (target.IsIPv4MappedToIPv6) target = target.MapToIPv4();
            if (target.AddressFamily == AddressFamily.InterNetwork)
            {
                foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    try
                    {
                        foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null) continue;
                            if (IsSameSubnet(uni.Address, uni.IPv4Mask, target))
                            {
                                return uni.Address.ToString();
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        return GetPrimaryLocalIp();
    }

    public static List<string> GetWiredNeighborIps()
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var localSelfIps = new HashSet<string>(StringComparer.Ordinal);
        var directSubnets = new List<(IPAddress LocalIp, IPAddress Mask)>();

        foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                foreach (UnicastIPAddressInformation uni in ni.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    localSelfIps.Add(uni.Address.ToString());
                    if (uni.IPv4Mask is not null && IsDirectWiredInterface(ni, uni.Address))
                    {
                        directSubnets.Add((uni.Address, uni.IPv4Mask));
                    }
                }
            }
            catch
            {
            }
        }

        void TryAcceptCandidate(IPAddress addr)
        {
            byte[] b = addr.GetAddressBytes();
            if (b.Length != 4) return;
            if (b[0] == 127 || b[0] >= 224) return; // loopback / multicast / reserved
            if (b[3] == 0 || b[3] == 255) return; // network / broadcast
            string ipStr = addr.ToString();
            if (localSelfIps.Contains(ipStr)) return;

            bool matches = IsLinkLocalIpv4(addr) || directSubnets.Any(s => IsSameSubnet(s.LocalIp, s.Mask, addr));
            if (matches && seen.Add(ipStr))
            {
                results.Add(ipStr);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (IPAddress addr in EnumerateWindowsArpNeighbors())
            {
                TryAcceptCandidate(addr);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            foreach (IPAddress addr in EnumerateLinuxArpNeighbors())
            {
                TryAcceptCandidate(addr);
            }
        }

        if (directSubnets.Count > 0 && IPAddress.TryParse(DefaultUsbGadgetIp, out IPAddress? gadgetIp))
        {
            TryAcceptCandidate(gadgetIp);
        }

        return results;
    }

    private static IEnumerable<IPAddress> EnumerateLinuxArpNeighbors()
    {
        var list = new List<IPAddress>();
        try
        {
            const string arpPath = "/proc/net/arp";
            if (!File.Exists(arpPath)) return list;
            foreach (string line in File.ReadLines(arpPath).Skip(1))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                if (string.Equals(parts[2], "0x0", StringComparison.OrdinalIgnoreCase)) continue;
                if (IPAddress.TryParse(parts[0], out IPAddress? addr))
                {
                    list.Add(addr);
                }
            }
        }
        catch
        {
        }
        return list;
    }

    private static IEnumerable<IPAddress> EnumerateWindowsArpNeighbors()
    {
        var list = new List<IPAddress>();
        int size = 0;
        int rc = GetIpNetTable(IntPtr.Zero, ref size, order: false);
        if (rc != ErrorInsufficientBuffer || size <= 0) return list;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            rc = GetIpNetTable(buffer, ref size, order: false);
            if (rc != 0) return list;

            int count = Marshal.ReadInt32(buffer);
            int rowSize = Marshal.SizeOf<MibIpNetRow>();
            IntPtr rowPtr = IntPtr.Add(buffer, 4);
            for (int i = 0; i < count; i++)
            {
                MibIpNetRow row = Marshal.PtrToStructure<MibIpNetRow>(IntPtr.Add(rowPtr, i * rowSize));
                // dwType: 3 = Dynamic, 4 = Static
                if (row.dwType is 3 or 4)
                {
                    list.Add(new IPAddress(BitConverter.GetBytes(row.dwAddr)));
                }
            }
        }
        catch
        {
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return list;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool order);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibIpNetRow
    {
        public int dwIndex;
        public int dwPhysAddrLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] bPhysAddr;
        public uint dwAddr;
        public int dwType;
    }

    private static NetworkInterface[] SafeGetNetworkInterfaces()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return [];
        }
    }

    public static string GetPrimaryLocalIp()
    {
        try
        {
            foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (ShouldSkipVirtualAdapter(ni)) continue;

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

            foreach (NetworkInterface ni in SafeGetNetworkInterfaces())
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
        try
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
        catch
        {
        }
        _cts.Cancel();
        try { _udpClient?.Dispose(); } catch { }
        _cts.Dispose();
    }
}
