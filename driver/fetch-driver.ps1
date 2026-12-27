<#
.SYNOPSIS
    打包安裝檔前,下載 VB-CABLE 原廠套件到這個資料夾。

.DESCRIPTION
    VB-Audio 允許把 VB-CABLE 套件原封不動隨其他程式散布、嵌進安裝檔,條件是
    維持捐贈制:標明來源 www.vb-cable.com,並讓使用者知道可以捐款。
    https://vb-audio.com/Services/licensing.htm

    套件不進版本庫。完整性由 install-vbcable.ps1 在執行前核對發行者簽章。
#>

$ErrorActionPreference = "Stop"

# 換版本時到 https://vb-audio.com/Cable/ 看最新檔名;install-vbcable.ps1 一起改
$Name = "VBCABLE_Driver_Pack46.zip"
$Url  = "https://download.vb-audio.com/Download_CABLE/$Name"
$dest = Join-Path $PSScriptRoot $Name

if (Test-Path $dest) { Write-Host "已經有 $Name"; exit 0 }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = "SilentlyContinue"
Invoke-WebRequest -Uri $Url -OutFile "$dest.part" -UseBasicParsing
Move-Item -Force "$dest.part" $dest
Write-Host "下載完成:$dest"
