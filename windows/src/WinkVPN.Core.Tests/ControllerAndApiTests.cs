using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinkVPN.Core.Gateway;
using WinkVPN.Core.Models;
using WinkVPN.Core.Runner;
using WinkVPN.Core.Server;
using WinkVPN.Core.Storage;
using Xunit;

namespace WinkVPN.Core.Tests;

public sealed class ControllerAndApiTests
{
    private sealed class StubGateway : IGatewayManager
    {
        public bool IsAdmin => true;
        public bool SupportsTun => false;
        public string Recover(string dataDir, string corePath) => "";
        public NetInfo InspectLan() => new()
        {
            InterfaceName = "Ethernet",
            InterfaceIndex = 3,
            PcIp = "192.168.1.10",
            SubnetMask = "255.255.255.0",
            RouterGateway = "192.168.1.1",
            Mac = "AA:BB:CC:DD:EE:FF",
            SuggestedNsIp = "192.168.1.210",
            IsAdmin = true,
            Platform = "windows",
        };
        public LinkStatus InspectLink(NetInfo info, bool checkTun) => new()
        {
            LanReady = true,
            AddressValid = GatewayHelpers.ValidSwitchIp(info.SuggestedNsIp, info),
        };
        public HostSignals InspectHost(NetInfo info, bool running) => new();
        public List<LanDevice> GetDevices(NetInfo info, string selectedIp, string rememberedMac) =>
            GatewayHelpers.FilterAndSortDevices(
                [new LanDevice { Ip = "192.168.1.210", Mac = "98:E8:FA:01:02:03", Recent = true }],
                info, selectedIp, rememberedMac);
        public void PrepareBeforeStart(int interfaceIndex, int httpPort) { }
        public Task EnableTunForwardingAsync(Func<bool> isAlive, CancellationToken ct = default) => Task.CompletedTask;
        public void Cleanup() { }
        public Task<(int Missing, Exception? Error)> CheckFirewallAsync(int webPort, int proxyPort, bool lite, bool dnsEnabled, bool repair, CancellationToken ct = default) => Task.FromResult((0, (Exception?)null));
        public bool IsAutoStartEnabled() => false;
        public void SetAutoStart(bool enabled) { }
        public void RepairLogonLimit() { }
        public void RelaunchAsAdmin(string extraArgs) { }
        public void PowerControl(string action) { }
        public bool SafeToSleep() => true;
        public Exception? ProbeDnsBind(string ip) => null;
    }

    [Fact]
    public void SettingsStore_ReadsLegacyGoSettingsJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wink-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var legacyJson = """
            {
              "automation": { "stop_idle": true, "on_connect": false },
              "download_tag": "HK-01",
              "split_download": true,
              "scene_preset": "eshop_fast",
              "game": "eshop",
              "favorites": ["JP-01"],
              "trusted_ips": ["192.168.1.88"],
              "sub_url": "https://example.com/sub",
              "nodes": [
                { "tag": "JP-01", "type": "hysteria2", "supports_udp": true, "category": "gaming", "region": "日本", "outbound": { "type": "hysteria2", "server": "1.2.3.4", "server_port": 443 } }
              ],
              "selected_tag": "JP-01",
              "mode": "console_only",
              "http_port": 17890,
              "proxy_port": 17891,
              "clash_api_port": 19090,
              "custom_switch_ip": "192.168.1.210"
            }
            """;
            File.WriteAllText(Path.Combine(dir, "settings.json"), legacyJson);

            var store = new SettingsStore(dir);
            var st = store.Get();
            Assert.True(st.Automation.StopIdle);
            Assert.True(st.SplitDownload);
            Assert.Equal("JP-01", st.SelectedTag);
            Assert.Equal("192.168.1.210", st.CustomSwitchIp);
            Assert.Contains("192.168.1.88", st.TrustedIps!);
            Assert.Single(st.Nodes);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task LocalApiServer_MatchesAndroidRemoteClientContract()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wink-api-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SettingsStore(dir);
            store.Update(s =>
            {
                s.SubUrl = "https://example.com/sub";
                s.SubFormat = "sing-box";
                s.Nodes =
                [
                    new ProxyNode
                    {
                        Tag = "JP-01", Type = "tuic", SupportsUdp = true, Category = "gaming", Region = "日本",
                        Tags = ["全协议UDP"],
                        Outbound = new JsonObject { ["type"] = "tuic", ["server"] = "jp.secret", ["server_port"] = 443 },
                    },
                    new ProxyNode
                    {
                        Tag = "HK-02", Type = "trojan", SupportsUdp = true, Category = "gaming", Region = "香港",
                        Tags = ["全协议UDP"],
                        Outbound = new JsonObject { ["type"] = "trojan", ["server"] = "hk.secret", ["server_port"] = 443 },
                    },
                ];
                s.SelectedTag = "JP-01";
                s.CustomSwitchIp = "192.168.1.210";
            });

            var runner = new SingBoxRunner("", dir);
            var ctrl = new WinkController(store, runner, new StubGateway());
            await using var api = await LocalApiServer.StartAsync(ctrl, IPAddress.Loopback, 0);

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{api.ListeningPort}") };

