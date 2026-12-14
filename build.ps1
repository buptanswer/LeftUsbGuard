param(
    [switch]$RunSelfTest,
    [string]$OutputPath
)

$ErrorActionPreference = "Stop"

$cscCandidates = @(
    (Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
    (Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe")
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    throw "csc.exe not found. Install .NET Framework 4.x or build on a Windows 10/11 machine."
}

$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $dir "src"
$assetsDir = Join-Path $dir "assets"
$manifestPath = Join-Path $assetsDir "app.manifest"
$iconPath = Join-Path $assetsDir "app.ico"
$iconGenScript = Join-Path $dir "scripts\generate_icon.ps1"

if (-not (Test-Path $iconPath) -and (Test-Path $iconGenScript)) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $iconGenScript
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $outExe = Join-Path $dir "LeftUsbGuard.exe"
} else {
    $outExe = $OutputPath
}

$sources = @(
    (Join-Path $srcDir "AssemblyInfo.cs"),
    (Join-Path $srcDir "Models.cs"),
    (Join-Path $srcDir "NativeUsb.cs"),
    (Join-Path $srcDir "UsbMonitorEngine.cs"),
    (Join-Path $srcDir "Theme.cs"),
    (Join-Path $srcDir "PortPickerDialog.cs"),
    (Join-Path $srcDir "SettingsDialog.cs"),
    (Join-Path $srcDir "MouseStabilityDialog.cs"),
    (Join-Path $srcDir "MainForm.cs"),
    (Join-Path $srcDir "Program.cs")
)

foreach ($s in $sources) {
    if (-not (Test-Path $s)) {
        throw "Missing source file: $s"
    }
}

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:anycpu",
    "/codepage:65001",
    "/utf8output",
    "/warn:4",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Management.dll",
    "/r:System.Runtime.Serialization.dll",
    "/r:System.Xml.dll"
)

if (Test-Path $manifestPath) {
    $cscArgs += "/win32manifest:$manifestPath"
}
if (Test-Path $iconPath) {
    $cscArgs += "/win32icon:$iconPath"
}

$cscArgs += $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Output ("Build succeeded: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)

# A sandboxed workspace may carry an inheritable Low integrity label. The compiler preserves it on
# the output, and Windows then refuses to register its notification-area icon. Do not hide the build
# output or alter its security descriptor here; just make the environment gotcha explicit.
try {
    $aclText = (& "$env:WINDIR\System32\icacls.exe" $outExe 2>$null | Out-String)
    if ($aclText -match 'Mandatory Label\\Low Mandatory Level') {
        Write-Warning ("Output inherited a Low integrity label from its workspace. Windows may not show " +
            "its tray icon when launched outside a sandbox. Copy the exe to a normal user directory before running.")
    }
}
catch { }

if ($RunSelfTest) {
    Write-Output ""
    $previousEncoding = [Console]::OutputEncoding
    try {
        # The exe emits UTF-8 for redirected output; Windows PowerShell 5.1 otherwise decodes it as OEM.
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $testOutput = (& $outExe --selftest | Out-String)
        $code = $LASTEXITCODE
        Write-Output $testOutput.TrimEnd()
    }
    finally {
        [Console]::OutputEncoding = $previousEncoding
    }
    if ($code -ne 0) {
        throw "Self-test failed with exit code $code"
    }
}
