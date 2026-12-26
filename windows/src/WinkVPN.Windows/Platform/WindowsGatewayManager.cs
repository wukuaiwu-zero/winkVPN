using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using WinkVPN.Core.Gateway;
using WinkVPN.Core.Models;

namespace WinkVPN.Windows.Platform;

public sealed class WindowsGatewayManager : IGatewayManager, IDisposable
{
    private static readonly Lazy<bool> CachedIsAdmin = new(() =>
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    });

    private readonly object _lock = new();
    private readonly object _lanCacheLock = new();
    private readonly object _leishenLock = new();
    private ulong _enabledLanLuid;
    private List<SavedRoute> _tunRoutes = [];
    private GatewayJournal? _record;
    private string _statePath = "";
    private string _corePath = "";

    private NetInfo? _lanCache;
    private DateTimeOffset _lanCacheAt = DateTimeOffset.MinValue;
    private List<string> _leishenDirs = [];
    private DateTimeOffset _leishenScannedAt = DateTimeOffset.MinValue;

    public WindowsGatewayManager()
    {
        try
        {
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        }
        catch { }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => InvalidateLanCache();

    public void Dispose()
    {
        try
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        }
        catch { }
    }

    private void InvalidateLanCache()
    {
        lock (_lanCacheLock)
        {
            _lanCache = null;
            _lanCacheAt = DateTimeOffset.MinValue;
        }
    }

    public bool IsAdmin => CachedIsAdmin.Value;

    public bool SupportsTun => true;

    public string Recover(string dataDir, string corePath)
    {
        lock (_lock)
        {
            _statePath = Path.Combine(dataDir, "gateway-state.json");
            _corePath = corePath;
            if (!File.Exists(_statePath)) return "";

            GatewayJournal? j;
            try
            {
                var bytes = File.ReadAllBytes(_statePath);
                if (bytes.Length > 256 * 1024)
                    return "上次网关记录无法验证，已保留现场。请检查 gateway-state.json。";
                j = JsonSerializer.Deserialize<GatewayJournal>(bytes);
            }
            catch
            {
                return "上次网关记录无法验证，已保留现场。请检查 gateway-state.json。";
            }

            if (j is null || !j.IsValid())
                return "上次网关记录无法验证，已保留现场。请检查 gateway-state.json。";

            if (!NoOwnerOrCoreRunning(j.Owner))
                return "检测到可能仍在使用的网关，已跳过恢复。请关闭相关内核后重新启动。";

            if (!IsAdmin)
                return "发现上次网关未正常退出，请以管理员身份重启以恢复网络。";

            if (!j.ForwardingBefore)
            {
                var nic = FindInterfaceByIndex(j.Index);
                var row = new NativeMethods.MIB_IPINTERFACE_ROW { Family = NativeMethods.AF_INET, InterfaceLuid = j.Luid };
                if (NativeMethods.GetIpInterfaceEntry(ref row) != 0 || !j.Matches(nic, row))
                    return "上次物理网卡身份已变化，未自动修改转发。请接回原网卡后重启。";
                if (row.ForwardingEnabled != 0 && !j.SharingBefore && IsSharingEnabled())
                    return "共享服务正在运行，无法确认网卡转发归属。请核对共享设置后重启。";
                _enabledLanLuid = j.Luid;
            }

            _record = j;
            _tunRoutes = j.Routes;
            try
            {
                CleanupLocked();
                return "上次网关未正常退出，已核对并清理本程序留下的网络设置。";
            }
            catch (Exception ex)
            {
                return $"上次网关恢复未完成，请查看日志。{ex.Message}";
            }
        }
    }

    public NetInfo InspectLan()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lanCacheLock)
        {
            if (_lanCache is not null && (now - _lanCacheAt) < TimeSpan.FromSeconds(2))
                return _lanCache.Clone();
        }

        var fresh = InspectLanUncached();
        lock (_lanCacheLock)
        {
            _lanCache = fresh.Clone();
            _lanCacheAt = DateTimeOffset.UtcNow;
        }
        return fresh;
    }

    private NetInfo InspectLanUncached()
    {
        var isAdmin = IsAdmin;
        var bestIdx = GetBestInterfaceIndex();
        var routers = GetLanRouters();

        NetInfo? fallback = null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var lower = nic.Name.ToLowerInvariant();
            var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
            if (macBytes.Length == 0 || nic.NetworkInterfaceType == NetworkInterfaceType.Ppp
                || lower.Contains("winktun") || lower.Contains("vmware")
                || lower.Contains("virtualbox") || lower.Contains("vethernet"))
                continue;

            var ipProps = nic.GetIPProperties();
            var ifIdxOpt = TryGetIPv4Index(nic);
            if (ifIdxOpt is null) continue;
            var ifIdx = ifIdxOpt.Value;

            foreach (var uni in ipProps.UnicastAddresses)
            {
                if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null) continue;
                var bytes = uni.Address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254) continue; // link-local

                var ipStr = uni.Address.ToString();
                var maskStr = uni.IPv4Mask.ToString();
                routers.TryGetValue(ifIdx, out var gwIp);
                gwIp ??= "";
                if (!string.IsNullOrEmpty(gwIp) && !SameSubnet(uni.Address, uni.IPv4Mask, gwIp))
                    continue;

                var cand = new NetInfo
                {
                    InterfaceName = nic.Name,
                    InterfaceIndex = ifIdx,
                    PcIp = ipStr,
                    SubnetMask = maskStr,
                    RouterGateway = gwIp,
                    Mac = string.Join(':', macBytes.Select(b => b.ToString("X2"))),
                    SuggestedNsIp = GatewayHelpers.SuggestSwitchIp(ipStr, maskStr, gwIp),
                    IsAdmin = isAdmin,
                    Platform = "windows",
                };

                if (bestIdx > 0 && ifIdx == bestIdx)
                    return cand;
                if (fallback is null || (string.IsNullOrEmpty(fallback.RouterGateway) && !string.IsNullOrEmpty(gwIp)))
                    fallback = cand;
            }
        }

        if (fallback is not null) return fallback;
        throw new InvalidOperationException("未检测到可用局域网网卡");
    }

    public LinkStatus InspectLink(NetInfo info, bool checkTun)
    {
        var link = new LinkStatus
        {
            AddressValid = GatewayHelpers.ValidSwitchIp(info.SuggestedNsIp, info),
        };

        // Single Win32 adapter enumeration per InspectLink call (previously enumerated up to 3x)
        var nics = NetworkInterface.GetAllNetworkInterfaces();
        var best = GetBestInterfaceIndex();
        NetworkInterface? lanNic = null;
        NetworkInterface? tunNic = null;
        NetworkInterface? bestNic = null;
        var tunIdx = 0;

        foreach (var candidate in nics)
        {
            if (checkTun && tunNic is null && candidate.Name == "WinkTun")
            {
                tunNic = candidate;
                if (candidate.OperationalStatus == OperationalStatus.Up)
                    tunIdx = TryGetIPv4Index(candidate) ?? 0;
            }

            if (lanNic is not null && (best <= 0 || bestNic is not null))
                continue;

            var idx = TryGetIPv4Index(candidate);
            if (idx is null) continue;

            if (lanNic is null && idx.Value == info.InterfaceIndex) lanNic = candidate;
            if (best > 0 && bestNic is null && idx.Value == best) bestNic = candidate;
        }

        if (lanNic is not null && lanNic.Name == info.InterfaceName && lanNic.OperationalStatus == OperationalStatus.Up)
        {
            foreach (var uni in lanNic.GetIPProperties().UnicastAddresses)
            {
                if (uni.Address.AddressFamily == AddressFamily.InterNetwork
                    && uni.Address.ToString() == info.PcIp
                    && uni.IPv4Mask?.ToString() == info.SubnetMask)
                {
                    link.LanReady = true;
                    break;
                }
            }
        }

        link.LanForwarding = ReadForwarding(info.InterfaceIndex);
        if (checkTun)
        {
            link.TunForwarding = tunIdx > 0 && ReadForwarding(tunIdx) == true;
        }

        if (best > 0 && bestNic is not null)
        {
            link.RouteInterface = bestNic.Name;
            if ((checkTun && bestNic.Name != "WinkTun") || (!checkTun && best != info.InterfaceIndex))
                link.OtherRoute = bestNic.Name;
        }

        return link;
    }

    public HostSignals InspectHost(NetInfo info, bool running)
    {
        var h = new HostSignals { Ics = IsSharingEnabled() };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var name = p.ProcessName.ToLowerInvariant();
                    switch (name)
                    {
                        case "leishensdk":
                            h.Sdk = true;
                            seen.Add("雷神");
                            break;
                        case "leigod":
                            seen.Add("雷神");
                            break;
                        case "clash" or "flclash" or "flclashcore" or "clash-verge" or "clash-meta" or "clash-win64":
                            seen.Add("Clash");
                            break;
                        case "mihomo" or "verge-mihomo":
                            seen.Add("Mihomo");
                            break;
                        case "v2ray" or "v2rayn":
                            seen.Add("v2ray");
                            break;
                        case "uu" or "uuaccelerator":
                            seen.Add("UU");
                            break;
                        case "zhiyou2.5":
                            seen.Add("知游");
                            break;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        h.ActiveConsole = h.Sdk && HasActiveLeishenConsole();
        if (h.ActiveConsole) seen.Remove("雷神");
        h.Clients = seen.OrderBy(x => x, StringComparer.Ordinal).ToList();

        if (!running && !string.IsNullOrEmpty(info.PcIp))
            h.DnsBusy = GatewayHelpers.ProbeDnsBind(info.PcIp) is not null;

        var best = GetBestInterfaceIndex();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.Name == "WinkTun")
            {
                h.OwnTun = true;
                continue;
            }
            var idx = TryGetIPv4Index(nic) ?? 0;
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || idx == info.InterfaceIndex)
                continue;
            var lower = nic.Name.ToLowerInvariant();
            if (lower.Contains("tun") || lower.Contains("clash") || lower.Contains("mihomo")
                || nic.NetworkInterfaceType == NetworkInterfaceType.Ppp
                || (idx == best && nic.GetPhysicalAddress().GetAddressBytes().Length == 0))
            {
                if (string.IsNullOrEmpty(h.Tunnel) || idx == best)
                    h.Tunnel = nic.Name;
            }
        }

        return h;
    }

    public unsafe List<LanDevice> GetDevices(NetInfo info, string selectedIp, string rememberedMac)
    {
        var code = NativeMethods.GetIpNetTable2(NativeMethods.AF_INET, out var tablePtr);
        if (code != 0) throw new InvalidOperationException($"读取邻居表失败 (code={code})");
        if (tablePtr == IntPtr.Zero) return [];

        try
        {
            var count = (uint)Marshal.ReadInt32(tablePtr);
            var firstPtr = IntPtr.Add(tablePtr, 8);
            var rowSize = Marshal.SizeOf<NativeMethods.MIB_IPNET_ROW2>();
            var rows = new List<LanDevice>();

            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<NativeMethods.MIB_IPNET_ROW2>(IntPtr.Add(firstPtr, (int)(i * rowSize)));
                if (row.InterfaceIndex != (uint)info.InterfaceIndex
                    || row.Address.Family != NativeMethods.AF_INET
                    || row.PhysicalAddressLength != 6
                    || row.State < 2 || row.State > 5
                    || (row.Flags & 3) != 0)
                    continue;

                var ipBytes = new byte[4];
                for (var k = 0; k < 4; k++) ipBytes[k] = row.Address.AddrV4[k];
                var macBytes = new byte[6];
                for (var k = 0; k < 6; k++) macBytes[k] = row.PhysicalAddress[k];

                rows.Add(new LanDevice
                {
                    Ip = new IPAddress(ipBytes).ToString(),
                    Mac = string.Join(':', macBytes.Select(b => b.ToString("X2"))),
                    Recent = row.State == 5,
                });
            }

            return GatewayHelpers.FilterAndSortDevices(rows, info, selectedIp, rememberedMac);
        }
        finally
        {
            NativeMethods.FreeMibTable(tablePtr);
        }
    }

    public void PrepareBeforeStart(int interfaceIndex, int httpPort)
    {
        InvalidateLanCache();
        if (!IsAdmin)
            throw new InvalidOperationException("开启 Switch 透明网关需要管理员权限，请点击「以管理员身份重启」");

        lock (_lock)
        {
            if (FindInterfaceByName("WinkTun") is not null)
                throw new InvalidOperationException("WinkTun 已存在，请先退出其他 WinkVPN 实例");

            if (string.IsNullOrEmpty(_statePath) || File.Exists(_statePath))
                throw new InvalidOperationException("上次网关状态尚未确认，请查看连接诊断并以管理员身份重启");

            if (interfaceIndex > 0)
            {
                var row = new NativeMethods.MIB_IPINTERFACE_ROW
                {
                    Family = NativeMethods.AF_INET,
                    InterfaceIndex = (uint)interfaceIndex,
                };
                var rc = NativeMethods.GetIpInterfaceEntry(ref row);
                if (rc != 0)
                    throw new InvalidOperationException($"无法读取网卡转发状态 (code={rc})");

                var nic = FindInterfaceByIndex(interfaceIndex) ?? throw new InvalidOperationException("找不到指定的物理网卡");
                var mac = string.Join(':', nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));

                _record = new GatewayJournal
                {
                    Version = 1,
                    Owner = (uint)Environment.ProcessId,
                    Index = interfaceIndex,
                    Luid = row.InterfaceLuid,
                    Name = nic.Name,
                    Mac = mac,
                    SharingBefore = IsSharingEnabled(),
                    ForwardingBefore = row.ForwardingEnabled != 0,
                };
                PersistLocked();

                if (row.ForwardingEnabled != 0) return;

                _enabledLanLuid = row.InterfaceLuid;
                try
                {
                    SetIPv4Forwarding(interfaceIndex, true);
                }
                catch (Exception ex)
                {
                    try { CleanupLocked(); } catch { }
                    throw new InvalidOperationException($"开启物理网卡 IP 转发失败: {ex.Message}", ex);
                }
            }
        }
    }

    public async Task EnableTunForwardingAsync(Func<bool> isAlive, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!isAlive()) throw new CoreExitedException();

            var tun = FindInterfaceByName("WinkTun");
            if (tun is not null)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (!isAlive()) throw new CoreExitedException();

                var tunIdx = TryGetIPv4Index(tun) ?? 0;
                var routes = CaptureTunRoutes(tunIdx);
                lock (_lock)
                {
                    _tunRoutes = routes;
                    PersistLocked();
                }

                try
                {
                    SetIPv4Forwarding(tunIdx, true);
                }
                catch (Exception ex)
                {
                    if (!isAlive()) throw new CoreExitedException();
                    throw new InvalidOperationException($"开启 WinkTun 转发失败: {ex.Message}", ex);
                }
                return;
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        if (!isAlive()) throw new CoreExitedException();
        throw new TimeoutException("等待 WinkTun 虚拟网卡就绪超时");
    }

    public void Cleanup()
    {
        InvalidateLanCache();
        lock (_lock) CleanupLocked();
    }

    private void CleanupLocked()
    {
        Exception? result = null;
        if (_tunRoutes.Count > 0)
        {
            var tun = FindInterfaceByName("WinkTun");
            var tunIdx = TryGetIPv4Index(tun) ?? 0;
            if (tun is not null && tunIdx == (int)_tunRoutes[0].InterfaceIndex)
            {
                foreach (var route in _tunRoutes)
                {
                    try { RemoveTunRoute(route); }
                    catch (Exception ex) { result = new InvalidOperationException($"清理 WinkTun 路由失败: {ex.Message}", ex); }
                }
            }
            if (result is null) _tunRoutes = [];
        }

        if (_enabledLanLuid != 0)
        {
            var row = new NativeMethods.MIB_IPINTERFACE_ROW
            {
                Family = NativeMethods.AF_INET,
                InterfaceLuid = _enabledLanLuid,
            };
            var rc = NativeMethods.GetIpInterfaceEntry(ref row);
            Exception? err = null;
            if (rc == 0 && row.ForwardingEnabled != 0)
            {
                var nic = FindInterfaceByIndex((int)row.InterfaceIndex);
                if (_record is not null && !_record.SharingBefore && IsSharingEnabled())
                    err = new InvalidOperationException("共享服务在本次加速期间启动，已保留转发设置，请核对网络共享");
                else if (_record is null || !_record.Matches(nic, row))
                    err = new InvalidOperationException("网卡身份已变化，取消恢复");
                else
                {
                    try { SetIPv4Forwarding((int)row.InterfaceIndex, false); }
                    catch (Exception ex) { err = ex; }
                }
            }
            else if (rc != 0 && rc != NativeMethods.ERROR_NOT_FOUND)
            {
                err = new InvalidOperationException($"读取网卡状态失败 (code={rc})");
            }

            if (err is not null)
                result = result is null ? new InvalidOperationException($"恢复网卡转发失败: {err.Message}", err) : result;
            else
                _enabledLanLuid = 0;
        }

        if (result is null && _record is not null)
        {
            try
            {
                if (File.Exists(_statePath)) File.Delete(_statePath);
                _record = null;
            }
            catch (Exception ex)
            {
                result = ex;
            }
        }

        if (result is not null) throw result;
    }

    /// <summary>
    /// Native Windows Firewall check/repair via COM Automation (HNetCfg.FwPolicy2) — zero PowerShell spawning!
    /// </summary>
    public Task<(int Missing, Exception? Error)> CheckFirewallAsync(int webPort, int proxyPort, bool lite, bool dnsEnabled, bool repair, CancellationToken ct = default)
    {
        return Task.Run<(int, Exception?)>(() =>
        {
            try
            {
                if (repair && !IsAdmin)
                    return (0, new InvalidOperationException("修复需要管理员权限"));

                var exe = Environment.ProcessPath ?? "";
                if (string.IsNullOrEmpty(exe))
                    return (0, new InvalidOperationException("无法确定程序路径"));

                var specs = new List<(string Name, string App, int Protocol, int Port)>
                {
                    ("WinkVPN-Web-TCP", exe, 6, webPort),
                };
                if (lite)
                    specs.Add(("WinkVPN-Download-TCP", _corePath, 6, proxyPort));
                else if (dnsEnabled)
                {
                    specs.Add(("WinkVPN-DNS-UDP", _corePath, 17, 53));
                    specs.Add(("WinkVPN-DNS-TCP", _corePath, 6, 53));
                }

                foreach (var s in specs)
                {
                    if (string.IsNullOrEmpty(s.App) || s.Port < 1 || s.Port > 65535)
                        return (0, new InvalidOperationException("程序路径或端口无效"));
                }

                var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2")
                    ?? throw new InvalidOperationException("系统缺少 HNetCfg.FwPolicy2 COM 组件");
                var ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule")
                    ?? throw new InvalidOperationException("系统缺少 HNetCfg.FWRule COM 组件");

                dynamic? policy = null;
                dynamic? rulesCol = null;
                var missing = 0;

                try
                {
                    policy = Activator.CreateInstance(policyType)!;
                    rulesCol = policy.Rules;

                    foreach (var spec in specs)
                    {
                        var name = $"WinkVPN v3 {spec.Name} {spec.Port}";
                        dynamic? existing = null;
                        try { existing = rulesCol.Item(name); } catch { existing = null; }

                        if (existing is not null)
                        {
                            bool ok;
                            try
                            {
                                bool enabled = existing.Enabled;
                                int action = existing.Action;
                                int direction = existing.Direction;
                                int protocol = existing.Protocol;
                                string localPorts = existing.LocalPorts?.ToString() ?? "";
                                string appName = existing.ApplicationName?.ToString() ?? "";
                                int profiles = existing.Profiles;
                                string remoteAddrs = existing.RemoteAddresses?.ToString() ?? "";

                                ok = enabled && action == 1 && direction == 1 && protocol == spec.Protocol
                                    && localPorts == spec.Port.ToString()
                                    && string.Equals(appName, spec.App, StringComparison.OrdinalIgnoreCase)
                                    && (profiles & 2) != 0
                                    && remoteAddrs.Split(',').Any(a => string.Equals(a.Trim(), "LocalSubnet", StringComparison.OrdinalIgnoreCase));
                            }
                            finally
                            {
                                ReleaseCom(existing);
                            }

                            if (ok) continue;
                            if (!repair)
                            {
                                missing++;
                                continue;
                            }

                            // Existing rule is misconfigured/disabled/moved — remove and re-add cleanly.
                            try { rulesCol.Remove(name); } catch { }
                        }
                        else if (!repair)
                        {
                            missing++;
                            continue;
                        }

                        dynamic? rule = null;
                        try
                        {
                            rule = Activator.CreateInstance(ruleType)!;
                            rule.Name = name;
                            rule.Direction = 1; // Inbound
                            rule.ApplicationName = spec.App;
                            rule.Protocol = spec.Protocol;
                            rule.LocalPorts = spec.Port.ToString();
                            rule.RemoteAddresses = "LocalSubnet";
                            rule.Profiles = 2; // Private
                            rule.Action = 1; // Allow
                            rule.Enabled = true;
                            rulesCol.Add(rule);
                        }
                        finally
                        {
                            ReleaseCom(rule);
                        }
                    }

                    return (missing, null);
                }
                finally
                {
                    ReleaseCom(rulesCol);
                    ReleaseCom(policy);
                }
            }
            catch (Exception ex)
            {
                return (0, ex);
            }
        }, ct);
    }

    public bool IsAutoStartEnabled()
    {
        try
        {
            return RunHidden("schtasks", "/Query /TN WinkVPN", out _) == 0;
        }
        catch { return false; }
    }

    public void SetAutoStart(bool enabled)
    {
        if (!IsAdmin) throw new InvalidOperationException("设置开机自启需要管理员权限");

        if (!enabled)
        {
            var rc = RunHidden("schtasks", "/Delete /TN WinkVPN /F", out var output);
            if (rc != 0 && IsAutoStartEnabled())
                throw new InvalidOperationException($"关闭开机自启失败: {output.Trim()}");
            return;
        }

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取当前程序路径");
        var args = $"/Create /TN WinkVPN /TR \"\\\"{exe}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F";
        var code = RunHidden("schtasks", args, out var errOut);
        if (code != 0)
            throw new InvalidOperationException($"创建开机自启计划任务失败: {errOut.Trim()}");
        RepairLogonLimit();
    }

    public void RepairLogonLimit()
    {
        if (!IsAdmin || !IsAutoStartEnabled()) return;
        dynamic? svc = null;
        dynamic? folder = null;
        dynamic? task = null;
        dynamic? def = null;
        dynamic? taskSettings = null;
        try
        {
            // Native Task Scheduler COM (Schedule.Service) to clear 72h ExecutionTimeLimit without spawning PowerShell!
            var schedType = Type.GetTypeFromProgID("Schedule.Service");
            if (schedType is null) return;
            svc = Activator.CreateInstance(schedType)!;
            svc.Connect();
            folder = svc.GetFolder("\\");
            task = folder.GetTask("WinkVPN");
            def = task.Definition;
            taskSettings = def.Settings;
            string currentLimit = taskSettings.ExecutionTimeLimit?.ToString() ?? "";
            if (currentLimit is "PT72H" or "P3D")
            {
                taskSettings.ExecutionTimeLimit = "PT0S";
                folder.RegisterTaskDefinition("WinkVPN", def, 6, null, null, 3);
            }
        }
        catch { /* non-fatal */ }
        finally
        {
            ReleaseCom(taskSettings);
            ReleaseCom(def);
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(svc);
        }
    }

    public void RelaunchAsAdmin(string extraArgs)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取程序路径");
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = extraArgs,
            UseShellExecute = true,
            Verb = "runas",
        });
    }

    public void PowerControl(string action)
    {
        switch (action)
        {
            case "sleep":
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500);
                    NativeMethods.SetSuspendState(false, false, false);
                });
                break;
            case "shutdown":
                RunHidden("shutdown", "/s /t 60 /c \"WinkVPN 手机端发起：电脑将在 60 秒后关机\"", out _);
                break;
            case "cancel-shutdown":
                RunHidden("shutdown", "/a", out _);
                break;
            default:
                throw new InvalidOperationException($"未知电源操作: {action}");
        }
    }

    public bool SafeToSleep()
    {
        var info = new NativeMethods.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.LASTINPUTINFO>() };
        if (!NativeMethods.GetLastInputInfo(ref info)) return false;
        var elapsedMs = unchecked((uint)NativeMethods.GetTickCount64() - info.dwTime);
        if (elapsedMs < 5 * 60 * 1000) return false;
        var status = NativeMethods.CallNtPowerInformation(16, IntPtr.Zero, 0, out var state, sizeof(uint));
        // 0x47 = ES_SYSTEM_REQUIRED (0x1) | ES_DISPLAY_REQUIRED (0x2) | ES_USER_PRESENT (0x4) | ES_AWAYMODE_REQUIRED (0x40)
        return status == 0 && (state & 0x47u) == 0;
    }

    public Exception? ProbeDnsBind(string ip) => GatewayHelpers.ProbeDnsBind(ip);

    // --- Internal Win32 Helpers ---

    private static int GetBestInterfaceIndex()
    {
        // 8.8.8.8 in network byte order
        var rc = NativeMethods.GetBestRoute(0x08080808u, 0, out var row);
        return rc == 0 ? (int)row.dwForwardIfIndex : 0;
    }

    private static unsafe Dictionary<int, string> GetLanRouters()
    {
        var routers = new Dictionary<int, string>();
        if (NativeMethods.GetIpForwardTable2(NativeMethods.AF_INET, out var ptr) != 0 || ptr == IntPtr.Zero)
            return routers;
        try
        {
            var count = (uint)Marshal.ReadInt32(ptr);
            var first = IntPtr.Add(ptr, 8);
            var size = Marshal.SizeOf<NativeMethods.MIB_IPFORWARD_ROW2>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<NativeMethods.MIB_IPFORWARD_ROW2>(IntPtr.Add(first, (int)(i * size)));
                if (row.DestinationPrefix.PrefixLength != 0 || row.NextHop.Family != NativeMethods.AF_INET) continue;
                var b = new byte[4];
                for (var k = 0; k < 4; k++) b[k] = row.NextHop.AddrV4[k];
                var ip = new IPAddress(b);
                if (!ip.Equals(IPAddress.Any))
                    routers[(int)row.InterfaceIndex] = ip.ToString();
            }
        }
        finally
        {
            NativeMethods.FreeMibTable(ptr);
        }
        return routers;
    }

    private static bool? ReadForwarding(int index)
    {
        if (index <= 0) return null;
        var row = new NativeMethods.MIB_IPINTERFACE_ROW { Family = NativeMethods.AF_INET, InterfaceIndex = (uint)index };
        return NativeMethods.GetIpInterfaceEntry(ref row) == 0 ? row.ForwardingEnabled != 0 : null;
    }

    private static List<SavedRoute> CaptureTunRoutes(int index)
    {
        var code = NativeMethods.GetIpForwardTable2(NativeMethods.AF_INET, out var ptr);
        if (code != 0 || ptr == IntPtr.Zero)
            throw new InvalidOperationException($"读取路由表失败 (code={code})");
        try
        {
            var count = (uint)Marshal.ReadInt32(ptr);
            var first = IntPtr.Add(ptr, 8);
            var size = Marshal.SizeOf<NativeMethods.MIB_IPFORWARD_ROW2>();
            var list = new List<SavedRoute>();
            for (uint i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<NativeMethods.MIB_IPFORWARD_ROW2>(IntPtr.Add(first, (int)(i * size)));
                if (row.InterfaceIndex == (uint)index && row.InterfaceLuid != 0 && row.Protocol == NativeMethods.MIB_IPPROTO_NETMGMT)
                    list.Add(SavedRoute.FromRow(row));
            }
            return list;
        }
        finally
        {
            NativeMethods.FreeMibTable(ptr);
        }
    }

    private static void RemoveTunRoute(SavedRoute saved)
    {
        var current = saved.ToRow();
        var rc = NativeMethods.GetIpForwardEntry2(ref current);
        if (rc == NativeMethods.ERROR_NOT_FOUND || rc == NativeMethods.ERROR_FILE_NOT_FOUND) return;
        if (rc != 0) throw new InvalidOperationException($"查询路由失败 (code={rc})");
        if (!saved.Matches(current)) return;

        var del = NativeMethods.DeleteIpForwardEntry2(ref current);
        if (del != 0 && del != NativeMethods.ERROR_NOT_FOUND && del != NativeMethods.ERROR_FILE_NOT_FOUND)
            throw new InvalidOperationException($"删除路由失败 (code={del})");
    }

    private static void SetIPv4Forwarding(int ifIndex, bool enabled)
    {
        var state = enabled ? "enabled" : "disabled";
        var rc = RunHidden("netsh", $"interface ipv4 set interface {ifIndex} forwarding={state} store=active", out var output);
        if (rc != 0)
            throw new InvalidOperationException($"netsh exit {rc}: {output.Trim()}");
    }

    private static bool IsSharingEnabled()
    {
        var sc = NativeMethods.OpenSCManagerW(null, null, NativeMethods.SC_MANAGER_CONNECT);
        if (sc == IntPtr.Zero) return false;
        try
        {
            var svc = NativeMethods.OpenServiceW(sc, "SharedAccess", NativeMethods.SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return false;
            try
            {
                return NativeMethods.QueryServiceStatus(svc, out var st) && st.dwCurrentState == NativeMethods.SERVICE_RUNNING;
            }
            finally { NativeMethods.CloseServiceHandle(svc); }
        }
        finally { NativeMethods.CloseServiceHandle(sc); }
    }

    private bool HasActiveLeishenConsole()
    {
        var now = DateTimeOffset.UtcNow;
        List<string> dirs;
        lock (_leishenLock)
        {
            if ((now - _leishenScannedAt) > TimeSpan.FromSeconds(60))
            {
                _leishenDirs = ScanLeishenInstallDirs();
                _leishenScannedAt = now;
            }
            dirs = _leishenDirs;
        }

        var utcNow = DateTime.UtcNow;
        foreach (var dir in dirs)
        {
            if (GatewayHelpers.CheckConsoleMarker(dir, utcNow))
                return true;
        }
        return false;
    }

    private static List<string> ScanLeishenInstallDirs()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(uninstall);
                    if (key is null) continue;
                    foreach (var name in key.GetSubKeyNames())
                    {
                        try
                        {
                            using var item = key.OpenSubKey(name);
                            var label = item?.GetValue("DisplayName")?.ToString() ?? "";
                            var dir = item?.GetValue("InstallLocation")?.ToString() ?? "";
                            if (!label.Contains("雷神加速器") && !label.Contains("leigod", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (Path.IsPathRooted(dir) && seen.Add(dir))
                                dirs.Add(dir);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        return dirs;
    }

    private static bool NoOwnerOrCoreRunning(uint ownerPid)
    {
        var selfPid = (uint)Environment.ProcessId;
        var processes = Process.GetProcesses();
        var busy = false;
        try
        {
            foreach (var p in processes)
            {
                try
                {
                    if (busy) continue;
                    var pid = (uint)p.Id;
                    var name = p.ProcessName;
                    if (name.Equals("sing-box", StringComparison.OrdinalIgnoreCase))
                    {
                        busy = true;
                        continue;
                    }
                    // Guard against Windows PID reuse after crash/reboot by also checking process name and excluding self.
                    if (pid == ownerPid && pid != selfPid && name.Contains("winkvpn", StringComparison.OrdinalIgnoreCase))
                        busy = true;
                }
                catch { }
            }
            return !busy;
        }
        catch { return false; }
        finally
        {
            foreach (var p in processes)
            {
                try { p.Dispose(); } catch { }
            }
        }
    }

    private void PersistLocked()
    {
        if (_record is null || string.IsNullOrEmpty(_statePath))
            throw new InvalidOperationException("未初始化网关恢复记录");
        _record.Routes = _tunRoutes;
        if (!_record.IsValid())
            throw new InvalidOperationException("无法安全记录网卡与路由，请检查网卡后重试");

        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_record));
        var tmp = _statePath + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, _statePath, overwrite: true);
    }

    private static int? TryGetIPv4Index(NetworkInterface? nic)
    {
        if (nic is null || !nic.Supports(NetworkInterfaceComponent.IPv4)) return null;
        try { return nic.GetIPProperties().GetIPv4Properties()?.Index; }
        catch { return null; }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is null) return;
        try
        {
            if (Marshal.IsComObject(obj))
                Marshal.FinalReleaseComObject(obj);
        }
        catch { }
    }

    private static NetworkInterface? FindInterfaceByIndex(int index) =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => TryGetIPv4Index(n) == index);

    private static NetworkInterface? FindInterfaceByName(string name) =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name);

    private static bool SameSubnet(IPAddress ip, IPAddress mask, string gwStr)
    {
        if (!IPAddress.TryParse(gwStr, out var gw) || gw.AddressFamily != AddressFamily.InterNetwork) return false;
        var a = ip.GetAddressBytes();
        var m = mask.GetAddressBytes();
        var g = gw.GetAddressBytes();
        for (var i = 0; i < 4; i++)
            if ((a[i] & m[i]) != (g[i] & m[i])) return false;
        return true;
    }

    private static int RunHidden(string fileName, string args, out string output)
    {
        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        proc.Start();
        // Read stdout and stderr concurrently to avoid classic pipe buffer deadlocks.
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(10_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            output = "command timed out";
            return -1;
        }
        Task.WaitAll([outTask, errTask], 2000);
        var o = outTask.IsCompletedSuccessfully ? outTask.Result : "";
        var e = errTask.IsCompletedSuccessfully ? errTask.Result : "";
        output = o + "\n" + e;
        return proc.ExitCode;
    }

    private sealed class GatewayJournal
    {
        public int Version { get; set; }
        public uint Owner { get; set; }
        public int Index { get; set; }
        public ulong Luid { get; set; }
        public string Name { get; set; } = "";
        public string Mac { get; set; } = "";
        public bool ForwardingBefore { get; set; }
        public bool SharingBefore { get; set; }
        public List<SavedRoute> Routes { get; set; } = [];

        public bool IsValid()
        {
            if (Version != 1 || Owner == 0 || Index <= 0 || Luid == 0 || string.IsNullOrEmpty(Name) || string.IsNullOrEmpty(Mac) || Routes.Count > 512)
                return false;
            foreach (var r in Routes)
            {
                if (r.InterfaceIndex == 0 || r.InterfaceLuid == 0 || r.InterfaceLuid == Luid
                    || r.InterfaceIndex != Routes[0].InterfaceIndex || r.InterfaceLuid != Routes[0].InterfaceLuid
                    || r.Protocol != NativeMethods.MIB_IPPROTO_NETMGMT || r.PrefixLength > 32)
                    return false;
            }
            return true;
        }

        public bool Matches(NetworkInterface? nic, NativeMethods.MIB_IPINTERFACE_ROW row)
        {
            if (nic is null) return false;
            var idx = TryGetIPv4Index(nic) ?? -1;
            var mac = string.Join(':', nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            return Index == idx && (uint)Index == row.InterfaceIndex && Luid == row.InterfaceLuid && Name == nic.Name && string.Equals(Mac, mac, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class SavedRoute
    {
        public ulong InterfaceLuid { get; set; }
        public uint InterfaceIndex { get; set; }
        public byte[] DestV4 { get; set; } = new byte[4];
        public byte PrefixLength { get; set; }
        public byte[] NextHopV4 { get; set; } = new byte[4];
        public uint Metric { get; set; }
        public uint Protocol { get; set; }
        public uint Origin { get; set; }

        public static unsafe SavedRoute FromRow(NativeMethods.MIB_IPFORWARD_ROW2 r)
        {
            var dest = new byte[4];
            var hop = new byte[4];
            for (var i = 0; i < 4; i++)
            {
                dest[i] = r.DestinationPrefix.Prefix.AddrV4[i];
                hop[i] = r.NextHop.AddrV4[i];
            }
            return new SavedRoute
            {
                InterfaceLuid = r.InterfaceLuid,
                InterfaceIndex = r.InterfaceIndex,
                DestV4 = dest,
                PrefixLength = r.DestinationPrefix.PrefixLength,
                NextHopV4 = hop,
                Metric = r.Metric,
                Protocol = r.Protocol,
                Origin = r.Origin,
            };
        }

        public unsafe NativeMethods.MIB_IPFORWARD_ROW2 ToRow()
        {
            var r = new NativeMethods.MIB_IPFORWARD_ROW2
            {
                InterfaceLuid = InterfaceLuid,
                InterfaceIndex = InterfaceIndex,
                Metric = Metric,
                Protocol = Protocol,
                Origin = Origin,
            };
            r.DestinationPrefix.Prefix.Family = NativeMethods.AF_INET;
            r.DestinationPrefix.PrefixLength = PrefixLength;
            r.NextHop.Family = NativeMethods.AF_INET;
            for (var i = 0; i < 4; i++)
            {
                r.DestinationPrefix.Prefix.AddrV4[i] = DestV4[i];
                r.NextHop.AddrV4[i] = NextHopV4[i];
            }
            return r;
        }

        public unsafe bool Matches(NativeMethods.MIB_IPFORWARD_ROW2 c)
        {
            if (InterfaceLuid == 0 || c.InterfaceLuid != InterfaceLuid || c.InterfaceIndex != InterfaceIndex
                || c.Protocol != NativeMethods.MIB_IPPROTO_NETMGMT || c.Metric != Metric || c.Origin != Origin
                || c.DestinationPrefix.PrefixLength != PrefixLength)
                return false;
            for (var i = 0; i < 4; i++)
            {
                if (c.DestinationPrefix.Prefix.AddrV4[i] != DestV4[i] || c.NextHop.AddrV4[i] != NextHopV4[i])
                    return false;
            }
            return true;
        }
    }
}