            // 1. GET /api/status must match Android RemoteClient.kt schema & strip sensitive outbound
            var statusJson = await http.GetStringAsync("/api/status");
            var root = JsonNode.Parse(statusJson)!.AsObject();
            Assert.False(root["running"]!.GetValue<bool>());
            Assert.Equal("JP-01", root["selected_tag"]!.GetValue<string>());
            Assert.Equal("console_only", root["mode"]!.GetValue<string>());
            Assert.NotNull(root["link"]);
            Assert.NotNull(root["quick_config"]);
            Assert.NotNull(root["learned"]);
            Assert.Null(root["nodes"]![0]!["outbound"]); // credentials stripped!

            // 2. POST /api/node/select switches selected node
            var selResp = await http.PostAsJsonAsync("/api/node/select", new { tag = "HK-02" });
            Assert.Equal(HttpStatusCode.OK, selResp.StatusCode);
            var selRoot = JsonNode.Parse(await selResp.Content.ReadAsStringAsync())!.AsObject();
            Assert.Equal("HK-02", selRoot["selected_tag"]!.GetValue<string>());

            // 3. POST /api/settings updates mode, split_download, game, favorites
            var setResp = await http.PostAsJsonAsync("/api/settings", new
            {
                mode = "console_only",
                split_download = true,
                download_tag = "JP-01",
                scene_preset = "eshop_fast",
                game = "eshop",
                favorites = new[] { "HK-02" },
            });
            Assert.Equal(HttpStatusCode.OK, setResp.StatusCode);
            var setRoot = JsonNode.Parse(await setResp.Content.ReadAsStringAsync())!.AsObject();
            Assert.True(setRoot["split_download"]!.GetValue<bool>());
            Assert.Equal("JP-01", setRoot["download_tag"]!.GetValue<string>());
            Assert.Equal("eshop", setRoot["game"]!.GetValue<string>());

            // 4. Cross-origin request must be blocked with 403
            using var badOrigin = new HttpRequestMessage(HttpMethod.Get, "/api/status");
            badOrigin.Headers.Add("Origin", "https://evil.example");
            var originResp = await http.SendAsync(badOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, originResp.StatusCode);

            // 5. GET /api/lan/devices returns discovered Switch
            var devJson = await http.GetStringAsync("/api/lan/devices");
            var devRoot = JsonNode.Parse(devJson)!.AsObject();
            Assert.Single(devRoot["devices"]!.AsArray());
            Assert.True(devRoot["devices"]![0]!["is_nintendo"]!.GetValue<bool>());

            // 6. Remote access approve/revoke flow
            ctrl.SetPendingRemoteIp("192.168.1.99");
            var approveResp = await http.PostAsJsonAsync("/api/remote", new { approve = "192.168.1.99" });
            Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
            var remState = JsonNode.Parse(await approveResp.Content.ReadAsStringAsync())!.AsObject();
            Assert.Contains(remState["trusted"]!.AsArray(), x => x!.GetValue<string>() == "192.168.1.99");

            // 7. Diagnostics check succeeds
            var diagResp = await http.PostAsync("/api/diagnosis/check", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, diagResp.StatusCode);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SettingsStore_GetSnapshot_CachesSanitizedNodes_AndGetStatusScalesTo200Nodes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wink-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SettingsStore(dir);
            store.Update(s =>
            {
                s.Nodes = Enumerable.Range(1, 200).Select(i => new ProxyNode
                {
                    Tag = $"JP-{i:D3}",
                    Type = "tuic",
                    Server = $"jp{i}.secret.example",
                    ServerPort = 443,
                    SupportsUdp = true,
                    Category = "gaming",
                    Region = "日本",
                    Tags = ["全协议UDP"],
                    Outbound = new JsonObject
                    {
                        ["type"] = "tuic",
                        ["tag"] = $"JP-{i:D3}",
                        ["server"] = $"jp{i}.secret.example",
                        ["server_port"] = 443,
                        ["uuid"] = Guid.NewGuid().ToString(),
                        ["password"] = "secret-pass",
                    },
                }).ToList();
                s.SelectedTag = "JP-001";
            });

            var snap1 = store.GetSnapshot();
            var snap2 = store.GetSnapshot();
            Assert.Same(snap1.SanitizedNodes, snap2.SanitizedNodes);
            Assert.Equal(200, snap1.SanitizedNodes.Count);
            Assert.All(snap1.SanitizedNodes, n =>
            {
                Assert.Null(n.Outbound);
                Assert.Null(n.Server);
                Assert.Equal(0, n.ServerPort);
            });

            // Verify hot GetStatus() path with 200 nodes stays fast & avoids cloning node outbound trees
            var runner = new SingBoxRunner("", dir);
            var ctrl = new WinkController(store, runner, new StubGateway());
            _ = ctrl.GetStatus(); // warm-up

            var sw = System.Diagnostics.Stopwatch.StartNew();
            StatusResponse? last = null;
            for (var i = 0; i < 500; i++)
                last = ctrl.GetStatus();
            sw.Stop();

            Assert.NotNull(last);
            Assert.Equal(200, last!.Nodes.Count);
            Assert.Same(snap1.SanitizedNodes, last.Nodes);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"500x GetStatus() took {sw.ElapsedMilliseconds}ms");

            // Updating settings must invalidate cached sanitized nodes immediately
            store.Update(s => s.Nodes.RemoveAt(0));
            var snap3 = store.GetSnapshot();
            Assert.NotSame(snap1.SanitizedNodes, snap3.SanitizedNodes);
            Assert.Equal(199, snap3.SanitizedNodes.Count);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
