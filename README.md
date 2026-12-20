# KvmClip — 双 Windows + 物理 KVM 局域网剪贴板与文件快传工具

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D4.svg)](#)
[![Runtime: .NET Framework 4.8](https://img.shields.io/badge/Runtime-.NET%20Framework%204.8-512BD4.svg)](#)

> A lightweight, zero-dependency, single-file Windows tray utility for instant encrypted LAN clipboard & file sync across two Windows PCs sharing a physical KVM switch.

单文件零依赖的轻量级 Windows 系统托盘工具，专门解决“**双 Windows 共用一台物理 KVM 时，切换后无法直接 `Ctrl+V` 粘贴对端文本/截图/文件**”的痛点，并针对**长期后台常驻、开机静默自启、免重复配置**做了完整强化。

- **获取方式**：从 [Releases](../../releases) 下载单个 `KvmClip.exe`，或运行 `./build.ps1` 本地秒级编译（基于 Windows 自带 `.NET Framework 4.8`，两台 Windows 10/11 电脑无需安装任何运行时）
- **免管理员运行**：原生 `TcpListener` + UDP 局域网发现，无需 `netsh http add urlacl`
- **局域网加密**：配对码经 PBKDF2 派生密钥，所有 TCP 帧均采用随机 Nonce 握手 + `AES-256-CBC` + `HMAC-SHA256` (Encrypt-then-MAC) 加密防篡改；支持可选的**对端设备指纹锁定**
- **隐私与安全**：自动跳过密码管理器敏感剪贴板标记（`ExcludeClipboardContentFromMonitorProcessing` / `Clipboard Viewer Ignore` / `CanIncludeInClipboardHistory=0`）；接收文件严防路径穿越、绝对路径、备用数据流与 Windows 保留名

---

## 推荐安装方式（单文件免命令行，长期常驻）

**只需一个文件**：从 Releases 下载（或运行 `./build.ps1` 编译生成）`KvmClip.exe`，复制到两台电脑，双击打开主界面即可完成全部配置：

1. 在 **「同步设置」** 中把两台电脑的**配对码改成完全一致**并点击「保存并应用」。
2. 点击顶部提示条或 **「系统与诊断」** 里的 **「一键启用常驻并放行防火墙」**（程序会自动完成：部署到固定目录 `%LOCALAPPDATA%\KvmClip\KvmClip.exe` → 开启 `--silent` 静默开机自启 → 弹出一次 UAC 放行专用网络 TCP/UDP 防火墙规则 → 自动重启切入常驻版）。

*(仍保留 [install.ps1](install.ps1) / [uninstall.ps1](uninstall.ps1) 供命令行批量部署或一键卸载使用。)*

如需卸载：

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
# 如连同配对配置与防火墙规则彻底删除：
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 -RemoveConfig -RemoveFirewall
```

---

## 长期常驻稳定性特性

- **配置防损坏自动恢复**：每次保存原子写入并自动维护 `config.json.bak`；主配置异常损坏时自动从 `.bak` 恢复并提醒，绝不静默生成新配对码导致失联。
- **睡眠唤醒 & 换网自恢复**：监听系统睡眠唤醒（`PowerModeChanged`）与网络变更（`NetworkAddressChanged`），自动重建 UDP 广播套接字并重连对端。
- **任务栏重建自恢复**：监听 `TaskbarCreated`，`explorer.exe` 重启后自动重新挂载托盘图标。
- **DHCP IP 漂移兜底**：自动记住最近一次验证通过的对端 `DeviceId` / 主机名 / IP；失联时按 `UDP 发现 → 手动 IP → 记忆 IP → 主机名 DNS 解析` 顺序自动重连。
- **最近接收历史（最多 10 条）**：右键托盘 →「最近接收历史」，误覆盖时点一下即可恢复到剪贴板（不占大内存，最多保留 2 张 ≤ 4 MB 的历史图）。
- **连接诊断与自检**：右键托盘 →「连接诊断与自检…」，一键检查固定目录、自启有效性、网络配置（Private/Public）、防火墙规则、多网卡/虚拟网卡、配对码不一致以及**双机时钟偏差（`KVCK` 认证级检测）**，并提供管理员一键修复防火墙按钮。

---

## 托盘图标状态 & 快捷键

- **绿点**：对端在线（右键显示对端名称与延迟）
- **灰点**：正在搜索对端 / 对端离线
- **青点**：正在传输数据
- **琥珀点**：已暂停同步

| 快捷键 | 功能 |
| :--- | :--- |
| `Ctrl+Alt+V` | 有待拉取大文件时立即拉取；否则拉取对端最新剪贴板 |
| `Ctrl+Alt+C` | 手动推送当前剪贴板 |
| `Ctrl+Alt+P` | 暂停 / 恢复同步 |

---

## 三种同步模式（右键托盘「同步模式」切换）

1. **全自动（默认）**：文本、截图、小文件（默认 ≤ 50 MB）及文件夹实时推送，无论物理 KVM 是否触发 USB 事件都可切机直粘；大文件只发通知，按 `Ctrl+Alt+V` 拉取。
2. **混合模式**：文本、截图实时同步；文件在 KVM 切入目标电脑时自动按需拉取。
3. **纯 KVM 切换模式**：平时零网络流量，仅在检测到已绑定的 KVM USB 设备重新接入时才拉取对端最新剪贴板。

右键托盘 →「学习 KVM 切换设备…」，按 KVM 切走再切回即可测试你的硬件是否触发 USB 接入事件。

---

## 重新编译与自动化自检

```powershell
# 重新编译单文件 exe（使用 Windows 自带 csc.exe，无需安装 SDK）
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 运行加密、配置备份恢复、时钟偏差、身份锁定与双节点回环传输自检
.\dist\KvmClip.exe --self-test
```

## 开源协议

基于 [MIT License](LICENSE) 开源。

欢迎提交 Issue 与 PR！后续计划（Phase 3）：引入 Windows OLE 延迟渲染（`IDataObject` + `CFSTR_FILEDESCRIPTORW` + `IStream`），让 GB 级大文件也支持直接 `Ctrl+V` 触发系统原生进度条按需流式传输。
