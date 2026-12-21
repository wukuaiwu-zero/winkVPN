//go:build windows

package gateway

import (
	"context"
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"strconv"
	"strings"
	"time"
)

type ruleSpec struct {
	Name, App      string
	Protocol, Port int
}

func ruleSet(exe, core string, web, proxy int, lite, dns bool) []ruleSpec {
	rules := []ruleSpec{{"WinkVPN-Web-TCP", exe, 6, web}}
	if lite {
		rules = append(rules, ruleSpec{"WinkVPN-Download-TCP", core, 6, proxy})
	} else if dns {
		rules = append(rules, ruleSpec{"WinkVPN-DNS-UDP", core, 17, 53}, ruleSpec{"WinkVPN-DNS-TCP", core, 6, 53})
	}
	return rules
}

// Only add missing app-scoped inbound rules on private networks. Leave existing
// rules, including legacy rules and explicit administrative blocks, untouched.
// Paths and ports cross the process boundary as data, never shell source.
const firewallScript = `$ErrorActionPreference="Stop"
$policy=New-Object -ComObject HNetCfg.FwPolicy2
$missing=0
foreach($spec in (ConvertFrom-Json $env:WINK_RULES)){
  $name="WinkVPN v3 "+$spec.Name+" "+$spec.Port
  $rule=$null
  try {$rule=$policy.Rules.Item($name)}catch{}
  if($null -ne $rule) {
    if($rule.Enabled -and $rule.Action -eq 1 -and $rule.Direction -eq 1 -and $rule.Protocol -eq $spec.Protocol -and $rule.LocalPorts -eq [string]$spec.Port -and $rule.ApplicationName -eq $spec.App -and ($rule.Profiles -band 2) -and $rule.RemoteAddresses -match '(^|,)LocalSubnet(,|$)'){continue}
    $missing++;continue
  }
  if($env:WINK_REPAIR -ne "true"){$missing++;continue}
  $rule=New-Object -ComObject HNetCfg.FWRule
  $rule.Name=$name
  $rule.Direction=1
  $rule.ApplicationName=$spec.App
  $rule.Protocol=$spec.Protocol
  $rule.LocalPorts=[string]$spec.Port
  $rule.RemoteAddresses="LocalSubnet"
  $rule.Profiles=2
  $rule.Action=1
  $rule.Enabled=$true
  $policy.Rules.Add($rule)
}
Write-Output $missing`

// Firewall checks exact app and port rules and optionally creates missing ones.
func (m *Manager) Firewall(ctx context.Context, web, proxy int, lite, dns, repair bool) (int, error) {
	if repair && !IsAdmin() {
		return 0, errors.New("修复需要管理员权限")
	}
	exe, err := os.Executable()
	if err != nil {
		return 0, err
	}
	rules := ruleSet(exe, m.corePath, web, proxy, lite, dns)
	for _, spec := range rules {
		if spec.App == "" || spec.Port < 1 || spec.Port > 65535 {
			return 0, errors.New("程序路径或端口无效")
		}
	}
	data, err := json.Marshal(rules)
	if err != nil {
		return 0, err
	}
	ctx, cancel := context.WithTimeout(ctx, 8*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, "powershell.exe", "-NoLogo", "-NonInteractive", "-NoProfile", "-Command", firewallScript)
	cmd.Env = append(os.Environ(), "WINK_RULES="+string(data), "WINK_REPAIR="+strconv.FormatBool(repair))
	hideCmd(cmd)
	out, err := cmd.Output()
	if err != nil {
		return 0, err
	}
	return strconv.Atoi(strings.TrimSpace(string(out)))
}
