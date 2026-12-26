using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Stun;

public static class StunPacket
{
    private const uint MagicCookie = 0x2112A442;
    private const ushort BindingRequest = 0x0001;
    private const ushort BindingResponse = 0x0101;
    private const ushort AttrMappedAddress = 0x0001;
    private const ushort AttrChangeRequest = 0x0003;
    private const ushort AttrXorMappedAddress = 0x0020;

    public static byte[] BuildBindingRequest(ReadOnlySpan<byte> txId, bool changeIpPort)
    {
        var attrLen = changeIpPort ? 8 : 0;
        var pkt = new byte[20 + attrLen];
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(0, 2), BindingRequest);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), (ushort)attrLen);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), MagicCookie);
        txId[..12].CopyTo(pkt.AsSpan(8, 12));
        if (changeIpPort)
        {
            BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(20, 2), AttrChangeRequest);
            BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(22, 2), 4);
            pkt[27] = 0x06; // change IP + change port
        }
        return pkt;
    }

    public static bool TryParseBindingResponse(ReadOnlySpan<byte> pkt, ReadOnlySpan<byte> expectedTxId, out string mappedAddr)
    {
        mappedAddr = "";
        if (pkt.Length < 20) return false;
        if (BinaryPrimitives.ReadUInt16BigEndian(pkt[..2]) != BindingResponse) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(pkt.Slice(4, 4)) != MagicCookie) return false;
        var msgLen = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(2, 2));
        if (20 + msgLen > pkt.Length) return false;
        if (!pkt.Slice(8, 12).SequenceEqual(expectedTxId[..12])) return false;

        string? fallback = null;
        var pos = 20;
        var end = 20 + msgLen;
        while (pos + 4 <= end)
        {
            var attrType = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(pos, 2));
            var attrLen = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(pos + 2, 2));
            pos += 4;
            if (pos + attrLen > end) break;
            var val = pkt.Slice(pos, attrLen);
            if (attrType == AttrXorMappedAddress && TryDecodeMappedAddress(val, true, pkt.Slice(4, 16), out var xorAddr))
            {
                mappedAddr = xorAddr;
                return true;
            }
            if (attrType == AttrMappedAddress && TryDecodeMappedAddress(val, false, default, out var plainAddr))
            {
                fallback = plainAddr;
            }
            var pad = (4 - (attrLen % 4)) % 4;
            pos += attrLen + pad;
        }

        if (!string.IsNullOrEmpty(fallback))
        {
            mappedAddr = fallback;
            return true;
        }
        return false;
    }

    private static bool TryDecodeMappedAddress(ReadOnlySpan<byte> val, bool xor, ReadOnlySpan<byte> cookieAndTx, out string addr)
    {
        addr = "";
        if (val.Length < 8) return false;
        var family = val[1];
        var port = BinaryPrimitives.ReadUInt16BigEndian(val.Slice(2, 2));
        if (xor) port ^= (ushort)(MagicCookie >> 16);

        if (family == 0x01)
        {
            Span<byte> ip = stackalloc byte[4];
            val.Slice(4, 4).CopyTo(ip);
            if (xor)
            {
                for (var i = 0; i < 4; i++) ip[i] ^= cookieAndTx[i];
            }
            addr = $"{new IPAddress(ip)}:{port}";
            return true;
        }
        if (family == 0x02 && val.Length >= 20)
        {
            Span<byte> ip = stackalloc byte[16];
            val.Slice(4, 16).CopyTo(ip);
            if (xor)
            {
                for (var i = 0; i < 16; i++) ip[i] ^= cookieAndTx[i];
            }
            addr = $"[{new IPAddress(ip)}]:{port}";
            return true;
        }
        return false;
    }
}

public static class StunProber
{
    public static readonly string[] DefaultServers =
    [
        "stun.cloudflare.com:3478",
        "stun.l.google.com:19302",
        "stun.miwifi.com:3478",
        "stun.nextcloud.com:443",
    ];

    public static byte[] WrapSocks5Udp(string host, int port, byte[] payload) =>
        Socks5UdpAssoc.WrapSocks5Udp(host, port, payload);

