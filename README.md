# LeftUsbGuard — Windows 物理 USB 端口健康哨兵

> **轻量、零依赖、反作弊安全的 Windows 物理 USB 接口健康监测与故障诊断工具。**  
> 单个原生可执行文件，无需安装任何额外运行库或管理员权限，精准锁定任意一个物理 USB 接口，实时捕获瞬断重连、静默总线复位、速度降级与静默刷屏的 `disk 51 / 11 / 153 / 157` 存储 I/O 报错；支持 x64 与 ARM64（AnyCPU）。

---

## 为什么做这个工具？

很多笔记本或台式机的单个 USB 口在长期使用后，容易出现 **触点氧化、虚焊、D+/D- 接触不良或供电裕量收紧** 等隐性故障，表现为：

- **插读卡器 / U 盘**：看似能识别，实则 Windows 系统日志后台静默疯狂刷屏上千条 `disk 51`（分页 I/O 错）或 `disk 153`（I/O 超时重试），随时面临拷贝卡死、掉盘或文件损坏；
- **插电竞鼠标 2.4G 接收器**：对局中偶尔出现 0.2~1 秒的神秘“微断流”或光标顿挫，既难以肉眼确认是端口问题还是无线干扰，又不敢在 **腾讯 ACE / Vanguard / EAC** 等反作弊环境下随便开全局鼠标钩子测试工具；
- **故障定界与售后举证难**：系统自带的事件查看器日志繁杂且无法区分是哪个物理口导致的，想判断“是接口坏了还是外设坏了”，或给厂商售后提供可复现的时间线证据，非常痛苦。

**LeftUsbGuard** 最初诞生于对 **机械革命 无界15X (AMD R7-8845HS)** 机身左侧 USB 2.0 口的深度排障，现已重构升级为 **通用版 v2.1**——开箱即支持 **任意 Windows 10/11 电脑的任意物理 USB 端口（主板 Root Hub 或外置拓展坞集线器）**，并保留对无界15X 左侧 USB 2.0 口的自动识别。

---

## v2.1.0 更新要点

- **修复 `disk 153 / 157` 漏报**：从系统事件属性读取 `\Device\HarddiskNN\...` 设备路径，消息文本中没有路径时也能正确关联目标端口；I/O 报错洪峰自动合并（首波与控制器错误 `11` / 意外掉盘 `157` 立即上报，后续洪峰最多每 10 秒聚合一条）。
- **物理接口配对通道**：通过 `IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES` 识别固件上报的 USB 2.0 ⇄ USB 3.x 配对逻辑口与 Type-C 接口。锁定配对中的任意一个逻辑口后，设备在两条通道间重新枚举（例如 USB 3.x 降级到 USB 2.0）时会自动跟随，不再误判成“端口空了/设备拔了”。
- **监测状态机修复**：连接错误直接进入硬件异常时也会正确记录断开上下文；`DeviceReset` 后不再重复计数“静默总线复位”；快速更换为另一台设备会明确记录断开/接入；设备在配对通道间切换会单独提示。
- **检测与持久化修复**：时间戳统一使用不受系统日历影响的格式；`events.jsonl` 超过 2500 行时正确裁剪并保持返回结果一致；目标端口切换会清空待聚合磁盘错误和本次统计，便于 A/B 对比（历史日志保留）。
- **界面与性能**：修复 125% / 150% / 200% 等系统缩放下窗体和控件未同步缩放造成的界面裁切（按系统 DPI 显式缩放窗体、补齐布局列约束并缩放列表列宽）；端口选择器的拓扑枚举和“插拔自动定位”轮询改为后台执行，不再阻塞 UI；切换端口时别名会按新端口自动重建，用户手动改写的别名才会保留；开机静默自启不再闪现窗口，旧路径失效且原文件不存在时自动修复自启项。
- **鼠标自测更准确**：前台 Raw Input 只锁定首个移动设备，触摸板和另一只鼠标不会混入统计；HID 重连是否标红与其他设备统一遵循“严重瞬断阈值”，减少手动拔插造成的误报。
- **工程化**：构建改为 AnyCPU（x64 / ARM64），新增 `--version`，命令行统一 UTF-8 输出，构建脚本支持 `csc.exe` 路径回退。

