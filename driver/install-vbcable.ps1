<#
.SYNOPSIS
    安裝 VB-CABLE(內附的原廠套件;沒有內附就從官網下載)。

.DESCRIPTION
    VB-CABLE 是 VB-Audio 的捐贈制軟體(www.vb-cable.com),依其授權原封不動隨
    KTISV 散布。執行前核對安裝程式的發行者簽章,先試靜默安裝(Windows 的驅動
    同意視窗仍會出現),沒裝上才開啟一般的安裝畫面讓使用者按「Install Driver」。

    結束碼:
      0   已經安裝(或 -CheckOnly 時:有裝)
      1   -CheckOnly:沒裝
      2   不是系統管理員
      3   下載或解壓縮失敗
      4   安裝程式的簽章不是 VB-Audio 的
      9   安裝程式關閉了,但沒有裝上
      10  裝好了,需要重新開機
      12  這台電腦不支援(需要 64 位元 Windows)

.PARAMETER CheckOnly
    只回報有沒有裝,不下載、不需要系統管理員。
#>

[CmdletBinding()]
param([switch]$CheckOnly)

$ErrorActionPreference = "Stop"

# 換版本時到 https://vb-audio.com/Cable/ 看最新的套件檔名
$Url    = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip"
$Signer = "BUREL VINCENT"

function Test-VbCable {
    $services = Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Services" -ErrorAction SilentlyContinue
    foreach ($service in $services) {
        if ("$($service.GetValue('ImagePath'))" -match "vbaudio_cable") { return $true }
    }
    return $false
}

if (Test-VbCable) { Write-Output "VB-CABLE 已安裝"; exit 0 }
if ($CheckOnly) { Write-Output "VB-CABLE 尚未安裝"; exit 1 }

if (-not [Environment]::Is64BitOperatingSystem) { Write-Output "需要 64 位元 Windows"; exit 12 }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole("Administrators")) {
    Write-Output "需要系統管理員權限"; exit 2
}

# 解到只有系統管理員能寫的資料夾:使用者的 TEMP 在提權期間可能被別的程式調包
$work = Join-Path $env:ProgramFiles ("KTISV-vbcable-" + [Guid]::NewGuid().ToString("N"))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        $zip = Join-Path $work "vbcable.zip"
        $bundled = Join-Path $PSScriptRoot (Split-Path $Url -Leaf)
        if (Test-Path -LiteralPath $bundled) {
            Copy-Item -LiteralPath $bundled -Destination $zip
        } else {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            $ProgressPreference = "SilentlyContinue"
            Invoke-WebRequest -Uri $Url -OutFile $zip -UseBasicParsing
        }
        Expand-Archive -LiteralPath $zip -DestinationPath $work -Force
    } catch {
        Write-Output "下載失敗:$($_.Exception.Message)"; exit 3
    }

    $setup = Join-Path $work "VBCABLE_Setup_x64.exe"
    if (-not (Test-Path -LiteralPath $setup)) { Write-Output "套件裡沒有 VBCABLE_Setup_x64.exe"; exit 3 }
    $signature = Get-AuthenticodeSignature -LiteralPath $setup
    if ($signature.Status -ne "Valid" -or $signature.SignerCertificate.Subject -notmatch $Signer) {
        Write-Output "簽章不符:$($signature.Status) $($signature.SignerCertificate.Subject)"; exit 4
    }

    Start-Process -FilePath $setup -ArgumentList "-i", "-h" -WorkingDirectory $work -Wait
    if (-not (Test-VbCable)) {
        Write-Output "開啟 VB-CABLE 安裝程式,請按「Install Driver」"
        Start-Process -FilePath $setup -WorkingDirectory $work -Wait
    }
    if (Test-VbCable) { Write-Output "安裝完成,請重新開機"; exit 10 }
    Write-Output "沒有裝上"; exit 9
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