    public static bool TryUnwrapSocks5Udp(ReadOnlySpan<byte> pkt, out ReadOnlySpan<byte> payload) =>
        Socks5UdpAssoc.TryUnwrapSocks5Udp(pkt, out payload);

    public static async Task<long> QuickRttAsync(string socksHost, int socksPort, string server, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var assoc = await Socks5UdpAssoc.OpenAsync(socksHost, socksPort, ct).ConfigureAwait(false);
        var (_, _, elapsed) = await assoc.StunBindAsync(server, false, ct).ConfigureAwait(false);
        return Math.Max(1, (long)elapsed.TotalMilliseconds);
    }

    public static async Task<NatResult> TestViaSocks5Async(string socksHost, int socksPort, IReadOnlyList<string>? servers, CancellationToken ct)
    {
        var list = servers is { Count: >= 2 } ? servers : DefaultServers;
        Socks5UdpAssoc assoc;
        try
        {
            assoc = await Socks5UdpAssoc.OpenAsync(socksHost, socksPort, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new NatResult
            {
                NatType = "NAT F",
                Label = "UDP 不可用",
                SupportsUdp = false,
                Detail = $"SOCKS5 UDP 握手失败: {ex.Message}",
            };
        }

        await using var _ = assoc;
        var results = new List<(string Addr, TimeSpan Rtt)>();
        var changeAck = false;
        Exception? lastErr = null;
        var seenTargets = new HashSet<string>(StringComparer.Ordinal);

        foreach (var srv in list)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var (mapped, targetKey, rtt) = await assoc.StunBindAsync(srv, false, ct).ConfigureAwait(false);
                if (!seenTargets.Add(targetKey)) continue;
                results.Add((mapped, rtt));

                if (results.Count == 1)
                {
                    try
                    {
                        await assoc.StunBindAsync(srv, true, ct).ConfigureAwait(false);
                        changeAck = true;
                    }
                    catch { /* CHANGE-REQUEST timeout is normal for NAT B */ }
                }
                if (results.Count >= 2) break;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }

        if (results.Count == 0)
        {
            return new NatResult
            {
                NatType = "NAT F",
                Label = "不支持 UDP",
                SupportsUdp = false,
                Detail = lastErr is null ? "节点不支持 UDP 转发或 STUN 请求超时" : $"UDP 探测失败: {lastErr.Message}",
            };
        }

        var avgRtt = Math.Max(1L, results.Count >= 2
            ? ((long)results[0].Rtt.TotalMilliseconds + (long)results[1].Rtt.TotalMilliseconds) / 2
            : (long)results[0].Rtt.TotalMilliseconds);

        if (results.Count == 1)
        {
            return new NatResult
            {
                NatType = "NAT B",
                Label = "UDP 可用（单服务器）",
                SupportsUdp = true,
                ExternalAddr = results[0].Addr,
                RttMs = avgRtt,
                Detail = $"映射地址 {results[0].Addr}，仅 1 台 STUN 响应",
            };
        }

        var v4A = IsIPv4Mapped(results[0].Addr);
        var v4B = IsIPv4Mapped(results[1].Addr);
        if (v4A == v4B && results[0].Addr != results[1].Addr)
        {
            return new NatResult
            {
                NatType = "NAT D",
                Label = "对称型 NAT（联机受限）",
                SupportsUdp = true,
                ExternalAddr = $"{results[0].Addr} / {results[1].Addr}",
                RttMs = avgRtt,
                Detail = "不同目标服务器映射端口不一致，部分 P2P 联机可能匹配失败",
            };
        }

        if (v4A != v4B)
        {
            var addr = v4B ? results[1].Addr : results[0].Addr;
            return new NatResult
            {
                NatType = "NAT B",
                Label = "UDP 可用（单栈比对）",
                SupportsUdp = true,
                ExternalAddr = addr,
                RttMs = avgRtt,
                Detail = $"映射地址 {addr}，两台 STUN 返回了不同 IP 协议族，已按单栈可用处理",
            };
        }

        if (changeAck)
        {
            return new NatResult
            {
                NatType = "NAT A",
                Label = "UDP 可用（收到变更请求响应）",
                SupportsUdp = true,
                ExternalAddr = results[0].Addr,
                RttMs = avgRtt,
                Detail = $"两台 STUN 映射一致 ({results[0].Addr}) ，实际 NAT 请在主机上确认",
            };
        }

        return new NatResult
        {
            NatType = "NAT B",
            Label = "UDP 可用（映射一致）",
            SupportsUdp = true,
            ExternalAddr = results[0].Addr,
            RttMs = avgRtt,
            Detail = $"两台 STUN 映射一致 ({results[0].Addr})，请在主机上复测 NAT 和联机",
        };
    }

