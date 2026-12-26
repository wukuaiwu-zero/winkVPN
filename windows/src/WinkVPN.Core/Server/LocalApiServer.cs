using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using WinkVPN.Core.Config;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Server;

/// <summary>
/// Embedded Kestrel LAN HTTP API server (port 17890 by default) for Android App (RemoteClient.kt)
/// and LAN phone browser remote control. Desktop Windows client talks directly to WinkController in-process.
/// </summary>
public sealed class LocalApiServer : IAsyncDisposable
{
    private static readonly HashSet<string> RemoteAllowedPaths = new(StringComparer.Ordinal)
    {
        "/api/status",
        "/api/automation/cancel",
        "/api/automation/download",
        "/api/node/smart-select",
        "/api/boost/start",
        "/api/boost/quick-start",
        "/api/boost/stop",
        "/api/node/select",
        "/api/node/test-delay",
        "/api/node/test-nat",
        "/api/settings",
        "/api/power",
    };

    private readonly WebApplication _app;

    public int ListeningPort { get; private set; }

    private LocalApiServer(WebApplication app)
    {
        _app = app;
    }

    public static async Task<LocalApiServer> StartAsync(WinkController controller, IPAddress listenIp, int port, CancellationToken ct = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(listenIp, port);
        });

        var app = builder.Build();

        // LAN-only & authorization middleware
        app.Use(async (ctx, next) =>
        {
            var remoteIp = NormalizeIp(ctx.Connection.RemoteIpAddress);
            if (remoteIp is null || !IsLanIp(remoteIp))
            {
                await WriteErrorAsync(ctx, 403, "仅允许局域网设备访问");
                return;
            }

            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";

            var path = ctx.Request.Path.Value ?? "/";
            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                var origin = ctx.Request.Headers.Origin.FirstOrDefault();
                if (!string.IsNullOrEmpty(origin))
                {
                    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                        || uri.Scheme != "http"
                        || !string.Equals(uri.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteErrorAsync(ctx, 403, "请求来源不匹配");
                        return;
                    }
                }

                if (!IPAddress.IsLoopback(remoteIp))
                {
                    if (!RemoteAllowedPaths.Contains(path))
                    {
                        await WriteErrorAsync(ctx, 403, "请在电脑端操作");
                        return;
                    }
                    var hostStr = remoteIp.ToString();
                    var trusted = controller.Store.GetSnapshot().Settings.TrustedIps;
                    if (trusted is null || !trusted.Contains(hostStr))
                    {
                        if (path == "/api/status")
                            controller.SetPendingRemoteIp(hostStr);
                        await WriteErrorAsync(ctx, 403, $"请在电脑「手机遥控」中允许此地址 {hostStr}");
                        return;
                    }
                }
            }

            try
            {
                await next();
            }
            catch (WinkApiException ex)
            {
                if (!ctx.Response.HasStarted)
                    await WriteErrorAsync(ctx, ex.StatusCode, ex.Message);
            }
            catch (OperationCanceledException)
            {
                // Client disconnected or timed out
            }
            catch (Exception ex)
            {
                if (!ctx.Response.HasStarted)
                    await WriteErrorAsync(ctx, 500, ex.Message);
            }
        });

        MapRoutes(app, controller);
        await app.StartAsync(ct).ConfigureAwait(false);

        var server = new LocalApiServer(app);
        var bound = app.Urls.FirstOrDefault();
        if (bound is not null && Uri.TryCreate(bound, UriKind.Absolute, out var u))
            server.ListeningPort = u.Port;
        else
            server.ListeningPort = port;
        return server;
    }

    private static void MapRoutes(WebApplication app, WinkController ctrl)
    {
        app.MapGet("/api/status", ctx => WriteJsonAsync(ctx, 200, ctrl.GetStatus()));
        app.MapGet("/api/lan/devices", ctx => WriteJsonAsync(ctx, 200, new { devices = ctrl.GetLanDevices() }));
        app.MapGet("/api/logs", ctx => WriteJsonAsync(ctx, 200, new { logs = ctrl.Runner.Logs }));
        app.MapGet("/api/remote", ctx => WriteJsonAsync(ctx, 200, ctrl.GetRemoteAccess()));

        app.MapPost("/api/remote", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 4096);
            var approve = GetStr(doc, "approve");
            var revoke = GetStr(doc, "revoke");
            await WriteJsonAsync(ctx, 200, ctrl.UpdateRemoteAccess(approve, revoke));
        });

        app.MapPost("/api/sub/update", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 16384);
            var status = await ctrl.UpdateSubscriptionAsync(GetStr(doc, "sub_url"), ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/boost/start", async ctx =>
        {
            await ctrl.StartBoostAsync(ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, ctrl.GetStatus());
        });

        app.MapPost("/api/boost/stop", async ctx =>
        {
            await ctrl.StopBoostAsync();
            await WriteJsonAsync(ctx, 200, ctrl.GetStatus());
        });

        app.MapPost("/api/boost/quick-start", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 16384);
            var tag = GetStr(doc, "tag") ?? "";
            var expected = doc.RootElement.TryGetProperty("expected", out var expEl)
                ? JsonSerializer.Deserialize<QuickConfig>(expEl.GetRawText(), WinkJson.Compact) ?? new QuickConfig()
                : new QuickConfig();
            var status = await ctrl.QuickStartAsync(tag, expected, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/node/select", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 4096);
            var tag = GetStr(doc, "tag")?.Trim() ?? "";
            if (string.IsNullOrEmpty(tag)) throw new WinkApiException(400, "节点名称不能为空");
            var download = GetBool(doc, "download") ?? false;
            var status = await ctrl.SelectPathAsync(tag, download, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/node/preflight", async ctx =>
        {
            var tag = ctx.Request.Query["tag"].ToString();
            var delay = await ctrl.PreflightAsync(tag, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, new { tag, delay_ms = delay });
        });

        app.MapGet("/api/node/test-delay", async ctx =>
        {
            var tag = ctx.Request.Query["tag"].ToString();
            var delay = await ctrl.TestDelayAsync(tag, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, new { tag, delay_ms = delay });
        });

        app.MapPost("/api/node/test-nat", async ctx =>
        {
            var status = await ctrl.TestNatAsync(ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/node/smart-select", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 16384);
            var scene = GetStr(doc, "scene") ?? "";
            var quick = GetBool(doc, "quick") ?? false;
            var tags = new List<string>();
            if (doc.RootElement.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tagsEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) tags.Add(item.GetString() ?? "");
                }
            }
            var res = await ctrl.SmartSelectAsync(scene, tags, quick, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, res);
        });

        app.MapPost("/api/settings", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 32768);
            var root = doc.RootElement;
            var req = new SettingsUpdateRequest
            {
                Mode = GetStr(doc, "mode"),
                HasCustomSwitchIp = root.TryGetProperty("custom_switch_ip", out var cipEl) && cipEl.ValueKind == JsonValueKind.String,
                CustomSwitchIp = root.TryGetProperty("custom_switch_ip", out var cip2) && cip2.ValueKind == JsonValueKind.String ? cip2.GetString() : null,
                ConsoleMac = GetStr(doc, "console_mac"),
                HasDownloadTag = root.TryGetProperty("download_tag", out var dtEl) && dtEl.ValueKind == JsonValueKind.String,
                DownloadTag = root.TryGetProperty("download_tag", out var dt2) && dt2.ValueKind == JsonValueKind.String ? dt2.GetString() : null,
                SplitDownload = GetBool(doc, "split_download"),
                ScenePreset = GetStr(doc, "scene_preset"),
                AutoFailover = GetBool(doc, "auto_failover"),
                HasGame = root.TryGetProperty("game", out var gEl) && gEl.ValueKind == JsonValueKind.String,
                Game = root.TryGetProperty("game", out var g2) && g2.ValueKind == JsonValueKind.String ? g2.GetString() : null,
                Theme = GetStr(doc, "theme"),
            };
            if (root.TryGetProperty("favorites", out var favEl) && favEl.ValueKind == JsonValueKind.Array)
            {
                req.Favorites = favEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            }

            var isLocal = IsLoopback(ctx);
            var status = await ctrl.UpdateSettingsAsync(req, isLocal, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/automation", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 2048);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is not ("stop_idle" or "on_connect"))
                    throw new WinkApiException(400, "无效的自动化设置");
            }
            var next = new AutomationSettings
            {
                StopIdle = GetBool(doc, "stop_idle") ?? false,
                OnConnect = GetBool(doc, "on_connect") ?? false,
            };
            var status = await ctrl.ConfigureAutomationAsync(next, IsLoopback(ctx), ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/automation/download", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 1024);
            var startedAt = GetLong(doc, "started_at") ?? 0;
            var arm = GetBool(doc, "arm") ?? false;
            var notified = GetBool(doc, "notified") ?? false;
            var left = await ctrl.WatchDownloadAsync(startedAt, arm, notified, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, new { idle_seconds = left });
        });

        app.MapPost("/api/automation/cancel", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 1024);
            var startedAt = GetLong(doc, "started_at") ?? 0;
            var status = await ctrl.CancelIdleAsync(startedAt, ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, status);
        });

        app.MapPost("/api/diagnosis/check", async ctx =>
        {
            var res = await ctrl.DiagnoseAsync(repair: false, IsLoopback(ctx), ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, res);
        });

        app.MapPost("/api/diagnosis/firewall", async ctx =>
        {
            if (ctx.Request.ContentType is null || !ctx.Request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                throw new WinkApiException(403, "请从本机控制台开启加速后修复");
            var res = await ctrl.DiagnoseAsync(repair: true, IsLoopback(ctx), ctx.RequestAborted);
            await WriteJsonAsync(ctx, 200, res);
        });

        app.MapPost("/api/autostart", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 1024);
            var enabled = GetBool(doc, "enabled") ?? false;
            await WriteJsonAsync(ctx, 200, ctrl.SetAutoStart(enabled));
        });

        app.MapPost("/api/elevate", async ctx =>
        {
            ctrl.ElevateAndRestart();
            await WriteJsonAsync(ctx, 200, new { ok = true });
        });

        app.MapPost("/api/exit", async ctx =>
        {
            if (!IsLoopback(ctx))
                throw new WinkApiException(403, "仅允许本机控制台退出后台进程");
            await ctrl.ShutdownAsync();
            await WriteJsonAsync(ctx, 200, new { ok = true });
            _ = Task.Run(async () =>
            {
                await Task.Delay(120);
                ctrl.TriggerExit();
            });
        });

        app.MapPost("/api/power", async ctx =>
        {
            using var doc = await ReadJsonDocAsync(ctx, 1024);
            var action = GetStr(doc, "action") ?? "";
            if (action == "stop-and-sleep")
            {
                var startedAt = GetLong(doc, "started_at");
                if (startedAt is null) throw new WinkApiException(400, "缺少待停止的加速会话");
                await ctrl.StopAndSleepAsync(startedAt.Value, ctx.RequestAborted);
            }
            else
            {
                ctrl.PowerControl(action);
            }
            await WriteJsonAsync(ctx, 200, new { ok = true });
        });

        // Lightweight LAN phone browser remote landing page (Desktop Windows UI is 100% Native WPF)
        app.MapGet("/", async ctx =>
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(MobileRemotePageHtml);
        });
    }

    private static bool IsLoopback(HttpContext ctx)
    {
        var ip = NormalizeIp(ctx.Connection.RemoteIpAddress);
        return ip is not null && IPAddress.IsLoopback(ip);
    }

    private static IPAddress? NormalizeIp(IPAddress? ip)
    {
        if (ip is null) return null;
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    private static bool IsLanIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (GatewayConfigBuilder.IsPrivateIPv4(ip)) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            return false;
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
    }

    private static async Task<JsonDocument> ReadJsonDocAsync(HttpContext ctx, int maxBytes)
    {
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int read;
        while ((read = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted)) > 0)
        {
            if (ms.Length + read > maxBytes) throw new WinkApiException(400, "请求体过大");
            ms.Write(buf, 0, read);
        }
        if (ms.Length == 0) return JsonDocument.Parse("{}");
        try
        {
            return JsonDocument.Parse(ms.ToArray());
        }
        catch
        {
            throw new WinkApiException(400, "请求参数格式错误");
        }
    }

    private static string? GetStr(JsonDocument doc, string name) =>
        doc.RootElement.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool? GetBool(JsonDocument doc, string name) =>
        doc.RootElement.TryGetProperty(name, out var el) && (el.ValueKind is JsonValueKind.True or JsonValueKind.False) ? el.GetBoolean() : null;

    private static long? GetLong(JsonDocument doc, string name) =>
        doc.RootElement.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : null;

    private static Task WriteJsonAsync(HttpContext ctx, int code, object payload)
    {
        ctx.Response.StatusCode = code;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return JsonSerializer.SerializeAsync(ctx.Response.Body, payload, WinkJson.Compact, ctx.RequestAborted);
    }

    private static Task WriteErrorAsync(HttpContext ctx, int code, string msg) =>
        WriteJsonAsync(ctx, code, new { error = msg });

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _app.StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    private const string MobileRemotePageHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>WinkVPN 手机遥控</title>
<style>
body{margin:0;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",sans-serif;background:#0a101c;color:#f0f6ff;padding:16px}
.card{background:#121d2c;border:1px solid #243344;border-radius:16px;padding:16px;margin-bottom:12px}
h1{font-size:20px;margin:0 0 8px;color:#5be6c8}
.meta{color:#9dacc1;font-size:13px;line-height:1.6}
.row{display:flex;gap:8px;flex-wrap:wrap;margin-top:12px}
button,select{font:inherit;border-radius:12px;border:1px solid #2c4157;padding:10px 14px;background:#19283c;color:#f0f6ff}
button.primary{background:#5be6c8;color:#052f31;border:none;font-weight:700;flex:1}
button.danger{background:#3a1d28;border-color:#7d3348;color:#ff978e}
select{width:100%;margin-top:10px}
#msg{font-size:13px;color:#ff978e;margin-top:8px;min-height:18px}
</style>
</head>
<body>
<div class="card">
  <h1>WinkVPN 手机遥控</h1>
  <div id="state" class="meta">正在连接电脑端…</div>
  <div id="rates" class="meta"></div>
  <select id="nodeSel"></select>
  <div class="row">
    <button id="toggleBtn" class="primary" disabled>加载中</button>
    <button id="natBtn">测 UDP</button>
  </div>
  <div id="msg"></div>
</div>
<div class="card">
  <div class="meta">电脑电源控制</div>
  <div class="row">
    <button onclick="pwr('sleep')">休眠</button>
    <button class="danger" onclick="pwr('shutdown')">60秒后关机</button>
    <button onclick="pwr('cancel-shutdown')">取消关机</button>
  </div>
</div>
<script>
let cur=null;
const $=id=>document.getElementById(id);
const fmt=b=>b>=1048576?(b/1048576).toFixed(2)+' MB/s':b>=1024?(b/1024).toFixed(0)+' KB/s':b+' B/s';
async function call(p,body){
  const r=await fetch('/api/'+p,body!==undefined?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{});
  const d=await r.json().catch(()=>({}));
  if(!r.ok)throw new Error(d.error||'请求失败 '+r.status);
  return d;
}
function render(s){
  cur=s;
  $('msg').textContent='';
  const modeMap={console_only:'主机网关 · 仅加速主机',download_proxy:'轻量下载',global_rule:'全局分流'};
  $('state').textContent=(s.running?'加速运行中':'未加速')+' · '+(modeMap[s.mode]||s.mode)+' · 主机 '+(s.net?.suggested_ns_ip||'—');
  const c=s.console;
  $('rates').textContent=s.running?('主机下行 '+fmt(c?.down_bps||0)+' · 上行 '+fmt(c?.up_bps||0)+(s.health?.rtt_ms?' · RTT '+s.health.rtt_ms+'ms':'')):'点击下方按钮启动或切换线路';
  const sel=$('nodeSel');
  const nodes=s.nodes||[];
  const sig=nodes.map(n=>n.tag+'\x1f'+n.region).join('\x1e');
  if(sel.dataset.sig!==sig){
    sel.textContent='';
    for(const n of nodes){
      const opt=document.createElement('option');
      opt.value=n.tag;
      opt.textContent=n.tag+' ('+n.region+')';
      sel.appendChild(opt);
    }
    sel.dataset.sig=sig;
  }
  sel.value=s.selected_tag||'';
  $('toggleBtn').disabled=false;
  $('toggleBtn').textContent=s.running?'停止加速':'开启加速';
}
async function poll(){try{render(await call('status'));}catch(e){$('msg').textContent=e.message;}}
$('toggleBtn').onclick=async()=>{try{render(await call(cur?.running?'boost/stop':'boost/start',{}));}catch(e){$('msg').textContent=e.message;}};
$('nodeSel').onchange=async()=>{try{render(await call('node/select',{tag:$('nodeSel').value}));}catch(e){$('msg').textContent=e.message;}};
$('natBtn').onclick=async()=>{try{const s=await call('node/test-nat',{});render(s);$('msg').textContent=s.nat?(s.nat.label+' · '+s.nat.detail):'';}catch(e){$('msg').textContent=e.message;}};
async function pwr(a){
  if(a!=='cancel-shutdown'&&!confirm('确认执行电源操作？'))return;
  try{
    if(a==='sleep'&&cur?.running&&cur.started_at){await call('power',{action:'stop-and-sleep',started_at:cur.started_at});}
    else{await call('power',{action:a});}
    $('msg').textContent='已发送指令';
  }catch(e){$('msg').textContent=e.message;}
}
poll();setInterval(poll,2000);
</script>
</body>
</html>
""";
}
