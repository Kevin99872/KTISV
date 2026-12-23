#!/usr/bin/env bash
# 用 uv + PyInstaller 打包 KTISV 音訊引擎(Linux / macOS)。Windows 請用 build.ps1。
#   bash engine/build.sh
#
# 產物:engine/dist/ktisv-engine/(整個資料夾就是引擎,裡面的 ktisv-engine 是進入點)
#
# Linux 需要系統有 PortAudio(sounddevice 不會自帶):
#   Debian/Ubuntu  sudo apt install libportaudio2
#   Fedora         sudo dnf install portaudio
#   Arch           sudo pacman -S portaudio
# 虛擬麥克風用 pactl 建立,需要 pulseaudio-utils(PipeWire 系統通常已內建 pipewire-pulse)。

set -euo pipefail
cd "$(dirname "$0")"

echo "== 打包 KTISV 引擎 =="

if ! command -v uv >/dev/null 2>&1; then
    echo "找不到 uv。安裝方式見 https://docs.astral.sh/uv/" >&2
    exit 1
fi

venv_python=".venv/bin/python"

echo
echo "同步相依套件(含 build 群組)…"
if ! uv sync --group build; then
    # 常見原因是網路。現有環境若已經能用,不該因為一次網路抖動就中止。
    echo "uv sync 失敗(常見於網路問題),改為檢查現有環境…" >&2
    if [ ! -x "$venv_python" ]; then
        echo "uv sync 失敗,且找不到 $venv_python。請檢查網路後重試。" >&2
        exit 1
    fi
    if ! "$venv_python" -c "import PyInstaller, ktisv_engine" 2>/dev/null; then
        echo "現有環境缺少 PyInstaller 或 ktisv_engine。請檢查網路後重試。" >&2
        exit 1
    fi
    echo "現有環境可用,繼續打包。"
fi

# 先關掉可能還開著的舊引擎,否則 dist 會被佔用
pkill -x ktisv-engine 2>/dev/null || true

echo
echo "執行 PyInstaller…"
"$venv_python" -m PyInstaller ktisv_engine.spec --noconfirm --distpath dist --workpath build

# 內建的自訓模型(engine/models/*.onnx)跟著引擎一起發佈
if ls models/*.onnx >/dev/null 2>&1; then
    if [ -f models/melband_core.onnx ] && [ ! -f models/melband_core.npz ]; then
        echo "有 melband_core.onnx 但缺 melband_core.npz,打包出來的模型不能用。" >&2
        exit 1
    fi
    mkdir -p dist/ktisv-engine/models
    rm -f dist/ktisv-engine/models/*.onnx dist/ktisv-engine/models/*.npz \
          dist/ktisv-engine/models/*.onnx.data
    # .npz(melband_core 的常數)與 .onnx.data(外部權重)是模型的一部分
    for file in models/*.onnx models/*.npz models/*.onnx.data; do
        if [ -f "$file" ]; then cp "$file" dist/ktisv-engine/models/; fi
    done
    echo "已複製內建模型。"
fi

exe="dist/ktisv-engine/ktisv-engine"
[ -x "$exe" ] || { echo "找不到產物 $exe" >&2; exit 1; }

echo
echo "驗證產物…"
if "$exe" --selftest; then
    echo
    echo "打包完成:$exe"
else
    echo "產物 selftest 有缺項,請見上方輸出。" >&2
    exit 1
fi
