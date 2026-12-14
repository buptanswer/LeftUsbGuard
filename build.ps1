param(
    [switch]$RunSelfTest,
    [string]$OutputPath
)

$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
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
    "/platform:x64",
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

if ($RunSelfTest) {
    Write-Output ""
    $testOutput = (& $outExe --selftest | Out-String)
    $code = $LASTEXITCODE
    Write-Output $testOutput.TrimEnd()
    if ($code -ne 0) {
        throw "Self-test failed with exit code $code"
    }
}
