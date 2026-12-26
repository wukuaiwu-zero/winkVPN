using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using WinkVPN.Core.Stun;
using WinkVPN.Core.Wol;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class StunAndWolTests
{
    [Fact]
    public void StunPacket_RoundTripsXorMappedIPv4()
    {
        var txId = RandomNumberGenerator.GetBytes(12);
        var req = StunPacket.BuildBindingRequest(txId, changeIpPort: true);
        Assert.Equal(28, req.Length);

        // Craft STUN Binding Response with XOR-MAPPED-ADDRESS for 203.0.113.5:54321
        var resp = new byte[32];
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(0, 2), 0x0101);
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2, 2), 12);
        BinaryPrimitives.WriteUInt32BigEndian(resp.AsSpan(4, 4), 0x2112A442);
        txId.CopyTo(resp.AsSpan(8, 12));
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(20, 2), 0x0020); // XOR-MAPPED-ADDRESS
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(22, 2), 8);
        resp[25] = 0x01; // IPv4
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(26, 2), (ushort)(54321 ^ 0x2112));
        var ip = new byte[] { 203, 0, 113, 5 };
        for (var i = 0; i < 4; i++) resp[28 + i] = (byte)(ip[i] ^ resp[4 + i]);

        Assert.True(StunPacket.TryParseBindingResponse(resp, txId, out var mapped));
        Assert.Equal("203.0.113.5:54321", mapped);

        // Wrong txId must fail
        var wrongTx = RandomNumberGenerator.GetBytes(12);
        Assert.False(StunPacket.TryParseBindingResponse(resp, wrongTx, out _));
    }

    [Fact]
    public async Task StunProber_QuickRttAndNatB_WorkThroughLoopbackSocks5()
    {
        using var udpRelay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var relayPort = ((IPEndPoint)udpRelay.Client.LocalEndPoint!).Port;

        using var tcpListener = new TcpListener(IPAddress.Loopback, 0);
        tcpListener.Start();
        var socksPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var tcpTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                var client = await tcpListener.AcceptTcpClientAsync(cts.Token);
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        var s = client.GetStream();
                        var greet = new byte[3];
                        await s.ReadExactlyAsync(greet, cts.Token);
                        await s.WriteAsync(new byte[] { 0x05, 0x00 }, cts.Token);
                        var req = new byte[10];
                        await s.ReadExactlyAsync(req, cts.Token);
                        var reply = new byte[10];
                        reply[0] = 0x05;
                        reply[3] = 0x01;
                        IPAddress.Loopback.GetAddressBytes().CopyTo(reply, 4);
                        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(8, 2), (ushort)relayPort);
                        await s.WriteAsync(reply, cts.Token);
                        var drain = new byte[16];
                        try { while (await s.ReadAsync(drain, cts.Token) > 0) { } } catch { }
                    }
                });
            }
        });

        var udpTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                var pkt = await udpRelay.ReceiveAsync(cts.Token);
                var stunPayload = pkt.Buffer.AsSpan(10);
                var txId = stunPayload.Slice(8, 12);
                var hasChangeReq = stunPayload.Length > 20;
                if (hasChangeReq) continue; // Simulate NAT B (ignore CHANGE-REQUEST)

                var resp = new byte[32];
                BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(0, 2), 0x0101);
                BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2, 2), 12);
                BinaryPrimitives.WriteUInt32BigEndian(resp.AsSpan(4, 4), 0x2112A442);
                txId.CopyTo(resp.AsSpan(8, 12));
                BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(20, 2), 0x0020);
                BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(22, 2), 8);
                resp[25] = 0x01;
                BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(26, 2), (ushort)(40000 ^ 0x2112));
                var mappedIp = new byte[] { 198, 51, 100, 7 };
                for (var i = 0; i < 4; i++) resp[28 + i] = (byte)(mappedIp[i] ^ resp[4 + i]);

                var wrapped = new byte[10 + resp.Length];
                pkt.Buffer.AsSpan(0, 10).CopyTo(wrapped);
                resp.CopyTo(wrapped, 10);
                await udpRelay.SendAsync(wrapped, pkt.RemoteEndPoint, cts.Token);
            }
        });

        var rtt = await StunProber.QuickRttAsync("127.0.0.1", socksPort, "198.51.100.1:3478", cts.Token);
        Assert.True(rtt >= 1);

        var nat = await StunProber.TestViaSocks5Async("127.0.0.1", socksPort, ["198.51.100.1:3478", "198.51.100.2:3478"], cts.Token);
        Assert.True(nat.SupportsUdp);
        Assert.Equal("NAT B", nat.NatType);
        Assert.Equal("198.51.100.7:40000", nat.ExternalAddr);

        cts.Cancel();
        tcpListener.Stop();
        await Task.WhenAny(Task.WhenAll(tcpTask, udpTask), Task.Delay(500));
    }

    [Fact]
    public void WolSender_BuildsStandard102ByteMagicPacket()
    {
        var mac = WolSender.ParseMac("aa-bb-cc-dd-ee-ff");
        var pkt = WolSender.BuildMagicPacket(mac);
        Assert.Equal(102, pkt.Length);
        Assert.All(pkt[..6], b => Assert.Equal(0xFF, b));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, pkt[6..12]);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, pkt[96..102]);
    }
}
