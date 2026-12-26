# Run from the repository root on Windows with PowerShell 7.4+ (no browser/Playwright needed).
# Uses an isolated LOCALAPPDATA directory and loopback test upstreams. No TUN or firewall edits.
param(
  [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ExePath)) {
  if (Test-Path 'dist/WinkVPN.exe') {
    $ExePath = 'dist/WinkVPN.exe'
  } else {
    $props = Get-Content -LiteralPath 'windows/Directory.Build.props' -Raw
    if ($props -notmatch '<Version>(\d+\.\d+\.\d+)</Version>') { throw 'Missing project version' }
    $ExePath = "dist/WinkVPN-v$($Matches[1]).exe"
  }
}
$exe = (Resolve-Path $ExePath).Path

$tempDir = Join-Path $PWD ('.build-cache/test-native-' + [guid]::NewGuid().ToString('N'))
$d = New-Item -ItemType Directory -Path "$tempDir\WinkVPN"
$ports = @()
$ls = 1..3 | ForEach-Object {
  $ln = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
  $ln.Start()
  $ports += $ln.LocalEndpoint.Port
  $ln
}

$nodeList = 0..7 | ForEach-Object {
  $region = @('日本', '香港', '新加坡', '韩国', '日本', '美国', '香港', '欧洲')[$_]
  @{
    region       = $region
    tag          = "$region · 测试线路 0$($_ + 1)"
    type         = 'socks'
    supports_udp = ($_ -lt 6)
    outbound     = @{ type = 'socks'; version = '5'; server = '127.0.0.1'; server_port = 1 }
  }
}

$settings = @{
  http_port      = $ports[0]
  clash_api_port = $ports[1]
  proxy_port     = $ports[2]
  mode           = 'download_proxy'
  selected_tag   = $nodeList[0].tag
  nodes          = $nodeList
}
$settings | ConvertTo-Json -Depth 10 | Set-Content "$d/settings.json" -Encoding utf8NoBOM

function Get-WinkNetworkSnapshot {
  $routes = Get-NetRoute -AddressFamily IPv4 | ForEach-Object { "$($_.InterfaceIndex) $($_.DestinationPrefix) $($_.NextHop) $($_.RouteMetric)" } | Sort-Object
  $interfaces = Get-NetIPInterface -AddressFamily IPv4 | ForEach-Object { "$($_.InterfaceAlias) $($_.Forwarding) $($_.InterfaceMetric)" } | Sort-Object
  $dns = Get-DnsClientServerAddress -AddressFamily IPv4 | ForEach-Object { "$($_.InterfaceAlias) $($_.ServerAddresses)" } | Sort-Object
  @($routes) + @($interfaces) + @($dns)
}

$before = Get-WinkNetworkSnapshot
$ls | ForEach-Object { $_.Stop() }

$proc = Start-Process -FilePath $exe -ArgumentList '--no-tray', '--minimized' -PassThru -WindowStyle Hidden -Environment @{ LOCALAPPDATA = $tempDir }
$base = "http://127.0.0.1:$($ports[0])"

function Get-WinkTestStatus { Invoke-RestMethod -Uri "$base/api/status" -NoProxy -TimeoutSec 4 }
function Send-WinkTestCommand($path, $body = '{}') {
  Invoke-RestMethod -Uri "$base/api/$path" -Method Post -ContentType 'application/json' -Body $body -NoProxy -TimeoutSec 10
}

$s = $null
$failed = $false
try {
  # Allow up to 30s on cold CI runners for single-file self-extract + embedded sing-box extraction.
  for ($i = 0; $i -lt 120; $i++) {
    if ($proc.HasExited) { throw "Test process exited early (code=$($proc.ExitCode))" }
    try { $s = Get-WinkTestStatus; break } catch { Start-Sleep -Milliseconds 250 }
  }
  if ($null -eq $s) { throw "Timed out waiting for $base/api/status after 30s" }
  if ($s.http_port -ne $ports[0] -or $s.selected_tag -ne $nodeList[0].tag) { throw 'Not isolated to temp LOCALAPPDATA' }
  if ($s.running) { throw 'Unexpected running state on startup' }

  $devices = Invoke-RestMethod -Uri "$base/api/lan/devices" -NoProxy -TimeoutSec 5
  if ($null -eq $devices.PSObject.Properties['devices']) { throw 'Invalid /api/lan/devices response' }
  Write-Output 'Local device cache API OK'

  if (!(Test-Path "$d/bin/sing-box.exe")) { throw 'Embedded sing-box.exe was not extracted' }
  if (Test-Path '.build-cache/sing-box.exe') {
    if ((Get-FileHash "$d/bin/sing-box.exe").Hash -ne (Get-FileHash '.build-cache/sing-box.exe').Hash) {
      throw 'Embedded sing-box.exe mismatch'
    }
  }

  if ($s.link.lan_ready -and $s.link.address_valid) {
    $started = Send-WinkTestCommand 'boost/start'
    if (!$started.running -or $started.mode -ne 'download_proxy') { throw 'Failed to start download_proxy mode' }

    $check = Send-WinkTestCommand 'diagnosis/check'
    Write-Output "Firewall readback $($check.firewall.level) / $($check.firewall.text)"
    if ($check.dns.level -ne 'ok' -or $check.firewall.text -like '无法检查*') { throw 'Diagnostics failed' }

    $runtime = Get-Content "$d/runtime-config.json" -Raw -Encoding utf8 | ConvertFrom-Json
    if ($runtime.inbounds.Count -ne 1 -or $runtime.inbounds[0].listen -ne $s.net.pc_ip -or $runtime.inbounds[0].type -ne 'http') {
      throw 'Unexpected runtime-config profile'
    }

    $listener = Get-NetTCPConnection -LocalPort $ports[2] -State Listen
    if ($listener.LocalAddress -ne $s.net.pc_ip) { throw 'Incorrect proxy listener address' }

    $diff = Compare-Object $before (Get-WinkNetworkSnapshot)
    if ($diff) { $diff; throw 'Routes changed during lite mode test' }

    $stop = Send-WinkTestCommand 'boost/stop'
    if ($stop.running -or $stop.console -or $stop.core_failed) { throw 'Failed to stop cleanly' }
    if (Test-Path -LiteralPath "$d/gateway-state.json") { throw 'Unexpected gateway journal in lite mode' }

    $diff = Compare-Object $before (Get-WinkNetworkSnapshot)
    if ($diff) { $diff; throw 'Routes changed after test' }
    if (Get-NetTCPConnection -LocalPort $ports[2] -State Listen -ErrorAction SilentlyContinue) { throw 'Stale proxy listener' }
  } else {
    Write-Output 'No active RFC1918 LAN detected on runner; verified cold start, isolation, extraction, and API contract'
  }

  Write-Output 'Native C# WinkVPN.exe packaged smoke test PASSED'
}
catch {
  $failed = $true
  throw
}
finally {
  if (!$proc.HasExited) {
    if ($null -ne $s -and $s.http_port -eq $ports[0]) { try { $null = Send-WinkTestCommand 'exit' } catch {} }
    if (!$proc.WaitForExit(5000)) {
      $proc.Kill()
      if (!$failed) { throw 'Test app did not exit cleanly within 5s' }
    }
  }
  Write-Output "Smoke workspace $tempDir"
}