    private static bool IsIPv4Mapped(string addr)
    {
        if (addr.StartsWith('[')) return false;
        var idx = addr.LastIndexOf(':');
        if (idx <= 0) return false;
        return IPAddress.TryParse(addr[..idx], out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;
    }

    private sealed class Socks5UdpAssoc : IAsyncDisposable
    {
        private readonly TcpClient _tcp;
        private readonly UdpClient _udp;
        private readonly IPEndPoint _relay;

        private Socks5UdpAssoc(TcpClient tcp, UdpClient udp, IPEndPoint relay)
        {
            _tcp = tcp;
            _udp = udp;
            _relay = relay;
        }

        public static async Task<Socks5UdpAssoc> OpenAsync(string socksHost, int socksPort, CancellationToken ct)
        {
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hsCts.CancelAfter(TimeSpan.FromSeconds(5));

            var tcp = new TcpClient();
            try
            {
                await tcp.ConnectAsync(socksHost, socksPort, hsCts.Token).ConfigureAwait(false);
                var stream = tcp.GetStream();

                // Greeting: VER=5, NMETHODS=1, METHOD=0 (no auth)
                await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, hsCts.Token).ConfigureAwait(false);
                var greetResp = new byte[2];
                await ReadExactAsync(stream, greetResp, hsCts.Token).ConfigureAwait(false);
                if (greetResp[0] != 0x05 || greetResp[1] != 0x00)
                    throw new IOException($"socks5 auth rejected: {greetResp[0]},{greetResp[1]}");

                // UDP ASSOCIATE
                await stream.WriteAsync(new byte[] { 0x05, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, hsCts.Token).ConfigureAwait(false);
                var hdr = new byte[4];
                await ReadExactAsync(stream, hdr, hsCts.Token).ConfigureAwait(false);
                if (hdr[0] != 0x05 || hdr[1] != 0x00)
                    throw new IOException($"socks5 UDP ASSOCIATE failed code={hdr[1]}");

                IPAddress relayIp;
                switch (hdr[3])
                {
                    case 0x01:
                        var b4 = new byte[4];
                        await ReadExactAsync(stream, b4, hsCts.Token).ConfigureAwait(false);
                        relayIp = new IPAddress(b4);
                        break;
                    case 0x03:
                        var lenBuf = new byte[1];
                        await ReadExactAsync(stream, lenBuf, hsCts.Token).ConfigureAwait(false);
                        var dom = new byte[lenBuf[0]];
                        await ReadExactAsync(stream, dom, hsCts.Token).ConfigureAwait(false);
                        var resolved = await Dns.GetHostAddressesAsync(Encoding.ASCII.GetString(dom), hsCts.Token).ConfigureAwait(false);
                        relayIp = resolved.FirstOrDefault() ?? throw new IOException("resolve relay domain failed");
                        break;
                    case 0x04:
                        var b16 = new byte[16];
                        await ReadExactAsync(stream, b16, hsCts.Token).ConfigureAwait(false);
                        relayIp = new IPAddress(b16);
                        break;
                    default:
                        throw new IOException($"unsupported atyp {hdr[3]}");
                }

                var portBuf = new byte[2];
                await ReadExactAsync(stream, portBuf, hsCts.Token).ConfigureAwait(false);
                var relayPort = BinaryPrimitives.ReadUInt16BigEndian(portBuf);

                if (relayIp.Equals(IPAddress.Any) || relayIp.Equals(IPAddress.IPv6Any))
                {
                    relayIp = IPAddress.TryParse(socksHost, out var parsed) ? parsed : IPAddress.Loopback;
                }

                var bindIp = relayIp.AddressFamily == AddressFamily.InterNetworkV6
                    ? (IPAddress.IsLoopback(relayIp) ? IPAddress.IPv6Loopback : IPAddress.IPv6Any)
                    : (IPAddress.IsLoopback(relayIp) ? IPAddress.Loopback : IPAddress.Any);
                var udp = new UdpClient(new IPEndPoint(bindIp, 0));
                return new Socks5UdpAssoc(tcp, udp, new IPEndPoint(relayIp, relayPort));
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }

        public async Task<(string Mapped, string TargetKey, TimeSpan Elapsed)> StunBindAsync(string server, bool changeIpPort, CancellationToken ct)
        {
            var sep = server.LastIndexOf(':');
            if (sep <= 0 || !int.TryParse(server[(sep + 1)..], out var port))
                throw new ArgumentException($"invalid STUN server: {server}");

            var host = server[..sep].Trim('[', ']');
            var targetHost = await ResolveIPv4Async(host, ct).ConfigureAwait(false);
            var targetKey = $"{targetHost}:{port}";

            var txId = RandomNumberGenerator.GetBytes(12);
            var stunReq = StunPacket.BuildBindingRequest(txId, changeIpPort);
            var pkt = WrapSocks5Udp(targetHost, port, stunReq);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(changeIpPort ? 1500 : 2500);

            var sw = Stopwatch.StartNew();
            await _udp.SendAsync(pkt, _relay, timeoutCts.Token).ConfigureAwait(false);

            while (true)
            {
                var recv = await _udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!TryUnwrapSocks5Udp(recv.Buffer, out var payload)) continue;
                if (StunPacket.TryParseBindingResponse(payload, txId, out var mapped))
                    return (mapped, targetKey, sw.Elapsed);
            }
        }

        private static async Task<string> ResolveIPv4Async(string host, CancellationToken ct)
        {
            if (IPAddress.TryParse(host, out var ip))
                return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : host;
            try
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dnsCts.CancelAfter(1500);
                var addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, dnsCts.Token).ConfigureAwait(false);
                if (addrs.Length > 0) return addrs[0].ToString();
            }
            catch { /* pass domain to SOCKS5 relay */ }
            return host;
        }

