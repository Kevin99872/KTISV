<#
.SYNOPSIS
    下載虛擬麥克風元件 usbip-win2 的安裝檔到這個資料夾。

.DESCRIPTION
    元件是二進位檔,不放進版本庫;打包 KTISV 安裝檔之前跑一次這支腳本。
    版本與 SHA256 都釘死:抓到的不是同一個檔案就直接失敗,不會打包進去。

    來源:https://github.com/vadimgrn/usbip-win2(BSD-2-Clause)

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File driver\fetch-driver.ps1
#>

[CmdletBinding()]
param([switch]$Force)

$ErrorActionPreference = "Stop"

# 與 install-driver.ps1 同一組。換版本時兩邊一起改。
$SetupName   = "USBip-0.9.8.1-x64.exe"
$SetupSha256 = "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a"
$Url = "https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/$SetupName"

$target = Join-Path $PSScriptRoot $SetupName
if (-not $Force -and (Test-Path $target) -and
    (Get-FileHash $target -Algorithm SHA256).Hash -eq $SetupSha256) {
    Write-Host "  [OK] $SetupName 已經在了" -ForegroundColor Green
    exit 0
}

# PowerShell 5.1 預設可能還在用 TLS 1.0;進度列則會讓它的下載慢上十倍
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = "SilentlyContinue"

$partial = "$target.part"
try {
    Write-Host "  下載 $Url" -ForegroundColor Cyan
    Invoke-WebRequest $Url -OutFile $partial -UseBasicParsing
    $hash = (Get-FileHash $partial -Algorithm SHA256).Hash
    if ($hash -ne $SetupSha256) { throw "SHA256 不符:$hash" }
    Move-Item $partial $target -Force
    Write-Host "  [OK] $SetupName 核對無誤" -ForegroundColor Green
}
finally {
    if (Test-Path $partial) { Remove-Item $partial -Force }
}