---

## 核心特性

### 1. 物理级端口锁定 &「插拔自动定位」向导
- 通过 Win32 `SetupAPI` + `CfgMgr32` + `IOCTL_USB_GET_NODE_INFORMATION` 枚举本机所有物理 USB Hub 与端口，自动过滤虚拟软件 USB Hub。
- 读取 USB 集线器的连接器属性，识别 Type-C 与成对的 USB 2.0 / SuperSpeed 逻辑通道（界面以 `Port #1 ⇄ #2` 标注）；只要固件上报了配对关系，两条逻辑通道就会被当作同一个物理接口联合监测。
- 内置 **「插拔自动定位」** 模式：无需了解复杂的 PCI/ACPI 路径，只需在向导中插拔一次任意 U 盘或鼠标接收器，软件即可毫秒级高亮锁定对应物理口（支持自定义端口别名，方便左口/右口 A/B 对比测试）。
- 仅追踪你锁定的单个物理口，绝不因其他 USB 口、内置蓝牙、摄像头或内部 NVMe SSD 的无关事件而误报。

### 2. 六维硬件健康实时监测
1. **瞬断重连与频繁闪断**：监听 `WM_DEVICECHANGE`（USB + HID）叠加串行化硬件探针，精准捕获同设备短时断开重连（含电竞鼠标亚秒级隐形闪断）及时间窗口内的连续闪断。
2. **静默总线复位**：通过轻量级 `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX` 心跳监测设备 USB 总线地址（`DeviceAddress`）异常跳变及 `DeviceReset` 状态。
3. **存储 I/O 报错爆发聚合 (`disk 51 / 11 / 153 / 157`)**：实时订阅 Windows `System` 事件日志，采用纯 Win32 `IOCTL_STORAGE_GET_DEVICE_NUMBER`（零 WMI 开销、无需管理员）将目标口存储设备精确映射至 `HarddiskN` 与盘符；从事件属性优先解析磁盘路径，自动聚合刷屏报错并分级预警。
4. **枚举失败 / 过流 / 速度降级**：结合 `EX` 与 `EX_V2` IOCTL 检测 `FailedEnumeration`、`Overcurrent`、`NotEnoughPower`、枚举超时卡死、`Code 43` 等硬件异常码（自动过滤 `Code 47` 安全弹出与瞬态 `DeviceEnumerating` 误报），并支持检测 USB 2.0 高速存储降速至 12 Mbps 以及 USB 3.x 设备在 USB 3.x 物理接口（含配对通道）上降速至 USB 2.0。
5. **睡眠 / 现代待机唤醒宽限**：订阅 `PowerModeChanged`，系统休眠唤醒后自动启用 10 秒总线恢复宽限期，杜绝 Modern Standby 唤醒时的瞬断误报。
6. **一键导出 Markdown 诊断报告**：汇总端口 PCI/ACPI 硬件信息、目标/活跃/配对通道、实时快照、7 天统计与异常类型分布、异常时间线，直接用于深度排障或作为 **笔记本售后质保举证材料**。

### 3. 反作弊 100% 友好的电竞鼠标稳定度示波自测
- 按需在独立前台窗口内使用标准 Windows **Foreground Raw Input**（`dwFlags = 0`，不注册 `WH_MOUSE_LL` 全局鼠标钩子、不注入进程、关闭窗口立即 `RIDEV_REMOVE` 卸载）。
- 自动锁定首个产生位移的鼠标设备，避免触摸板或第二只鼠标污染数据；点「清零重测」即可重新选择设备。
- 采用 `Stopwatch.GetTimestamp()` 微秒级高精度计时，支持 **125 Hz ~ 8000 Hz** 高回报率电竞鼠标，过滤纯按键/滚轮包，实时绘制 **帧间隔示波图** 并统计 **实时 Hz / 峰值 Hz / 平均间隔 / P99 / 最大间隔 / 微卡顿 (>25ms) / 严重断流 (>60ms)**。

