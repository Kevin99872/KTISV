# 產生一步到位的安裝檔 KTISV-Setup.exe
#   powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
#
# 會依序:打包 Python 引擎 → 發佈 C# 前端 → 用 Inno Setup 編譯成單一安裝檔。
# 產物:installer\Output\KTISV-Setup.exe

param(
    [switch]$SkipPublish,  # 已經跑過 publish.ps1 時可略過重新發佈

    # 程式碼簽章(選用,擇一)。也可用環境變數 KTISV_SIGN_THUMBPRINT /
    # KTISV_SIGN_PFX / KTISV_SIGN_PFX_PASSWORD。都沒給就產生未簽章的安裝檔。
    [string]$Thumbprint = "",
    [string]$PfxPath = ""
)

$ErrorActionPreference = "Stop"
$installerDir = $PSScriptRoot
$root = Split-Path $installerDir -Parent

Write-Host "== 產生 KTISV 安裝檔 ==" -ForegroundColor Cyan

# 參數寫進環境變數,讓 sign.ps1(含 Inno Setup 呼叫的那次)讀得到
if ($Thumbprint) { $env:KTISV_SIGN_THUMBPRINT = $Thumbprint }
if ($PfxPath) { $env:KTISV_SIGN_PFX = (Resolve-Path $PfxPath).Path }
$sign = [bool]($env:KTISV_SIGN_THUMBPRINT -or $env:KTISV_SIGN_PFX)
$signScript = Join-Path $installerDir "sign.ps1"
if ($sign -and $env:KTISV_SIGN_PFX -and -not $env:KTISV_SIGN_PFX_PASSWORD) {
    # 只問一次;否則每簽一個檔案就問一次,而 Inno Setup 裡那次根本問不到
    $secure = Read-Host "請輸入 .pfx 密碼" -AsSecureString
    $env:KTISV_SIGN_PFX_PASSWORD = [System.Net.NetworkCredential]::new("", $secure).Password
}

# --- 找 Inno Setup ---
#
# 不寫死版本號與安裝位置:winget 預設裝到 %LOCALAPPDATA%\Programs,
# 手動安裝則多在 Program Files,而資料夾名還帶著主版本號(Inno Setup 6)。
# 先試常見路徑,再退回實際掃描。
$isccCandidates = @()
foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)},
                    (Join-Path $env:LOCALAPPDATA "Programs"))) {
    if (-not $base -or -not (Test-Path $base)) { continue }
    $isccCandidates += Get-ChildItem -Path $base -Directory -Filter "Inno Setup*" `
                           -ErrorAction SilentlyContinue |
                       ForEach-Object { Join-Path $_.FullName "ISCC.exe" }
}
$isccCandidates += "ISCC.exe"   # 已加入 PATH 的情況

$iscc = $isccCandidates | Where-Object {
    if ($_ -eq "ISCC.exe") { [bool](Get-Command $_ -ErrorAction SilentlyContinue) }
    else { Test-Path $_ }
} | Select-Object -First 1

if (-not $iscc) {
    Write-Host ""
    Write-Host "找不到 Inno Setup 編譯器 (ISCC.exe)。" -ForegroundColor Red
    Write-Host "安裝方式:" -ForegroundColor Yellow
    Write-Host "    winget install JRSoftware.InnoSetup" -ForegroundColor Yellow
    Write-Host "或到 https://jrsoftware.org/isdl.php 下載。" -ForegroundColor Yellow
    exit 1
}
Write-Host "  找到 Inno Setup: $iscc" -ForegroundColor DarkGray

# --- 1. 發佈 App + 引擎 ---
if (-not $SkipPublish) {
    Write-Host "`n[1/2] 打包引擎並發佈前端…" -ForegroundColor Cyan
    & (Join-Path $root "publish.ps1")
    if ($LASTEXITCODE -ne 0) { Write-Host "發佈失敗。" -ForegroundColor Red; exit 1 }
} else {
    Write-Host "`n[1/2] 略過發佈(-SkipPublish)" -ForegroundColor DarkGray
}

