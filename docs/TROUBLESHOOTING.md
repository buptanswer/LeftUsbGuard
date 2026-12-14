# LeftUsbGuard 故障排查

## 1. 关闭窗口后程序去哪了？为什么看不到托盘图标？

### 预期行为

LeftUsbGuard 是后台硬件哨兵。单击主窗口右上角的 **×** 只会隐藏窗口（不是退出），监测引擎、定时探针、事件持久化和系统事件订阅会继续运行。托盘图标是一个深色圆环包着的彩色圆点：

| 颜色 | 状态 |
|---|---|
| 绿色 | 健康稳定 / 尚未发现异常 |
| 黄色 | 轻度预警 |
| 红色 | 严重异常，建议查看时间线并导出诊断报告 |

### Windows 11 的 `^` 隐藏图标面板

Windows 11 默认把新应用的托盘图标放进 **任务栏右下角的 `^` 隐藏图标面板**，不直接显示在时钟旁边。这是系统设置，不是程序没启动。确认进程仍在（任务管理器有 `LeftUsbGuard.exe`）后：

1. 点击任务栏右下角的 `^`，在弹出面板找到 LeftUsbGuard 的圆点图标，悬停应显示类似 `左侧 USB 2.0[健康] 空闲 报错:0` 的 tooltip；
2. **把图标按住拖到任务栏上**即可固定在系统托盘；Windows 会记住这个选择；
3. 也可以在 `设置 → 个性化 → 任务栏 → 其他系统托盘图标` 把 LeftUsbGuard 打开；
4. 如果只是想马上回主窗口，再次运行 `LeftUsbGuard.exe` 即可——它会把唤醒信号发给已经运行的实例，然后自行退出，不会启动第二套监测。

v2.2.0 起，首次隐藏主窗口会弹出深色的“仍在后台运行”引导，可直接点「打开任务栏设置」；这个引导只出现一次，状态记录在 `%LocalAppData%\LeftUsbGuard\config.json` 的 `TrayHintShown`。之后首次关闭同一会话时只显示不打扰的托盘气泡（受 Windows 通知设置/勿扰模式影响）。

### 彻底退出

右键实际托盘图标 →「退出程序」。只关闭可见窗口不会退出。在任务管理器中强制结束进程也能停止，但系统托盘可能短暂留下“幽灵图标”，鼠标划过或重启 Explorer 后消失。

## 2. exe 在当前源码目录运行时就是完全没有托盘图标

请先确认是否为**运行位置/文件完整性标签**问题，而不是上面的系统折叠：

1. 按 `Win+R` → `icacls "<exe 的完整路径>"`，观察输出是否带有 `Mandatory Label\Low Mandatory Level`；
2. 如果带有 `Low Mandatory Level`，说明这个 exe 位于受沙箱/安全策略约束的工作区（例如被 Codex/DSH 等沙箱工具标记过的目录），文件继承了低完整性标签。Windows Shell 可能因此不把它的托盘图标注册到通知区域，即使 WinForms 的 `NotifyIcon.Visible` 已经是 `true`、窗体图标和任务栏应用按钮都正常。
3. 解决办法：不要直接运行沙箱工作区里的构建产物，也不建议关闭安全软件或手工改写系统权限。将 **正常下载的发布 exe** 或重新编译后的 exe 复制到一个普通用户目录再运行，例如：
   - `C:\Users\<你>\Desktop\LeftUsbGuard\LeftUsbGuard.exe`
   - `%LocalAppData%\Programs\LeftUsbGuard\LeftUsbGuard.exe`

   用普通 `Copy-Item` 复制到普通目录通常会生成不带 Low 标签的新文件；`icacls` 输出里若不再出现 `Mandatory Label\Low Mandatory Level`，再启动并点击 `^` 应能看到圆点图标。
4. 若之前设过「开机静默自启」，搬到普通目录后在新位置运行一次程序：旧路径已经不存在时程序会把自启项迁移到新位置；若旧位置还在，取消/重新勾选「开机静默自启」即可指向当前 exe。

> 源码目录本身的沙箱 ACL 属于开发环境边界；本项目不会在程序里篡改目录权限。发布到 GitHub Release 并由用户下载/复制到普通目录的二进制不受此影响。

## 3. 点击 exe 显示 “Windows protected your PC / Unknown publisher”

这是 SmartScreen 对**未签名的下载文件**的发布者信誉提示，不是 LeftUsbGuard 自己的弹窗。原因、SHA-256 校验步骤、信任后如何运行以及彻底消除提示所需的代码签名流程，见 [SECURITY.md](../SECURITY.md)。

## 4. `--minimized` 或开机自启时窗口闪现

程序用 `--minimized` 时在 `SetVisibleCore` 中保持窗体不可见，同时创建消息循环所需句柄接收设备与托盘通知，不应出现主窗。若看到的是刚才手动启动过的可视图标，请先通过托盘右键退出旧实例或检查启动参数是否真的是 `--minimized`。自启注册表位置：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值名 `LeftUsbGuard`。

## 5. 监控数据在哪里？怎么备份/清空？

数据在 `%LocalAppData%\LeftUsbGuard\`：

- `config.json`：目标端口、阈值、通知/自启相关界面状态与引导标记；
- `events.jsonl`：近 30 天/有界行数的 JSONL 时间线；
- `crash.log`：仅当 UI 线程或托盘引导发生未处理异常时记录（排查后可删除）。

清空历史前建议关闭程序并备份该目录；主界面「清空历史日志」不影响已绑定的目标端口。不要在不信任的来源运行同名 exe，也不需要向任何人提供你的事件日志，除非你自愿用于售后或问题报告。
