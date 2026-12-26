using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinkVPN.Core.Models;
using YamlDotNet.Serialization;

namespace WinkVPN.Core.Sub;

public static class SubParser
{
    private static readonly HashSet<string> SkippedSingBoxTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "selector", "urltest", "direct", "block", "dns",
    };

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder().Build();

    public static async Task<FetchResult> FetchAndParseAsync(string subUrl, CancellationToken ct = default, HttpClient? httpClient = null)
    {
        subUrl = (subUrl ?? "").Trim();
        if (string.IsNullOrEmpty(subUrl))
            throw new InvalidOperationException("订阅链接不能为空");

        using var ownedClient = httpClient is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(20) } : null;
        var client = httpClient ?? ownedClient!;

        byte[]? body1 = null;
        Exception? err1 = null;
        try
        {
            body1 = await FetchWithUaAsync(client, subUrl, "sing-box/1.12.0", ct).ConfigureAwait(false);
            if (TryParseSingBoxJson(body1, out var nodes1))
                return new FetchResult { Format = "sing-box", Nodes = nodes1 };
            if (TryParseClashYaml(body1, out var clash1))
                return new FetchResult { Format = "clash", Nodes = clash1 };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            err1 = ex;
        }

        byte[] body2;
        try
        {
            body2 = await FetchWithUaAsync(client, subUrl, "clash.meta/1.18.0", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"拉取订阅失败: {(err1 ?? ex).Message}", ex);
        }

        if (TryParseSingBoxJson(body2, out var nodes2))
            return new FetchResult { Format = "sing-box", Nodes = nodes2 };
        if (TryParseClashYaml(body2, out var clash2))
            return new FetchResult { Format = "clash", Nodes = clash2 };

        throw new InvalidOperationException("未能从订阅内容解析出有效节点（支持 sing-box JSON 与 Clash/Mihomo YAML）");
    }

    private static async Task<byte[]> FetchWithUaAsync(HttpClient client, string url, string ua, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", ua);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");

        const int maxBytes = 8 * 1024 * 1024;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, maxBytes - (int)ms.Length)), ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, read);
            if (ms.Length >= maxBytes) break;
        }
        return ms.ToArray();
    }

    public static bool TryParseSingBoxJson(byte[] raw, out List<ProxyNode> nodes)
    {
        try
        {
            nodes = ParseSingBoxJson(raw);
            return nodes.Count > 0;
        }
        catch
        {
            nodes = [];
            return false;
        }
    }

    public static List<ProxyNode> ParseSingBoxJson(byte[] raw)
    {
        var root = JsonNode.Parse(raw)?.AsObject()
            ?? throw new InvalidOperationException("invalid sing-box JSON");

        if (root["outbounds"] is not JsonArray outbounds || outbounds.Count == 0)
            throw new InvalidOperationException("no outbounds in sing-box JSON");

        var nodes = new List<ProxyNode>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in outbounds)
        {
            if (item is not JsonObject ob) continue;
            var typ = ob["type"]?.GetValue<string>() ?? "";
            var tag = ob["tag"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(typ) || string.IsNullOrEmpty(tag) || SkippedSingBoxTypes.Contains(typ))
                continue;

            var clean = SanitizeSingBoxOutbound(ob);
            tag = EnsureUniqueTag(tag, seen);
            clean["tag"] = tag;
            nodes.Add(BuildNodeMeta(tag, clean));
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException("no usable proxy outbounds in sing-box JSON");
        return nodes;
    }

    private static JsonObject SanitizeSingBoxOutbound(JsonObject ob)
    {
        var clone = ob.DeepClone().AsObject();
        if (clone["domain_strategy"] is JsonValue ds && ds.TryGetValue<string>(out var s) && string.IsNullOrEmpty(s))
            clone.Remove("domain_strategy");
        if (clone["type"]?.GetValue<string>() == "socks5")
        {
            clone["type"] = "socks";
            clone["version"] = "5";
        }
        return clone;
    }

    public static bool TryParseClashYaml(byte[] raw, out List<ProxyNode> nodes)
    {
        try
        {
            nodes = ParseClashYaml(raw);
            return nodes.Count > 0;
        }
        catch
        {
            nodes = [];
            return false;
        }
    }

    public static List<ProxyNode> ParseClashYaml(byte[] raw)
    {
        var proxies = ExtractClashProxies(Encoding.UTF8.GetString(raw));
        if (proxies is null || proxies.Count == 0)
        {
            if (TryDecodeBase64Flexible(Encoding.UTF8.GetString(raw).Trim(), out var decoded))
                proxies = ExtractClashProxies(Encoding.UTF8.GetString(decoded));
        }

        if (proxies is null || proxies.Count == 0)
            throw new InvalidOperationException("no proxies in Clash YAML");

        var nodes = new List<ProxyNode>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in proxies)
        {
            if (!TryConvertClashProxy(p, out var ob, out var tag))
                continue;

            tag = EnsureUniqueTag(tag, seen);
            ob["tag"] = tag;
            var node = BuildNodeMeta(tag, ob);
            if (p.TryGetValue("udp", out var udpVal) && !BoolVal(udpVal))
            {
                node.SupportsUdp = false;
                node.Category = "download";
                node.Tags = ["仅TCP下载"];
            }
            nodes.Add(node);
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException("no supported proxy types in Clash YAML");
        return nodes;
    }

    private static List<Dictionary<string, object?>>? ExtractClashProxies(string yamlText)
    {
        try
        {
            var doc = YamlDeserializer.Deserialize<object>(yamlText);
            if (doc is not IDictionary<object, object> root) return null;
            object? proxiesObj = null;
            foreach (var kv in root)
            {
                if (string.Equals(kv.Key?.ToString(), "proxies", StringComparison.OrdinalIgnoreCase))
                {
                    proxiesObj = kv.Value;
                    break;
                }
            }
            if (proxiesObj is not IList<object> list) return null;

            var result = new List<Dictionary<string, object?>>();
            foreach (var entry in list)
            {
                if (entry is IDictionary<object, object> dict)
                    result.Add(NormalizeDict(dict));
            }
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, object?> NormalizeDict(IDictionary<object, object> src)
    {
        var dst = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in src)
        {
            var key = kv.Key?.ToString();
            if (string.IsNullOrEmpty(key)) continue;
            dst[key] = kv.Value is IDictionary<object, object> nested ? NormalizeDict(nested) : kv.Value;
        }
        return dst;
    }

    private static readonly HashSet<string> ReservedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "proxy", "direct", "download_proxy", "block", "dns-out",
    };

    private static bool TryDecodeBase64Flexible(string s, out byte[] decoded)
    {
        decoded = [];
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Replace("\r", "").Replace("\n", "").Replace('-', '+').Replace('_', '/').Trim();
        var mod = s.Length % 4;
        if (mod > 0) s = s.PadRight(s.Length + (4 - mod), '=');
        try
        {
            decoded = Convert.FromBase64String(s);
            return decoded.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryConvertClashProxy(Dictionary<string, object?> p, out JsonObject ob, out string name)
    {
        ob = new JsonObject();
        name = StrVal(Get(p, "name"));
        var typ = StrVal(Get(p, "type")).ToLowerInvariant();
        var server = StrVal(Get(p, "server"));
        var port = IntVal(Get(p, "port"));
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(typ) || string.IsNullOrEmpty(server) || port <= 0)
            return false;

        ob["tag"] = name;
        ob["server"] = server;
        ob["server_port"] = port;

        switch (typ)
        {
            case "http":
                ob["type"] = "http";
                SetNonEmpty(ob, "username", StrVal(Get(p, "username")));
                SetNonEmpty(ob, "password", StrVal(Get(p, "password")));
                if (BuildClashTls(p, false) is { } httpTls) ob["tls"] = httpTls;
                return true;

            case "socks5":
            case "socks":
                if (BoolVal(Get(p, "tls"))) return false;
                ob["type"] = "socks";
                ob["version"] = "5";
                SetNonEmpty(ob, "username", StrVal(Get(p, "username")));
                SetNonEmpty(ob, "password", StrVal(Get(p, "password")));
                return true;

            case "ss":
            case "shadowsocks":
                var method = StrVal(Get(p, "cipher"));
                if (string.IsNullOrEmpty(method)) return false;
                ob["type"] = "shadowsocks";
                ob["method"] = method;
                ob["password"] = StrVal(Get(p, "password"));
                return true;

            case "trojan":
                ob["type"] = "trojan";
                ob["password"] = StrVal(Get(p, "password"));
                if (BuildClashTls(p, true) is { } trTls) ob["tls"] = trTls;
                if (BuildClashTransport(p) is { } trNet) ob["transport"] = trNet;
                return true;

            case "vless":
                ob["type"] = "vless";
                ob["uuid"] = StrVal(Get(p, "uuid"));
                SetNonEmpty(ob, "flow", StrVal(Get(p, "flow")));
                if (BuildClashTls(p, BoolVal(Get(p, "tls"))) is { } vlTls) ob["tls"] = vlTls;
                if (BuildClashTransport(p) is { } vlNet) ob["transport"] = vlNet;
                return true;

            case "vmess":
                ob["type"] = "vmess";
                ob["uuid"] = StrVal(Get(p, "uuid"));
                var cipher = StrVal(Get(p, "cipher"));
                ob["security"] = string.IsNullOrEmpty(cipher) ? "auto" : cipher;
                ob["alter_id"] = IntVal(Get(p, "alterId"));
                if (BuildClashTls(p, BoolVal(Get(p, "tls"))) is { } vmTls) ob["tls"] = vmTls;
                if (BuildClashTransport(p) is { } vmNet) ob["transport"] = vmNet;
                return true;

            case "hysteria2":
            case "hy2":
                ob["type"] = "hysteria2";
                var pw = StrVal(Get(p, "password"));
                if (string.IsNullOrEmpty(pw)) pw = StrVal(Get(p, "auth"));
                ob["password"] = pw;
                if (BandwidthMbpsVal(Get(p, "up")) is > 0 and var up) ob["up_mbps"] = up;
                if (BandwidthMbpsVal(Get(p, "down")) is > 0 and var down) ob["down_mbps"] = down;
                var obfs = StrVal(Get(p, "obfs"));
                if (!string.IsNullOrEmpty(obfs))
                {
                    ob["obfs"] = new JsonObject
                    {
                        ["type"] = obfs,
                        ["password"] = StrVal(Get(p, "obfs-password")),
                    };
                }
                if (BuildClashTls(p, true) is { } hyTls) ob["tls"] = hyTls;
                return true;

            case "tuic":
                ob["type"] = "tuic";
                ob["uuid"] = StrVal(Get(p, "uuid"));
                ob["password"] = StrVal(Get(p, "password"));
                SetNonEmpty(ob, "congestion_control", StrVal(Get(p, "congestion-controller")));
                SetNonEmpty(ob, "udp_relay_mode", StrVal(Get(p, "udp-relay-mode")));
                if (BuildClashTls(p, true) is { } tuicTls) ob["tls"] = tuicTls;
                return true;

            default:
                return false;
        }
    }

    private static JsonObject? BuildClashTls(Dictionary<string, object?> p, bool forceEnabled)
    {
        var enabled = forceEnabled || BoolVal(Get(p, "tls"));
        var ro = DictVal(Get(p, "reality-opts"));
        if (!enabled && (ro is null || ro.Count == 0)) return null;

        var tls = new JsonObject { ["enabled"] = true };
        var sni = StrVal(Get(p, "sni"));
        if (string.IsNullOrEmpty(sni)) sni = StrVal(Get(p, "servername"));
        SetNonEmpty(tls, "server_name", sni);

        if (BoolVal(Get(p, "skip-cert-verify"))) tls["insecure"] = true;

        var alpn = SliceStrVal(Get(p, "alpn"));
        if (alpn.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var a in alpn) arr.Add(a);
            tls["alpn"] = arr;
        }

        var fp = StrVal(Get(p, "client-fingerprint"));
        if (!string.IsNullOrEmpty(fp))
        {
            tls["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = fp,
            };
        }

        if (ro is { Count: > 0 })
        {
            var reality = new JsonObject { ["enabled"] = true };
            SetNonEmpty(reality, "public_key", StrVal(Get(ro, "public-key")));
            SetNonEmpty(reality, "short_id", StrVal(Get(ro, "short-id")));
            tls["reality"] = reality;
        }

        return tls;
    }

    private static JsonObject? BuildClashTransport(Dictionary<string, object?> p)
    {
        var net = StrVal(Get(p, "network")).ToLowerInvariant();
        if (net == "ws")
        {
            var wsOpts = DictVal(Get(p, "ws-opts"));
            var tr = new JsonObject { ["type"] = "ws" };
            if (wsOpts is not null)
            {
                SetNonEmpty(tr, "path", StrVal(Get(wsOpts, "path")));
                var headers = DictVal(Get(wsOpts, "headers"));
                if (headers is { Count: > 0 })
                {
                    var hObj = new JsonObject();
                    foreach (var kv in headers) hObj[kv.Key] = StrVal(kv.Value);
                    tr["headers"] = hObj;
                }
            }
            return tr;
        }
        if (net == "grpc")
        {
            var grpcOpts = DictVal(Get(p, "grpc-opts"));
            var tr = new JsonObject { ["type"] = "grpc" };
            if (grpcOpts is not null)
                SetNonEmpty(tr, "service_name", StrVal(Get(grpcOpts, "grpc-service-name")));
            return tr;
        }
        return null;
    }

    public static ProxyNode BuildNodeMeta(string tag, JsonObject ob)
    {
        var typ = JsonStr(ob["type"]);
        var server = JsonStr(ob["server"]);
        var port = JsonInt(ob["server_port"]);

        var supportsUdp = typ switch
        {
            "tuic" or "hysteria2" or "vless" or "trojan" or "shadowsocks" or "vmess" or "wireguard" => true,
            "socks" => true,
            "http" => false,
            _ => false,
        };

        if (JsonStr(ob["network"]) == "tcp" || (typ == "socks" && JsonStr(ob["version"]).StartsWith('4')))
            supportsUdp = false;

        var category = supportsUdp && typ != "socks" ? "gaming" : "download";
        var tags = new List<string>();
        if (supportsUdp)
            tags.Add(typ == "socks" ? "SOCKS5" : "全协议UDP");
        else
            tags.Add("仅TCP下载");

        var upper = tag.ToUpperInvariant();
        if (upper.Contains("[CM]") || upper.Contains("移动"))
            tags.Add("移动优化");

        return new ProxyNode
        {
            Tag = tag,
            Type = typ,
            Server = server,
            ServerPort = port,
            SupportsUdp = supportsUdp,
            Category = category,
            Region = DetectRegion(tag),
            Tags = tags,
            Outbound = ob,
        };
    }

    public static string DetectRegion(string tag)
    {
        if (tag.Contains("日本") || tag.Contains("JP") || tag.Contains("东京") || tag.Contains("大阪")) return "日本";
        if (tag.Contains("香港") || tag.Contains("HK")) return "香港";
        if (tag.Contains("新加坡") || tag.Contains("SG") || tag.Contains("狮城")) return "新加坡";
        if (tag.Contains("台湾") || tag.Contains("TW")) return "台湾";
        if (tag.Contains("韩") || tag.Contains("KR")) return "韩国";
        if (tag.Contains("美") || tag.Contains("US") || tag.Contains("硅谷") || tag.Contains("洛杉矶") || tag.Contains("西雅图") || tag.Contains("圣何塞")) return "美国";
        if (tag.Contains("英") || tag.Contains("德") || tag.Contains("法")) return "欧洲";
        if (tag.Contains("泰") || tag.Contains("印") || tag.Contains("马来")) return "东南亚";
        return "其他";
    }

    private static string EnsureUniqueTag(string tag, Dictionary<string, int> seen)
    {
        var baseTag = ReservedTags.Contains(tag) ? $"{tag}-node" : tag;
        if (!seen.ContainsKey(baseTag))
        {
            seen[baseTag] = 1;
            return baseTag;
        }

        var count = seen[baseTag];
        while (true)
        {
            count++;
            var candidate = $"{baseTag} #{count}";
            if (!seen.ContainsKey(candidate))
            {
                seen[baseTag] = count;
                seen[candidate] = 1;
                return candidate;
            }
        }
    }

    private static int BandwidthMbpsVal(object? v)
    {
        if (v is null) return 0;
        var direct = IntVal(v);
        if (direct > 0) return direct;
        var s = StrVal(v);
        var i = 0;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        return i > 0 && int.TryParse(s[..i], out var n) ? n : 0;
    }

    private static object? Get(Dictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) ? v : null;

    private static void SetNonEmpty(JsonObject obj, string key, string value)
    {
        if (!string.IsNullOrEmpty(value)) obj[key] = value;
    }

    private static string StrVal(object? v) => v?.ToString()?.Trim() ?? "";

    private static int IntVal(object? v) => v switch
    {
        int i => i,
        long l => (int)l,
        double d => (int)d,
        string s when int.TryParse(s.Trim(), out var n) => n,
        _ => 0,
    };

    private static bool BoolVal(object? v) => v switch
    {
        bool b => b,
        string s => s.Trim().Equals("true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static Dictionary<string, object?>? DictVal(object? v) => v switch
    {
        Dictionary<string, object?> d => d,
        IDictionary<object, object> d => NormalizeDict(d),
        _ => null,
    };

    private static List<string> SliceStrVal(object? v)
    {
        var result = new List<string>();
        if (v is IList<object> list)
        {
            foreach (var item in list)
            {
                var s = StrVal(item);
                if (!string.IsNullOrEmpty(s)) result.Add(s);
            }
        }
        return result;
    }

    private static string JsonStr(JsonNode? node)
    {
        if (node is null) return "";
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s.Trim();
            return v.ToString().Trim();
        }
        return "";
    }

    private static int JsonInt(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return (int)l;
            if (v.TryGetValue<double>(out var d)) return (int)d;
            if (v.TryGetValue<string>(out var s) && int.TryParse(s.Trim(), out var p)) return p;
        }
        return 0;
    }
}