$publishDir = Join-Path $root "KTISV\bin\Release\net10.0\win-x64\publish"
if (-not (Test-Path (Join-Path $publishDir "KTISV.exe"))) {
    Write-Host "找不到發佈產物:$publishDir\KTISV.exe" -ForegroundColor Red
    Write-Host "請先執行 publish.ps1。" -ForegroundColor Yellow
    exit 1
}

# VB-CABLE 是必要元件,安裝檔要內附原廠套件
if (-not (Get-ChildItem (Join-Path $root "driver") -Filter "VBCABLE_Driver_Pack*.zip")) {
    & (Join-Path $root "driver\fetch-driver.ps1")
}

# --- 2. 編譯安裝檔 ---
$isccArgs = @()
if ($sign) {
    Write-Host "`n簽署本專案的程式…" -ForegroundColor Cyan
    # 只簽自己建出來的檔案;第三方的 DLL 保留原廠簽章(或維持原狀)
    $own = @("KTISV.exe", "KTISV.dll", "KTISV.Native.dll", "engine-bin\ktisv-engine.exe") |
        ForEach-Object { Join-Path $publishDir $_ } | Where-Object { Test-Path $_ }
    foreach ($file in $own) {
        & $signScript -Path $file
        if ($LASTEXITCODE -ne 0) { Write-Host "簽章失敗,中止。" -ForegroundColor Red; exit 1 }
    }
    # 安裝檔與解除安裝程式由 Inno Setup 在編譯時呼叫 sign.ps1($q = 引號,$f = 要簽的檔案)
    $command = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File $q' + $signScript + '$q -Path $f'
    $isccArgs += "/DSign"
    $isccArgs += "/Sktisv=$command"
} else {
    Write-Host "`n  沒有提供憑證 —— 安裝檔不簽章(見 SIGNING.md)" -ForegroundColor Yellow
}

Write-Host "`n[2/2] 編譯安裝檔…" -ForegroundColor Cyan
& $iscc @isccArgs (Join-Path $installerDir "KTISV.iss")
if ($LASTEXITCODE -ne 0) { Write-Host "Inno Setup 編譯失敗。" -ForegroundColor Red; exit 1 }

$output = Join-Path $installerDir "Output\KTISV-Setup.exe"
if (Test-Path $output) {
    $sizeMb = [math]::Round((Get-Item $output).Length / 1MB, 1)
    Write-Host "`n完成:$output ($sizeMb MB)" -ForegroundColor Green
    Write-Host "這一個檔案就是完整的安裝程式,對方不需要另外裝 Python 或 .NET。" -ForegroundColor Green
} else {
    Write-Host "編譯結束但找不到輸出檔。" -ForegroundColor Red
    exit 1
}

# --- 3. 用 Defender 掃過才算完成 ---
#
# 只掃描、不處理(-DisableRemediation)。MpCmdRun 的結束碼 2 同時代表「有威脅」與
# 「掃描失敗」,所以要看輸出:真的有威脅才中止,沒有 Defender 的電腦只提醒。
# 這裡查的是惡意程式誤判;SmartScreen 看的是簽章與信譽,見 SIGNING.md。
Write-Host "`nDefender 掃描…" -ForegroundColor Cyan
$mpCmd = Join-Path $env:ProgramFiles "Windows Defender\MpCmdRun.exe"
$scan = if (Test-Path $mpCmd) {
    & $mpCmd -Scan -ScanType 3 -File $output -DisableRemediation 2>&1 | Out-String
} else { "" }
if ($scan -match "found no threats") {
    Write-Host "  [OK] 沒有偵測到威脅" -ForegroundColor Green
} elseif ($scan -match "found \d+ threats?") {
    Write-Host $scan
    Write-Host "Defender 回報威脅,不要散布這個檔案。確定是誤判時到這裡申訴:" -ForegroundColor Red
    Write-Host "  https://www.microsoft.com/wdsi/filesubmission" -ForegroundColor Red
    exit 1
} else {
    Write-Host "  [!]  Defender 沒有完成掃描,請自行確認" -ForegroundColor Yellow
}
exit 0