        public static byte[] WrapSocks5Udp(string host, int port, byte[] payload)
        {
            byte[] header;
            if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                header = new byte[10];
                header[3] = 0x01;
                ip.GetAddressBytes().CopyTo(header, 4);
                BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8, 2), (ushort)port);
            }
            else if (ip is not null && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                header = new byte[22];
                header[3] = 0x04;
                ip.GetAddressBytes().CopyTo(header, 4);
                BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(20, 2), (ushort)port);
            }
            else
            {
                var hb = Encoding.ASCII.GetBytes(host);
                header = new byte[7 + hb.Length];
                header[3] = 0x03;
                header[4] = (byte)hb.Length;
                hb.CopyTo(header, 5);
                BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(5 + hb.Length, 2), (ushort)port);
            }

            var outBuf = new byte[header.Length + payload.Length];
            header.CopyTo(outBuf, 0);
            payload.CopyTo(outBuf, header.Length);
            return outBuf;
        }

        public static bool TryUnwrapSocks5Udp(ReadOnlySpan<byte> pkt, out ReadOnlySpan<byte> payload)
        {
            payload = default;
            if (pkt.Length < 10 || pkt[2] != 0x00) return false;
            var offset = 4;
            switch (pkt[3])
            {
                case 0x01: offset += 6; break;
                case 0x03:
                    if (pkt.Length < 5) return false;
                    offset += 1 + pkt[4] + 2;
                    break;
                case 0x04: offset += 18; break;
                default: return false;
            }
            if (offset > pkt.Length) return false;
            payload = pkt[offset..];
            return true;
        }

        private static async Task ReadExactAsync(NetworkStream stream, byte[] buf, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buf.Length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(offset, buf.Length - offset), ct).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
        }

        public ValueTask DisposeAsync()
        {
            _udp.Dispose();
            _tcp.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
