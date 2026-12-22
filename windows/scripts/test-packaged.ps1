# Run from the repository root with PowerShell 7.4+, Playwright and Chrome.
# Use a fresh LOCALAPPDATA tree and loopback-only test upstreams. No TUN or firewall edits.
$ErrorActionPreference='Stop'
$gradle=Get-Content -LiteralPath 'android/app/build.gradle.kts' -Raw
if ($gradle -notmatch 'versionName = "(\d+\.\d+\.\d+)"') {throw 'Missing project version'}
$version=$Matches[1]
$exe=(Resolve-Path "dist/WinkVPN-v$version.exe").Path
$tempDir=Join-Path $PWD ('.build-cache/test-3-'+[guid]::NewGuid().ToString('N'))
$d=New-Item -ItemType Directory -Path "$tempDir\WinkVPN"
$ports=@()
$ls=1..3 | ForEach-Object { $ln=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$ln.Start();$ports+=$ln.LocalEndpoint.Port;$ln }
$nodeList=0..7 | ForEach-Object {
  $region=@('日本','香港','新加坡','韩国','日本','美国','香港','欧洲')[$_]
  @{region=$region;tag="$region · 测试线路 0$($_+1)";type='socks';supports_udp=($_ -lt 6);outbound=@{type='socks';version='5';server='127.0.0.1';server_port=1}}
}
$settings=@{http_port=$ports[0];clash_api_port=$ports[1];proxy_port=$ports[2];mode='console_only';selected_tag=$nodeList[0].tag;nodes=$nodeList}
$settings | ConvertTo-Json -Depth 10 | Set-Content "$d/settings.json" -Encoding utf8NoBOM
function Get-WinkNetworkSnapshot {
  $routes=Get-NetRoute -AddressFamily IPv4 | ForEach-Object {"$($_.InterfaceIndex) $($_.DestinationPrefix) $($_.NextHop) $($_.RouteMetric)"} | Sort-Object
  $interfaces=Get-NetIPInterface -AddressFamily IPv4 | ForEach-Object {"$($_.InterfaceAlias) $($_.Forwarding) $($_.InterfaceMetric)"} | Sort-Object
  $dns=Get-DnsClientServerAddress -AddressFamily IPv4 | ForEach-Object {"$($_.InterfaceAlias) $($_.ServerAddresses)"} | Sort-Object
  @($routes)+@($interfaces)+@($dns)
}
$before=Get-WinkNetworkSnapshot
$ls | ForEach-Object {$_.Stop()}
$proc=Start-Process -FilePath $exe -ArgumentList '--no-tray','--minimized' -PassThru -WindowStyle Hidden -Environment @{LOCALAPPDATA=$tempDir}
$base="http://127.0.0.1:$($ports[0])"
function Get-WinkTestStatus { Invoke-RestMethod -Uri "$base/api/status" -NoProxy -TimeoutSec 4 }
function Send-WinkTestCommand($path) { Invoke-RestMethod -Uri "$base/api/$path" -Method Post -ContentType 'application/json' -Body '{}' -NoProxy -TimeoutSec 10 }
try {
  for($i=0;$i -lt 30;$i++) {
    if($proc.HasExited) {throw "Test process exited"}
    try {$s=Get-WinkTestStatus;break} catch {Start-Sleep -Milliseconds 250}
  }
  if($s.http_port -ne $ports[0] -or $s.selected_tag -ne $nodeList[0].tag) {throw 'not isolated'}
  if ($s.running) {throw 'unexpected startup'}
  $devices=Invoke-RestMethod -Uri "$base/api/lan/devices" -NoProxy -TimeoutSec 5
  if($null -eq $devices.PSObject.Properties['devices']) {throw 'device response'}
  Write-Output 'Local device cache API OK'
  if(!$s.link.lan_ready -or !$s.link.address_valid -or !$s.net.router_gateway){throw 'no active LAN'}
  if((Get-FileHash "$d/bin/sing-box.exe").Hash -ne (Get-FileHash '.build-cache/sing-box.exe').Hash){throw 'embedded binary mismatch'}
  node windows/scripts/test-packaged.cjs $base $version
  if($LASTEXITCODE -ne 0) {throw 'Browser checks failed'}
  $s=Get-WinkTestStatus
  if(!$s.health -or $s.health.source -ne 'http'){throw 'lite health must only measure HTTP'}
  $check=Invoke-RestMethod -Uri "$base/api/diagnosis/check" -Method Post -ContentType 'application/json' -Body '{}' -NoProxy -TimeoutSec 15
  Write-Output "Firewall readback $($check.firewall.level) / $($check.firewall.text)"
  if ($check.dns.level -ne 'ok' -or $check.firewall.text -like '无法检查*'){throw 'diagnostics failed'}
  $runtime=Get-Content "$d/runtime-config.json" -Raw -Encoding utf8 | ConvertFrom-Json
  if(!$s.running -or $s.mode -ne 'download_proxy' -or $runtime.inbounds.Count -ne 1 -or $runtime.inbounds[0].listen -ne $s.net.pc_ip -or $runtime.inbounds[0].type -ne 'http' -or $runtime.route.rules[0].source_ip_cidr[0] -ne "$($s.net.suggested_ns_ip)/32"){throw 'unexpected profile'}
  if(Get-ChildItem -LiteralPath "$d" -Filter 'probe-*'){throw 'stale preflight'}
  $listener=Get-NetTCPConnection -LocalPort $ports[2] -State Listen
  if ($listener.LocalAddress -ne $s.net.pc_ip) {throw 'incorrect listener'}
  $diff=Compare-Object $before (Get-WinkNetworkSnapshot)
  if($diff) {$diff;throw 'routes changed during test'}
  $stop=Send-WinkTestCommand 'boost/stop'
  if($stop.health -or !$stop.sessions -or $stop.sessions[0].mode -ne 'download_proxy'){throw 'session history or health shutdown failed'}
  if(Test-Path -LiteralPath "$d/gateway-state.json"){throw 'unexpected gateway journal in lite mode'}
  if($stop.running -or $stop.console -or $stop.core_failed){throw 'failed to stop cleanly'}
  $diff=Compare-Object $before (Get-WinkNetworkSnapshot)
  if($diff) {$diff;throw 'routes changed after test'}
  if(Get-NetTCPConnection -LocalPort $ports[2] -State Listen -ErrorAction SilentlyContinue){throw 'stale listener'}
  Write-Output 'Embedded core matched, proxy address, source filter, identical routes, interfaces, forwarding, DNS and clean stop verified'
} finally {
  if(!$proc.HasExited) {
    if($s.http_port -eq $ports[0]) {try {$null=Send-WinkTestCommand exit} catch {}}
    if(!$proc.WaitForExit(5000)) {$proc.Kill();throw 'test app did not exit normally'}
  }
  Write-Output "Smoke workspace $tempDir"
}