### 4. 现代深色托盘仪表盘
- 原生 Windows 10/11 深色标题栏（`DwmSetWindowAttribute`）、Per-Monitor V2 清单与高 DPI 窗体/控件缩放、无闪烁自绘深色时间线。
- 端口列表与插拔定位在后台枚举，界面不卡顿；支持事件级别筛选、关键字搜索、双击详情弹窗与一键复制、全阈值参数可视化配置、托盘红/黄/绿状态灯。
- 开机静默自启（不闪现窗口，自动校验注册表路径；旧文件已不存在时自动迁移自启项）、关闭窗口提示每个会话仅弹一次。

---

## 快速开始

### 方式一：直接下载预编译版本（推荐）
前往本仓库 [Releases](../../releases) 页面下载最新的 `LeftUsbGuard.exe`（绿色单文件，双击即用）。

### 方式二：零依赖源码编译
任意 Windows 10 / 11 电脑均自带 `.NET Framework 4.x` 编译器（`csc.exe`），**无需安装 Visual Studio 或 .NET SDK**，在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunSelfTest
```

编译成功后将在当前目录生成 `LeftUsbGuard.exe` 并自动执行内置硬件自检。
输出为 AnyCPU 程序：在 x64 Windows 上以 64 位运行，在 ARM64 Windows 上可使用原生 ARM64 运行环境；无需管理员权限。

---

## 命令行参数

| 参数 | 说明 |
|---|---|
| *(无参数)* | 启动图形界面监控仪表盘（单实例运行，重复启动自动唤起已有窗口） |
| `--minimized` / `-m` | 静默启动并最小化至系统托盘（开机自启使用此参数） |
| `--probe` | 对当前已绑定的目标端口执行一次硬件探测，输出结果并写入 `%LocalAppData%\LeftUsbGuard\last_probe.txt` |
| `--list-ports` | 枚举并打印本机所有物理 USB Hub、端口号、规格能力、PCI 路径与当前接入设备 |
| `--selftest` | 运行自动化自检（版本一致性、配置归一化、异常码分类、USB 拓扑/配对枚举、内部磁盘识别、时间戳与磁盘事件解析、报告生成） |
| `--version` / `-v` | 输出版本号 |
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
│   ├── NativeUsb.cs             # Win32 SetupAPI / CfgMgr32 / USB 连接器配对 & Storage IOCTL / DWM 深色标题栏
│   ├── UsbMonitorEngine.cs      # 串行化探测状态机、睡眠宽限、事件日志订阅与突发错误聚合引擎
│   ├── Theme.cs                 # 深色主题配色、字体池、自绘状态图标与无闪烁 DarkListView
│   ├── MainForm.cs              # 主监控仪表盘、搜索筛选、系统托盘与开机自启管理
│   ├── PortPickerDialog.cs      # USB 拓扑浏览器与「插拔自动定位」向导
│   ├── SettingsDialog.cs        # 监测阈值与心跳参数设置窗口
│   ├── MouseStabilityDialog.cs  # 前台 Raw Input 微秒级鼠标回报率与帧间隔示波自测窗口
│   └── Program.cs               # 单实例入口、全局异常捕获与 CLI 模式分发
├── .github/workflows/build.yml  # GitHub Actions 自动编译与自检 CI
├── build.ps1                    # 一键零依赖编译脚本（AnyCPU，自动查找 csc.exe）
└── LICENSE                      # MIT License
```

---

## 反作弊与隐私说明

- **零全局钩子**：后台运行时**绝不**安装 `SetWindowsHookEx`（`WH_MOUSE_LL` / `WH_KEYBOARD_LL`），不读取键盘按键，不注入任何进程内存，不加载任何内核驱动。
- **纯本地离线**：无任何网络请求、无遥测数据上传，所有硬件探测均调用 Windows 官方只读用户态 API（`SetupAPI`、`CfgMgr32`、`DeviceIoControl`、`EventLogWatcher`）。

---

## License

本项目基于 [MIT License](LICENSE) 开源。
