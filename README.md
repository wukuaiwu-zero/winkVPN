# WinkVPN

自用轻量化 Nintendo Switch 主机加速方案（支持自带 Clash / sing-box 机场订阅），分为 **Windows 单文件托盘端** 与 **Android 配套端**：

- **Windows 端（`dist/WinkVPN.exe`）**：纯 Go 零外部依赖单文件，内嵌 `sing-box v1.14.10` + `wintun.dll`、Win32 托盘常驻与极简控制窗口。开启「局域网透明网关」后可为 Switch 提供 **全协议 TCP + UDP（NAT A/B）** 加速，默认**仅加速 Switch、电脑本身直连**。
- **Android 端（`android/`）**：免 Root 配套 App，支持两项核心能力：
  1. **遥控电脑（免切显示器信号源）**：支持 **WOL 局域网唤醒台式机**、开关加速、切换节点、测 NAT 等级、远程休眠/关机。
  2. **免电脑 · eShop 代理**：不开电脑即可在手机上启动 HTTP/SOCKS5 代理（端口 `17891`），供 Switch 逛 eShop、满速下载游戏与更新。

---

## 一、快速上手（Windows 端）

1. 将编译好的 `dist/WinkVPN.exe` 放到任意文件夹（例如 `D:\Tools\WinkVPN\WinkVPN.exe`），首次建议**右键 → 以管理员身份运行**（创建 `WinkTun` 虚拟网卡与开启网卡转发需要管理员权限）。
2. 打开「设置」页：
   - 填入你的订阅链接，点击 **保存并更新订阅**（程序会优先以 `sing-box` UA 拉取，自动解锁 `TUIC` / `Hysteria2` / `VLESS` 等支持 UDP 联机的节点）。
   - 建议勾选 **开机静默自启（托盘常驻）**：基于 Windows 计划任务最高权限自启，开机无 UAC 弹窗、也不主动弹窗口，避免和 Switch 抢显示器焦点。
3. 切回「节点」页：
   - 玩《马车》《怪猎》《舞力全开》等联机或需要全协议通信的游戏，优先选 **联机/全协议** 里的 `TUIC` 或 `Hysteria2` 节点（如日本、香港节点）。
   - 点击「开启 Switch 加速」，再点 **测 NAT** 确认结果为 `NAT A` 或 `NAT B`。
4. 在 Switch **「互联网设置 → 更改设置」** 中：
   - 将 IP 地址设置与 DNS 设置都改为 **手动**，按 WinkVPN 首页显示的 **IP 地址 / 子网掩码 / 网关 / 首选 DNS** 填入保存即可（以后无需再改）。

---

## 二、手机免切屏遥控 & WOL 唤醒（Android 端）

1. **台式机开启 WOL（如需手机远程开机）**：
   - 主板 BIOS 开启 `Wake on LAN / Power On By PCI-E`；
   - Windows「设备管理器 → 网络适配器 → 网卡属性 → 电源管理」勾选 *允许此设备唤醒计算机* 与 *只允许幻数据包唤醒计算机*。
2. **扫码或安装 Android App**：
   - 同一 Wi-Fi 下，手机浏览器直接扫 WinkVPN 首页二维码即可打开遥控面板；
   - 若使用配套 Android App，在「遥控电脑」Tab 填入台式机 IP、端口（`17890`）与 MAC 地址，即可一键唤醒并直接操作，玩完可在「设置」里让台式机**休眠**或**关机**。
3. **免电脑逛 eShop / 下载游戏**：
   - 在 Android App 切换到「免电脑 · eShop 代理」Tab，拉取订阅后开启手机代理；
   - Switch 网络设置中将「代理服务器」设为 **开启**，服务器填手机 Wi-Fi IP，端口填 `17891`。

---

## 三、从源码构建

### 1. 构建 Windows 单文件 `WinkVPN.exe`（支持 macOS / Linux 交叉编译）

```bash
./windows/scripts/build-windows.sh
```

输出产物：`dist/WinkVPN.exe`（包含 `sing-box.exe` + `wintun.dll` 压缩内嵌包，运行后自动静默释放到 `%LOCALAPPDATA%\WinkVPN\bin\`）。

### 2. 构建 Android 配套端

```bash
# 下载 sing-box android-arm64 并放到 jniLibs/arm64-v8a/libwinkbox.so
./android/scripts/prepare-core.sh
```

随后使用 Android Studio 打开 `android/` 目录构建 Debug/Release APK，或在配置好 Gradle 后于 `android/` 目录执行 `./gradlew assembleDebug`。

### 3. 运行单元测试

```bash
go test -v ./core/... ./windows/...
```
