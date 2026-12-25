<#
.SYNOPSIS
    安裝(或移除)KTISV 虛擬麥克風需要的元件 usbip-win2。

.DESCRIPTION
    Windows 上「其他程式能選的麥克風」一定要有核心驅動,而開著 Secure Boot 的電腦
    只載入 Microsoft 簽過的驅動。usbip-win2 的驅動有 Microsoft 硬體認證,所以不必
    開測試簽章、不必動憑證存放區。KTISV 透過它接上一支模擬的 USB 麥克風
    (見 engine\ktisv_engine\audio\usbmic.py)。

    這支腳本只做三件事:核對安裝檔的 SHA256、靜默執行它、確認裝置真的有起來。

    結束碼:
      0   完成
      2   不是系統管理員
      3   找不到元件安裝檔
      4   安裝檔的 SHA256 不符(下載不完整或被改過)
      5   元件安裝程式失敗
      9   裝置建立了但沒有啟動
      10  完成,但要重新開機才能用
      12  這台電腦不支援(需要 64 位元 Windows 10 1903 以上)

.PARAMETER DriverPath
    放元件安裝檔的資料夾。預設是本腳本所在目錄。

.PARAMETER CheckOnly
    只核對安裝檔與目前狀態,不需要系統管理員,也不會改任何東西。

.PARAMETER Uninstall
    移除元件。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File install-driver.ps1
#>

[CmdletBinding()]
param(
    # 不能直接把預設值寫成 $PSScriptRoot:以 -File 執行時參數繫結早於它備妥
    [string]$DriverPath = "",
    [switch]$CheckOnly,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
if (-not $DriverPath) { $DriverPath = Split-Path -Parent $MyInvocation.MyCommand.Path }

# 與 fetch-driver.ps1 同一組。換版本時兩邊一起改。
$SetupName   = "USBip-0.9.8.1-x64.exe"
$SetupSha256 = "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a"
$MinVersion  = [version]"0.9.8.1"
$HardwareId  = "ROOT\USBIP_WIN2\UDE"
# 由 32 位元的安裝程式叫起來時,ProgramFiles 會指到 (x86)
$ProgramRoot = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$AppDir      = Join-Path $ProgramRoot "USBip"

function Write-Step($t) { Write-Output "  $t" }
function Write-Ok($t)   { Write-Output "  [OK] $t" }
function Write-Bad($t)  { Write-Output "  [X]  $t" }

function Get-InstalledVersion {
    $exe = Join-Path $AppDir "usbip.exe"
    if (-not (Test-Path $exe)) { return $null }
    $info = (Get-Item $exe).VersionInfo
    return [version]("{0}.{1}.{2}.{3}" -f $info.FileMajorPart, $info.FileMinorPart,
                                          $info.FileBuildPart, $info.FilePrivatePart)
}

function Get-Controller {
    Get-CimInstance Win32_PnPEntity -Filter "PNPClass='USB'" -ErrorAction SilentlyContinue |
        Where-Object { $_.HardwareID -contains $HardwareId } | Select-Object -First 1
}

# 裝置剛建立時狀態還在變,等它穩定
function Wait-Controller([int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $device = Get-Controller
        if ($device -and $device.ConfigManagerErrorCode -eq 0) { return $device }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    return $device
}

function Test-Setup([string]$Path) {
    if (-not (Test-Path $Path)) {
        Write-Bad "找不到 $SetupName"
        return 3
    }
    if ((Get-FileHash $Path -Algorithm SHA256).Hash -ne $SetupSha256) {
        Write-Bad "$SetupName 的 SHA256 不符,拒絕執行"
        return 4
    }
    Write-Ok "$SetupName 核對無誤"
    return 0
}

if (-not [Environment]::Is64BitOperatingSystem -or
    "ARM64" -in $env:PROCESSOR_ARCHITECTURE, $env:PROCESSOR_ARCHITEW6432 -or
    [Environment]::OSVersion.Version.Build -lt 18362) {
    Write-Bad "需要 x64 的 Windows 10 1903 以上"
    exit 12
}

$setup = Join-Path $DriverPath $SetupName
$installed = Get-InstalledVersion

if ($CheckOnly) {
    # 函式的輸出與回傳值走同一條管線:最後一項才是結束碼
    $result = @(Test-Setup $setup)
    $result | Select-Object -SkipLast 1
    if ($installed) { Write-Step "已安裝 usbip-win2 $installed" } else { Write-Step "尚未安裝 usbip-win2" }
    $device = Get-Controller
    if ($device) { Write-Step "虛擬 USB 控制器:問題碼 $($device.ConfigManagerErrorCode)" }
    exit $result[-1]
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Bad "需要系統管理員權限"
    exit 2
}

if ($Uninstall) {
    $uninstaller = Get-ChildItem $AppDir -Filter "unins*.exe" -ErrorAction SilentlyContinue |
                   Select-Object -First 1
    if (-not $uninstaller) { Write-Ok "沒有安裝,不需要移除"; exit 0 }
    $process = Start-Process $uninstaller.FullName -Wait -PassThru -ArgumentList `
        "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"
    Write-Step "移除程式結束碼 $($process.ExitCode)"
    if ($process.ExitCode -ne 0) { exit 5 }
    exit 0
}

$device = Get-Controller
if ($installed -and $installed -ge $MinVersion -and $device -and $device.ConfigManagerErrorCode -eq 0) {
    Write-Ok "已經裝好 usbip-win2 $installed"
    exit 0
}

$result = @(Test-Setup $setup)
$result | Select-Object -SkipLast 1
if ($result[-1] -ne 0) { exit $result[-1] }

Write-Step "安裝中(USB 裝置會瞬間斷線再接回)…"
$log = Join-Path $env:TEMP ("ktisv-usbip-" + [Guid]::NewGuid().ToString("N") + ".log")
$needReboot = $false
try {
    $process = Start-Process $setup -Wait -PassThru -ArgumentList `
        "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/RESTARTEXITCODE=3010", `
        "/COMPONENTS=main,client", "/NOICONS", "/LOG=`"$log`""
    Write-Step "元件安裝程式結束碼 $($process.ExitCode)"
    if ($process.ExitCode -ne 0 -and $process.ExitCode -ne 3010) {
        if (Test-Path $log) { Get-Content $log -Tail 40 }
        Write-Bad "元件安裝失敗"
        exit 5
    }
    # 它一律要求重開機;能不能用以裝置的實際狀態為準
    $needReboot = $process.ExitCode -eq 3010
}
finally {
    Remove-Item $log -Force -ErrorAction SilentlyContinue
}

$device = Wait-Controller 20
if ($device -and $device.ConfigManagerErrorCode -eq 0) {
    Write-Ok "虛擬 USB 控制器已啟動"
    exit 0
}
if ($device) { Write-Step "虛擬 USB 控制器問題碼 $($device.ConfigManagerErrorCode)" }
else { Write-Step "還沒看到虛擬 USB 控制器" }
# 14 = 需要重新開機
if ($needReboot -and (-not $device -or $device.ConfigManagerErrorCode -eq 14)) { exit 10 }
exit 9
