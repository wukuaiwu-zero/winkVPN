using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WinkVPN.Core.Wol;

public static class WolSender
{
    public static byte[] ParseMac(string raw)
    {
        var cleaned = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(cleaned))
            throw new ArgumentException("MAC 地址不能为空");

        var hexOnly = cleaned.Replace(":", "").Replace("-", "").Replace(".", "").Replace(" ", "");
        if (hexOnly.Length != 12)
            throw new ArgumentException("无效的 MAC 地址格式，示例: AA:BB:CC:DD:EE:FF");

        try
        {
            return Convert.FromHexString(hexOnly);
        }
        catch
        {
            throw new ArgumentException("无效的 MAC 地址");
        }
    }

    public static byte[] BuildMagicPacket(byte[] mac)
    {
        if (mac.Length != 6)
            throw new ArgumentException("MAC 地址长度必须为 6 字节");

        var pkt = new byte[102];
        Array.Fill(pkt, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++)
            Buffer.BlockCopy(mac, 0, pkt, 6 + i * 6, 6);
        return pkt;
    }

    public static void Send(string macStr, string? broadcastIp = null)
    {
        var mac = ParseMac(macStr);
        var pkt = BuildMagicPacket(mac);
        var targets = CollectBroadcastTargets(broadcastIp);

        Exception? lastErr = null;
        var sent = false;
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var ip in targets)
        {
            foreach (var port in new[] { 9, 7 })
            {
                try
                {
                    udp.Send(pkt, pkt.Length, new IPEndPoint(ip, port));
                    sent = true;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                }
            }
        }
        if (!sent && lastErr is not null) throw lastErr;
    }

    private static List<IPAddress> CollectBroadcastTargets(string? custom)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<IPAddress>();
        void Add(IPAddress? ip)
        {
            if (ip is null) return;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return;
            if (seen.Add(ip.ToString())) list.Add(ip);
        }

        if (!string.IsNullOrWhiteSpace(custom) && IPAddress.TryParse(custom.Trim(), out var parsed))
            Add(parsed);

        Add(IPAddress.Broadcast);

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null)
                        continue;
                    var ipBytes = uni.Address.GetAddressBytes();
                    var maskBytes = uni.IPv4Mask.GetAddressBytes();
                    var bcast = new byte[4];
                    for (var i = 0; i < 4; i++) bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    Add(new IPAddress(bcast));
                }
            }
        }
        catch { /* best effort */ }
        return list;
    }
}
