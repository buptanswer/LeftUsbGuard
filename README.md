# LeftUsbGuard — Windows 物理 USB 端口健康哨兵

> **轻量、零依赖、反作弊安全的 Windows 物理 USB 接口健康监测与故障诊断工具。**  
> 单个 ~135 KB 原生可执行文件，无需安装任何运行库或管理员权限，精准锁定任意一个物理 USB 接口，实时捕获瞬断重连、静默总线复位、速度降级与静默刷屏的 `disk 51 / 11 / 153 / 157` 存储 I/O 报错。

---

## 为什么做这个工具？

很多笔记本或台式机的单个 USB 口在长期使用后，容易出现 **触点氧化、虚焊、D+/D- 接触不良或供电裕量收紧** 等隐性故障，表现为：

- **插读卡器 / U 盘**：看似能识别，实则 Windows 系统日志后台静默疯狂刷屏上千条 `disk 51`（分页 I/O 错）或 `disk 153`（I/O 超时重试），随时面临拷贝卡死、掉盘或文件损坏；
- **插电竞鼠标 2.4G 接收器**：对局中偶尔出现 0.2~1 秒的神秘“微断流”或光标顿挫，既难以肉眼确认是端口问题还是无线干扰，又不敢在 **腾讯 ACE / Vanguard / EAC** 等反作弊环境下随便开全局鼠标钩子测试工具；
- **故障定界与售后举证难**：系统自带的事件查看器日志繁杂且无法区分是哪个物理口导致的，想判断“是接口坏了还是外设坏了”，或给厂商售后提供可复现的时间线证据，非常痛苦。

**LeftUsbGuard** 最初诞生于对 **机械革命 无界15X (AMD R7-8845HS)** 机身左侧 USB 2.0 口的深度排障，现已重构升级为 **通用版 v2.0**——开箱即支持 **任意 Windows 10/11 电脑的任意物理 USB 端口（主板 Root Hub 或外置拓展坞集线器）**，并保留对无界15X 左侧 USB 2.0 口的自动识别。

---

## 核心特性

### 1. 物理级端口锁定 &「插拔自动定位」向导
- 通过 Win32 `SetupAPI` + `CfgMgr32` + `IOCTL_USB_GET_NODE_INFORMATION` 枚举本机所有物理 USB Hub 与端口，自动过滤虚拟软件 USB Hub。
- 内置 **「插拔自动定位」** 模式：无需了解复杂的 PCI/ACPI 路径，只需在向导中插拔一次任意 U 盘或鼠标接收器，软件即可毫秒级高亮锁定对应物理口（支持自定义端口别名，方便左口/右口 A/B 对比测试）。
- 仅追踪你锁定的单个物理口，绝不因其他 USB 口、内置蓝牙、摄像头或内部 NVMe SSD 的无关事件而误报。

### 2. 六维硬件健康实时监测
1. **瞬断重连与频繁闪断**：监听 `WM_DEVICECHANGE`（USB + HID）叠加串行化硬件探针，精准捕获同设备短时断开重连（含电竞鼠标亚秒级隐形闪断）及时间窗口内的连续闪断。
2. **静默总线复位**：通过轻量级 `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX` 心跳监测设备 USB 总线地址（`DeviceAddress`）异常跳变及 `DeviceReset` 状态。
3. **存储 I/O 报错爆发聚合 (`disk 51 / 11 / 153 / 157`)**：实时订阅 Windows `System` 事件日志，采用纯 Win32 `IOCTL_STORAGE_GET_DEVICE_NUMBER`（零 WMI 开销、无需管理员）将目标口存储设备精确映射至 `HarddiskN` 与盘符，自动聚合刷屏报错并分级预警。
4. **枚举失败 / 过流 / 速度降级**：结合 `EX` 与 `EX_V2` IOCTL 检测 `FailedEnumeration`、`Overcurrent`、`NotEnoughPower`、枚举超时卡死、`Code 43` 等硬件异常码（自动过滤 `Code 47` 安全弹出与瞬态 `DeviceEnumerating` 误报），并支持检测 USB 2.0 高速存储降速至 12 Mbps 以及 USB 3.x 设备在 USB 3.x 口上降速至 USB 2.0。
5. **睡眠 / 现代待机唤醒宽限**：订阅 `PowerModeChanged`，系统休眠唤醒后自动启用 10 秒总线恢复宽限期，杜绝 Modern Standby 唤醒时的瞬断误报。
6. **一键导出 Markdown 诊断报告**：汇总端口 PCI/ACPI 硬件信息、实时快照、7 天统计与异常时间线，直接用于深度排障或作为 **笔记本售后质保举证材料**。

