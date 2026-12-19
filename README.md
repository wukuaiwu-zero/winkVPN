# WinkVPN v1.3.0

用自己的 Clash 或 sing-box 订阅给 Nintendo Switch / Switch 2 加速。Windows 电脑作为网关，手机浏览器或 Android App 可以遥控电脑。Android App 还支持 WOL 唤醒与独立 HTTP 代理。

## 一、Windows 和 Switch 首次配置

1. 将 `WinkVPN.exe` 放在固定目录，以管理员身份运行。程序内置 sing-box v1.14.10 和 wintun.dll。电脑接网线，Switch 连接同一路由器下能与电脑互通的 Wi-Fi。电脑可保留系统代理，请关闭其他软件的 TUN。
2. 在「设置」粘贴订阅地址并导入。后续留空即可刷新。订阅和节点凭据保存在电脑本地的 `%LOCALAPPDATA%\WinkVPN`，请勿分享配置文件。运行期间需要先停止加速才能更新订阅、修改分流或主机 IP。
3. 默认选择「仅加速主机」。对进入 WinkTun 的 IPv4 流量，只将指定主机地址的公网流量发往代理。其他来源走直连出站。全局分流也会影响电脑。程序不替换 Windows 系统代理设置。
4. 在「下载与更新」选择线路并开启加速。首次使用建议在路由器上为电脑和主机预留地址。程序按子网计算建议值，无法确认 DHCP 占用情况。若已有固定主机 IP，请先在设置中填写。
5. **保留一条自动联网的 Wi-Fi**。例如保留 2.4 GHz 日常直连，用另一个名称的 5 GHz 网络加速。在 Switch 的互联网设置中更改 5 GHz 网络，将 IP 和 DNS 设为手动，按「配网教程」逐项填写。网关是电脑 IP，代理服务器关闭。电脑 53 端口占用时请按提示改用公网 DNS。
6. 从主机测试连接，打开 eShop 下载或更新。**关电脑或停止加速前，先切回日常直连 Wi-Fi**。关闭控制窗口后托盘继续运行，可从设置或托盘退出。

### 看懂数据

- 下载页按指定主机的代理连接采样，展示当前下载速度和本次各线路的峰值。每秒采样可能漏掉短连接。显示网关已启动时，主机仍需连到正确的 Wi-Fi。
- 开启加速后可逐条或批量测 HTTP 延迟，点击列名排序。下载页每条测一次，联机页每条测三次，显示成功结果的中位数及极差。HTTP 延迟无法预测实际下载带宽或游戏延迟。
- 联机页仅列出 UDP 候选，切换页面不会自动切线。可在「连接诊断」检查当前节点的 STUN 响应。实际 NAT 和联机体验请在主机上测试，例如加入《怪物猎人 崛起 / 曙光》房间并完成任务。若《舞力全开》登录或加载失败，可更换已测通的线路后重开游戏。
- 电脑和手机浏览器分别保存主题偏好。支持跟随系统、晨雾白、午夜黑、海盐青、经典红蓝、塞尔达、皮卡丘、星之卡比。

## 二、手机免切屏遥控 & WOL 唤醒（Android 端）

1. **台式机开启 WOL（如需手机远程开机）**：
   - 主板 BIOS 开启 `Wake on LAN / Power On By PCI-E`；
   - Windows「设备管理器 → 网络适配器 → 网卡属性 → 电源管理」勾选 *允许此设备唤醒计算机* 与 *只允许幻数据包唤醒计算机*。
2. **扫码或安装 Android App**：
   - 手机连接同一局域网，在电脑打开「手机遥控」。用手机浏览器扫码或用 Android App 连接后，核对手机 IP 并在电脑点击「允许此地址」。授权基于 IP，使用局域网 HTTP，允许控制电源。仅在可信网络使用，手机更换 IP 后请撤销旧地址并重新授权。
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

随后使用 Android Studio 打开 `android/` 目录构建 Debug/Release APK，或在配置好 Gradle 后于 `android/` 目录执行 `gradle assembleDebug`。

### 3. 运行单元测试

```bash
go test -v ./core/... ./windows/...
```
