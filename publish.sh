#!/usr/bin/env bash
# 產出可散布的 KTISV 整包(Linux / macOS)。Windows 請用 publish.ps1 與 installer\。
#   bash publish.sh
#
# 產物:
#   KTISV/bin/Release/net10.0/<rid>/publish/     資料夾部署(自帶 .NET 與 Python 引擎)
#   installer/Output/KTISV-<rid>.tar.gz          上面那包的壓縮檔
#
# <rid> 依本機自動判斷:linux-x64 / linux-arm64 / osx-arm64 / osx-x64。
# 不能在一個平台上打包另一個平台的引擎 —— PyInstaller 不支援跨平台打包,
# 所以每個平台要在自己的機器上跑一次。

set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"

case "$(uname -s)-$(uname -m)" in
    Linux-x86_64)            rid="linux-x64" ;;
    Linux-aarch64|Linux-arm64) rid="linux-arm64" ;;
    Darwin-arm64)            rid="osx-arm64" ;;
    Darwin-x86_64)           rid="osx-x64" ;;
    *) echo "不支援的平台:$(uname -s)-$(uname -m)" >&2; exit 1 ;;
esac

echo "== KTISV 發佈($rid) =="

echo
echo "[1/3] 打包 Python 引擎…"
bash "$root/engine/build.sh"

echo
echo "[2/3] 發佈 Avalonia 前端…"
dotnet publish "$root/KTISV/KTISV.csproj" -c Release -r "$rid" --self-contained --nologo

pub="$root/KTISV/bin/Release/net10.0/$rid/publish"
chmod +x "$pub/KTISV" "$pub/engine-bin/ktisv-engine" 2>/dev/null || true
# 授權聲明要跟著散布出去
cp "$root/NOTICE.md" "$pub/NOTICE.md"
cp "$root/KTISV/LICENSE" "$pub/LICENSE"

echo
echo "[3/3] 壓縮…"
mkdir -p "$root/installer/Output"
archive="$root/installer/Output/KTISV-$rid.tar.gz"
tar -C "$pub" -czf "$archive" .

echo
echo "完成。"
echo "  資料夾:$pub"
echo "  壓縮檔:$archive"
echo
echo "對方解開後執行 ./KTISV 即可,不需要另外安裝 Python 或 .NET。"
case "$rid" in
    linux-*) echo "Linux 需要系統有 PortAudio(libportaudio2)與 pactl(pulseaudio-utils)。" ;;
    osx-*)   echo "macOS 需要先安裝 BlackHole(brew install blackhole-2ch),並在第一次啟動時允許麥克風。"
             echo "未簽章的 App 第一次要在「系統設定 → 隱私權與安全性」按「仍要打開」。" ;;
esac
