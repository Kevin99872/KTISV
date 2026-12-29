<#
重錄網站的操作影片與截圖。用法見 README.md。
  -Only      只錄這些(影片 id 或 shots)
  -Lang      只錄這些語言
  -Parallel  同時錄幾支(算圖吃 CPU,太多會過熱)
  -Resume    跳過暫存資料夾裡已經錄完的(改過介面或腳本就不要用)
  -DryRun    只走一遍腳本,不輸出影片
  -Source    要錄哪一份 KTISV 原始碼(預設是這個 repo)
#>
param(
    [string[]]$Only = @('overview', 'setup', 'song', 'vocal', 'discord', 'eq', 'latency', 'shots'),
    [string[]]$Lang = @('zh', 'zh-hans', 'en', 'ja', 'ko', 'es'),
    [int]$Parallel = 3,
    [switch]$Resume,
    [switch]$DryRun,
    [string]$Source,
    [string]$Ffmpeg,
    [string]$Temp = (Join-Path ([IO.Path]::GetTempPath()) 'ktisv-capture')
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot/../../.."
$media = "$repo/website/public/media"
$json = "$repo/website/src/content/videos.json"
if (-not $Source) { $Source = $repo }

if (-not $Ffmpeg) {
    $Ffmpeg = Get-ChildItem "$repo/engine/.venv/Lib/site-packages/imageio_ffmpeg/binaries/ffmpeg-*.exe" -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $Ffmpeg) { $Ffmpeg = (Get-Command ffmpeg).Source }
}

dotnet build $PSScriptRoot -c Release -v q "-p:KtisvSource=$Source"
if ($LASTEXITCODE) { throw '建置失敗' }

New-Item -ItemType Directory -Force $media, $Temp | Out-Null
# 外面的 @() 不能省:只剩一支時 PowerShell 會把 (id, 語言) 拆成兩個工作
$jobs = @(foreach ($id in $Only) { foreach ($language in $Lang) { if (-not ($DryRun -and $id -eq 'shots')) { , @($id, $language) } } })
if ($Resume) { $jobs = @($jobs | Where-Object { -not (Test-Path "$Temp/$($_ -join '.').json") }) }
elseif (-not $DryRun) { $jobs | ForEach-Object { Remove-Item "$Temp/$($_ -join '.').json" -ErrorAction SilentlyContinue } }
# 錄影不急,把 CPU 讓給使用中的程式(子程序會沿用這個優先權)
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'
$failed = $jobs | ForEach-Object -ThrottleLimit $Parallel -Parallel {
    $arguments = @("$using:PSScriptRoot/bin/Release/net10.0/KTISV.dll") + $_ + @($using:media, $using:Temp)
    if (-not $using:DryRun) { $arguments += $using:Ffmpeg }
    dotnet @arguments | Out-Host
    if ($LASTEXITCODE) { $_ -join '.' }
}
if ($failed) { throw "失敗:$($failed -join ', ')" }
if ($DryRun) { return }

# 用實際錄到的時間更新 videos.json;各語言的時間軸必須一致,網站只存一份章節
$videos = Get-Content $json -Raw | ConvertFrom-Json
foreach ($id in $Only | Where-Object { $_ -ne 'shots' }) {
    $recorded = @($Lang | ForEach-Object { Get-Content "$Temp/$id.$_.json" -Raw })
    if (@($recorded | Select-Object -Unique).Count -ne 1) { throw "$id 各語言的時間軸不一致" }
    for ($i = 0; $i -lt $videos.Count; $i++) {
        if ($videos[$i].id -eq $id) { $videos[$i] = $recorded[0] | ConvertFrom-Json }
    }
}
ConvertTo-Json @($videos) -Depth 5 | Set-Content $json -Encoding utf8NoBOM
Get-ChildItem $media | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } } | Format-Table -AutoSize
