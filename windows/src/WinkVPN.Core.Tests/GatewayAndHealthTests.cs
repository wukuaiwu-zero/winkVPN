using WinkVPN.Core.Gateway;
using WinkVPN.Core.Models;
using WinkVPN.Core.Runner;
using WinkVPN.Core.Server;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class GatewayAndHealthTests
{
    private static NetInfo SampleNet() => new()
    {
        InterfaceName = "Ethernet",
        InterfaceIndex = 7,
        PcIp = "192.168.1.10",
        SubnetMask = "255.255.255.0",
        RouterGateway = "192.168.1.1",
        Mac = "AA:BB:CC:DD:EE:FF",
        SuggestedNsIp = "192.168.1.210",
        IsAdmin = true,
        Platform = "windows",
    };

    [Fact]
    public void GatewayHelpers_ValidatesAndSuggestsSwitchIps()
    {
        var net = SampleNet();
        Assert.Equal("192.168.1.210", GatewayHelpers.SuggestSwitchIp(net.PcIp, net.SubnetMask, net.RouterGateway));
        Assert.True(GatewayHelpers.ValidSwitchIp("192.168.1.210", net));
        Assert.False(GatewayHelpers.ValidSwitchIp("192.168.1.10", net)); // PC IP
        Assert.False(GatewayHelpers.ValidSwitchIp("192.168.1.1", net));  // Router
        Assert.False(GatewayHelpers.ValidSwitchIp("192.168.2.50", net)); // Other subnet
        Assert.False(GatewayHelpers.ValidSwitchIp("192.168.1.255", net)); // Broadcast
    }

    [Fact]
    public void GatewayHelpers_IdentifiesNintendoDevicesAndResolvesDhcpMove()
    {
        var net = SampleNet();
        var raw = new List<LanDevice>
        {
            new() { Ip = "192.168.1.50", Mac = "12:34:56:78:9A:BC", Recent = true },
            new() { Ip = "192.168.1.215", Mac = "98:E8:FA:11:22:33", Recent = true }, // Nintendo OUI
            new() { Ip = "192.168.1.10", Mac = "AA:BB:CC:DD:EE:FF", Recent = true }, // PC itself
        };

        var devices = GatewayHelpers.FilterAndSortDevices(raw, net, "192.168.1.210", "98:E8:FA:11:22:33");
        Assert.Equal(2, devices.Count);
        Assert.True(devices[0].IsNintendo);
        Assert.True(devices[0].Remembered);
        Assert.Equal("Nintendo", devices[0].Vendor);

        var (resolvedIp, online, err) = GatewayHelpers.ResolveConsole(devices, "192.168.1.210", "98:E8:FA:11:22:33");
        Assert.Null(err);
        Assert.True(online);
        Assert.Equal("192.168.1.215", resolvedIp);
    }

    [Fact]
    public void ConflictEvaluation_BlocksLeishenConsoleInGatewayMode_WarnsInLite()
    {
        var h = new HostSignals { Sdk = true, ActiveConsole = true, OwnTun = true };
        var link = new LinkStatus { LanReady = true };

        var gwIssues = GatewayHelpers.EvaluateConflicts(h, link, running: false, lite: false);
        Assert.Contains(gwIssues, c => c.Code == "console" && c.Level == "block");
        Assert.Contains(gwIssues, c => c.Code == "wink" && c.Level == "block");

        var liteIssues = GatewayHelpers.EvaluateConflicts(h, link, running: false, lite: true);
        Assert.Contains(liteIssues, c => c.Code == "console" && c.Level == "warn");
        Assert.DoesNotContain(liteIssues, c => c.Code == "wink");
    }

    [Fact]
    public void ConsoleMeter_TracksSplitDownloadAndMatchPinning()
    {
        var peaks = new Dictionary<string, long>();
        var rows = new List<ClashConnection>
        {
            new()
            {
                Id = "c1",
                Metadata = new ClashConnectionMeta { SourceIp = "192.168.1.210", Network = "tcp" },
                Chains = ["HK-DL", "download_proxy"],
                Download = 1_000_000,
                Upload = 10_000,
            },
            new()
            {
                Id = "c2",
                Metadata = new ClashConnectionMeta { SourceIp = "192.168.1.210", Network = "udp" },
                Chains = ["JP-UDP", "proxy"],
                Download = 5000,
                Upload = 5000,
            },
        };

        var (_, prev) = ConsoleMeter.MeasureConsole("192.168.1.210", rows, null, TimeSpan.Zero, peaks);
        rows[0].Download = 3_000_000;
        var (stats, _) = ConsoleMeter.MeasureConsole("192.168.1.210", rows, prev, TimeSpan.FromSeconds(1), peaks);

        Assert.Equal(2, stats.Active);
        Assert.Equal(1, stats.DownloadActive);
        Assert.Equal(1, stats.Tcp);
        Assert.Equal(1, stats.Udp);
        Assert.Equal(2_000_000, stats.DownBps);

        var now = DateTimeOffset.UtcNow;
        ConsoleStats? prevSnap = null;
        for (var i = 0; i < 8; i++)
        {
            var s = new ConsoleStats { Udp = 1, Active = 1 };
            ConsoleMeter.Record(s, now.AddSeconds(i), prevSnap);
            prevSnap = s;
        }
        Assert.True(prevSnap!.MatchPinned);
    }

    [Fact]
    public void HealthMonitor_CalculatesAvgJitterLossAndBadStreak()
    {
        var h = new HealthSnapshot { Tag = "JP", Source = "stun" };
        var t = DateTimeOffset.UtcNow;
        HealthMonitor.RecordSample(h, t, 40, true);
        HealthMonitor.RecordSample(h, t.AddSeconds(4), 50, true);
        HealthMonitor.RecordSample(h, t.AddSeconds(8), 45, true);
        Assert.Equal(45, h.AvgMs);
        Assert.Equal(7, h.JitterMs); // (10 + 5) / 2 = 7
        Assert.Equal(0, h.LossRate);
        Assert.Equal("good", h.State);

        HealthMonitor.RecordSample(h, t.AddSeconds(12), 0, false);
        HealthMonitor.RecordSample(h, t.AddSeconds(16), 0, false);
        HealthMonitor.RecordSample(h, t.AddSeconds(20), 0, false);
        Assert.Equal(3, h.BadStreak);
        Assert.Equal("bad", h.State);
    }

    [Fact]
    public void GameScore_AndLearnedRoutes_SelectBestCandidate()
    {
        var node = new ProxyNode { Tag = "JP-TUIC", Type = "tuic", SupportsUdp = true, Region = "日本" };
        var rating = new RouteRating { Tag = "JP-TUIC", Responses = 3, RttMs = 40, JitterMs = 4 };
        var score = SingBoxRunner.GameScore(node, rating, "NAT B", 2);
        Assert.True(score > 80);

        var st = new Settings
        {
            Game = "hunter",
            Nodes = [node, new ProxyNode { Tag = "HK-DL", Type = "http", SupportsUdp = false, Region = "香港" }],
            Sessions =
            [
                new SessionRecord
                {
                    Game = "hunter",
                    Lines =
                    [
                        new SessionLine { Tag = "JP-TUIC", Source = "stun", Samples = 5, AvgMs = 38, JitterMs = 3, LossRate = 0 },
                        new SessionLine { Tag = "HK-DL", Bytes = 5_000_000, Millis = 10_000 },
                    ],
                },
            ],
        };
        var learned = WinkController.LearnedRoutes(st);
        Assert.Equal("JP-TUIC", learned["game"]);
        Assert.Equal("HK-DL", learned["download"]);
    }
}
