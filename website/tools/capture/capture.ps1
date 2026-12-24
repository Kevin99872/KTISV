<#
重錄網站的操作影片與截圖。用法見 README.md。
  -Only      只錄這些(影片 id 或 shots)
  -Lang      只錄這些語言
  -DryRun    只走一遍腳本,不輸出影片
  -Source    要錄哪一份 KTISV 原始碼(預設是這個 repo)
#>
param(
    [string[]]$Only = @('overview', 'setup', 'song', 'vocal', 'discord', 'eq', 'latency', 'shots'),
    [string[]]$Lang = @('zh', 'en'),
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
$failed = @()
foreach ($id in $Only) {
    foreach ($language in $Lang) {
        $arguments = @("$PSScriptRoot/bin/Release/net10.0/KTISV.dll", $id, $language, $media, $Temp)
        if (-not $DryRun) { $arguments += $Ffmpeg }
        elseif ($id -eq 'shots') { continue }
        dotnet @arguments
        if ($LASTEXITCODE) { $failed += "$id.$language" }
    }
}
if ($failed) { throw "失敗:$($failed -join ', ')" }
if ($DryRun) { return }

# 用實際錄到的時間更新 videos.json;中英文的時間軸必須一致,網站只存一份章節
$videos = Get-Content $json -Raw | ConvertFrom-Json
foreach ($id in $Only | Where-Object { $_ -ne 'shots' }) {
    $zh = Get-Content "$Temp/$id.zh.json" -Raw
    $en = Get-Content "$Temp/$id.en.json" -Raw
    if ($zh -ne $en) { throw "$id 的中英文時間軸不一致" }
    for ($i = 0; $i -lt $videos.Count; $i++) {
        if ($videos[$i].id -eq $id) { $videos[$i] = $zh | ConvertFrom-Json }
    }
}
ConvertTo-Json @($videos) -Depth 5 | Set-Content $json -Encoding utf8NoBOM
Get-ChildItem $media | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } } | Format-Table -AutoSize
