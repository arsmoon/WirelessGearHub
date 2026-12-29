# 无线外设中心 (Wireless Gear Hub)

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)
![WPF](https://img.shields.io/badge/UI-Windows%2011%20Fluent%20Design%202-0067C0)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6)
![Version](https://img.shields.io/badge/Version-v2.1.0-6CCB5F)

专为多品牌无线外设玩家打造的轻量级 **Windows 11 原生风格**电量、连接状态与每日使用时长监控中心。

---

## 核心特性

### 1. 单一托盘入口 + 任务栏内嵌独立设备条
- 在 Windows「其他系统托盘图标」中**只需要设置这一个软件**，避免每个设备各自占一个独立托盘项。
- 所有设备的独立任务栏图标、紧凑模式（隐藏百分比仅显示图标与微进度条）、激活/停用开关均在软件内部统一管理。
- 任务栏设备条以 `WS_CHILD` 方式直接挂载于 `Shell_TrayWnd`，点击 Windows 11 任务栏展开箭头 `^`、开始菜单或切换窗口时**不会跟随消失或被遮挡**。

### 2. 多品牌原生协议直读
- **ROG**：Omni 接收器、SpeedNova 2.4G 耳机、无线/有线鼠标与键盘
- **Razer 雷蛇**：Synapse 4 / Synapse 3 状态同步及原生 HID Feature 直读
- **飞智 Flydigi**：HID V1 / V2 (`5A A5`) 协议直读（八爪鱼 / 黑武士及联名款），自动过滤充电底座 (`CD2`)，并基于真实按键/扳机/摇杆阈值判定活跃状态，避免霍尔摇杆静置微抖动虚增时长
- **Logitech 罗技**：HID++ 1.0 / 2.0 (`0x1000` / `0x1001` / `0x1004`) 统一电量协议
- **ATK / VGN / VXE**：CompX 17B / Evision 32B 无线键鼠协议
- **Sony INZONE & 主机手柄**：INZONE H9 / H9 II / H5 / Buds 接收器协议，以及 DualSense / DualShock 4 / Switch Pro / XInput 手柄
- **水月雨 Moondrop**：GM01 PRO 无线游戏耳机 HID 直读
- **Windows 蓝牙与通用自动发现**：严格校验实时连接状态 (`DEVPKEY_Device_IsConnected`)，杜绝设备断开后系统缓存导致的假在线

### 3. 硬件自适配向导
- 内置常用协议模板一键试探与**电量字节二次差分反推器**。
- 支持自定义 `protocols.json` 规则导入、导出与剪贴板分享。

### 4. 极致低内存与零泄漏架构 (`v2.1.0`)
- **后台静默物理内存仅 ~13–30 MB**（相比硬件渲染默认方案下降约 89%）：启动启用 `RenderMode.SoftwareOnly`，静默态不加载 NVIDIA/Direct3D 驱动模块；快捷浮窗与主界面均按需懒加载、关闭即真实销毁并回收工作集。
- **零内核句柄泄漏防护**：内置 `HidSafeOpener` 预检机制与描述符缓存，规避 `HidSharp 2.1.0` 在访问独占键鼠节点失败时的事件句柄泄漏。
- **事件驱动低占用**：WASAPI `IMMNotificationClient` 事件驱动音频缓存 + 按实际 `VendorID` 动态调度轮询 + 零常驻线程 IPC 监听，后台空闲 CPU `< 0.2%`。

---

## 快速安装与使用

### 方式一：直接下载安装包（推荐）
前往 [Releases](../../releases/latest) 下载 `WirelessGearHub-Update-v2.1.0-win-x64.exe`：
- 文件名含 `Update`，双击自动进入 Windows 11 安装 / 原地升级向导（完整保留现有配置与今日使用统计）。

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--silent` | 静默启动至系统托盘与任务栏设备条（开机自启默认使用） |
| `--install` / `--update` | 启动安装或升级向导 |
| `--uninstall` | 卸载并清理自启动项、快捷方式与程序文件 |
| `--probe [--out <path>]` | 执行一次硬件探测并导出 JSON 报告 |

---

## 从源码构建

环境要求：Windows 10/11 x64、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```powershell
# Release 编译
dotnet build -c Release

# 发布自包含单文件 exe（win-x64）
dotnet publish -c Release -r win-x64 -o publish
```

生成的 `publish\WirelessGearHub.exe` 可直接运行；将其复制并重命名为 `WirelessGearHub-Update-v2.1.0-win-x64.exe` 即可作为安装/升级包分发。

---

## 项目结构

```text
WirelessGearHub/
├── Assets/              # 应用图标资源
├── Converters/          # WPF 值转换器与缓存矢量图标/画刷
├── Models/              # 配置、状态模型与原子 JSON 存储
├── Services/
│   ├── Backends/        # 各品牌 HID / 蓝牙 / XInput / WASAPI 后端
│   ├── HidSafeOpener.cs # 安全 HID 打开预检与描述符缓存
│   ├── MemoryOptimizer.cs # 延迟压缩 GC 与工作集修剪
│   ├── PeripheralMonitorService.cs # 核心轮询与设备状态调度
│   ├── SelfAdaptProbeService.cs    # 硬件自适配模板探测与字节反推
│   ├── ThemeService.cs  # Win11 明暗主题、系统强调色与 Mica/Acrylic
│   └── TrayIconManager.cs # 单一系统托盘图标管理
├── Themes/              # Win11 Fluent Design 2 样式与主题令牌
└── Views/               # 主界面、任务栏独立设备条、快捷浮窗与安装向导
```
