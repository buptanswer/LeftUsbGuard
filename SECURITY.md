# 安全、SmartScreen 与可信发布

## 当前签名状态

`LeftUsbGuard.exe` 当前是 **未签名的开源构建**（Authenticode 状态为 `NotSigned`，发布者显示为 `Unknown publisher`）。程序本身不访问网络、不上传遥测；全部源码在本仓库公开，可使用根目录的 `build.ps1` 自行编译和审计。

## 为什么 Windows 会显示 SmartScreen？

从网络下载的 exe 会带有 Mark-of-the-Web。若它没有受信任的 Authenticode 签名、文件哈希在 Microsoft SmartScreen 信誉库中没有记录（新发布或小众开源软件很常见），SmartScreen 就会提示：

> Windows protected your PC — Microsoft Defender SmartScreen prevented an unrecognized app from starting.

这是一个基于发布者身份与信誉的提醒，**并不是“已确认病毒”的结论，也不证明程序安全**。

若你从本仓库 Releases 下载并确认信任作者：

1. 核对下方 SHA-256，与同一次 Release 附带的 `SHA256SUMS.txt`（或 GitHub Release 资产列表中显示的 digest）比较；
2. 确认一致后可在 SmartScreen 窗口选择 **More info → Run anyway**；
3. 若不接受运行未签名程序的风险，请不要绕过提示，改为自行检查源码、编译。

不需要、也不建议为了运行本程序而全局关闭 Defender SmartScreen 或杀毒软件。

## 校验发布文件

每次 CI 构建后会生成 `SHA256SUMS.txt`，内容形如：

```text
<64 位小写十六进制 SHA-256>  LeftUsbGuard.exe
```

把 `LeftUsbGuard.exe` 与 `SHA256SUMS.txt` 下载到同一个文件夹，在 PowerShell 中执行：

```powershell
$expected = ((Get-Content .\SHA256SUMS.txt -Raw).Trim() -split '\s+')[0]
$actual = (Get-FileHash .\LeftUsbGuard.exe -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -eq $expected) { "OK: 文件完整性校验通过" } else { "MISMATCH: 请勿运行，重新下载" }
```

哈希由编译该二进制的同一 GitHub Actions 工作流生成，并随构建产物上传；它用于发现下载损坏或被替换，不代替代码签名。GitHub 账户和 Release 附件仍是你需要信任的根。

## 怎样才能不再显示 Unknown publisher？

需要对发布 exe 进行受信任的 Authenticode 代码签名：

- 从受信任 CA 获取代码签名证书（组织/个人验证或受信任的云签名服务），私钥必须受保护；
- 在 `build.ps1` 编译之后、上传 Release 之前用 `signtool.exe` 做 **带 RFC 3161 时间戳** 的签名，确保签名在证书过期后仍可验证；
- 不要把证书私钥或 PFX 密码提交到仓库，应放在 CI Secrets 中。

即使已签名，新证书仍可能短暂积累信誉；但签名会把“Unknown publisher”变成可验证的发布者身份，并在证书撤销/文件被篡改时被发现。本项目当前没有签名证书，因此不会声称 SmartScreen 提示已消除。

## 报告安全问题

如果你发现可能导致数据损坏、权限提升、隐私泄露或误报为安全的缺陷，请优先使用 GitHub 仓库的 **Security → Report a vulnerability** 私下报告，而不是在公开 Issue 中直接贴利用细节。请在报告里包含版本号、Windows 版本和最小复现步骤。