### 3. 反作弊 100% 友好的电竞鼠标稳定度示波自测
- 按需在独立前台窗口内使用标准 Windows **Foreground Raw Input**（`dwFlags = 0`，不注册 `WH_MOUSE_LL` 全局鼠标钩子、不注入进程、关闭窗口立即 `RIDEV_REMOVE` 卸载）。
- 采用 `Stopwatch.GetTimestamp()` 微秒级高精度计时，支持 **125 Hz ~ 8000 Hz** 高回报率电竞鼠标，过滤纯按键/滚轮包，实时绘制 **帧间隔示波图** 并统计 **实时 Hz / 峰值 Hz / 平均间隔 / P99 / 最大间隔 / 微卡顿 (>25ms) / 严重断流 (>60ms)**。

### 4. 现代深色托盘仪表盘
- 原生 Windows 10/11 深色标题栏（`DwmSetWindowAttribute`）、Per-Monitor V2 高分屏 DPI 自适应、无闪烁自绘深色时间线。
- 支持事件级别筛选、关键字搜索、双击详情弹窗与一键复制、全阈值参数可视化配置、托盘红/黄/绿状态灯与开机静默自启（自动校验注册表路径有效性）。

---

## 快速开始

### 方式一：直接下载预编译版本（推荐）
前往本仓库 [Releases](../../releases) 页面下载最新的 `LeftUsbGuard.exe`（仅 ~135 KB，绿色单文件，双击即用）。

### 方式二：零依赖源码编译
任意 Windows 10 / 11 电脑均自带 `.NET Framework 4.x` 编译器（`csc.exe`），**无需安装 Visual Studio 或 .NET SDK**，在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunSelfTest
```

编译成功后将在当前目录生成 `LeftUsbGuard.exe` 并自动执行内置硬件自检。

---

## 命令行参数

| 参数 | 说明 |
|---|---|
| *(无参数)* | 启动图形界面监控仪表盘（单实例运行，重复启动自动唤起已有窗口） |
| `--minimized` / `-m` | 静默启动并最小化至系统托盘（开机自启使用此参数） |
| `--probe` | 对当前已绑定的目标端口执行一次硬件探测，输出结果并写入 `%LocalAppData%\LeftUsbGuard\last_probe.txt` |
| `--list-ports` | 枚举并打印本机所有物理 USB Hub、端口号、规格能力、PCI 路径与当前接入设备 |
| `--selftest` | 运行自动化自检（配置序列化、异常码分类、USB 拓扑枚举、内部磁盘识别、报告生成） |
| `--help` / `-h` | 显示命令行帮助 |

---

## 数据存储位置

所有配置与历史日志均保存在当前用户目录，不污染程序目录，卸载直接删除即可：

- 目录：`%LocalAppData%\LeftUsbGuard\`
  - `config.json`：目标物理端口绑定信息与监测阈值配置（原子写入）
  - `events.jsonl`：近 30 天监测时间线持久化记录
  - `last_probe.txt`：最近一次 `--probe` 诊断快照
  - `crash.log`：仅在发生未捕获异常时生成的崩溃日志

---

## 项目结构

```text
LeftUsbGuard/
├── assets/
│   ├── app.ico                  # 多分辨率矢量生成应用图标 (16/32/48/256px)
│   └── app.manifest             # PerMonitorV2 DPI 声明 & Win10/11 兼容性清单
├── scripts/
│   └── generate_icon.ps1        # 图标生成脚本 (GDI+ PNG-in-ICO)
├── src/
│   ├── AssemblyInfo.cs          # 程序集版本与元数据
│   ├── Models.cs                # 配置模型、端口快照、线程安全原子持久化与 Markdown 报告生成
│   ├── NativeUsb.cs             # Win32 SetupAPI / CfgMgr32 / USB & Storage IOCTL / DWM 深色标题栏
│   ├── UsbMonitorEngine.cs      # 串行化探测状态机、睡眠宽限、事件日志订阅与突发错误聚合引擎
│   ├── Theme.cs                 # 深色主题配色、字体池、自绘状态图标与无闪烁 DarkListView
│   ├── MainForm.cs              # 主监控仪表盘、搜索筛选、系统托盘与开机自启管理
│   ├── PortPickerDialog.cs      # USB 拓扑浏览器与「插拔自动定位」向导
│   ├── SettingsDialog.cs        # 监测阈值与心跳参数设置窗口
│   ├── MouseStabilityDialog.cs  # 前台 Raw Input 微秒级鼠标回报率与帧间隔示波自测窗口
│   └── Program.cs               # 单实例入口、全局异常捕获与 CLI 模式分发
├── .github/workflows/build.yml  # GitHub Actions 自动编译与自检 CI
├── build.ps1                    # 一键零依赖编译脚本
└── LICENSE                      # MIT License
```

---

## 反作弊与隐私说明

- **零全局钩子**：后台运行时**绝不**安装 `SetWindowsHookEx`（`WH_MOUSE_LL` / `WH_KEYBOARD_LL`），不读取键盘按键，不注入任何进程内存，不加载任何内核驱动。
- **纯本地离线**：无任何网络请求、无遥测数据上传，所有硬件探测均调用 Windows 官方只读用户态 API（`SetupAPI`、`CfgMgr32`、`DeviceIoControl`、`EventLogWatcher`）。

---

## License

本项目基于 [MIT License](LICENSE) 开源。
