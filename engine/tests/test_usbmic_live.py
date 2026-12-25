"""虛擬麥克風的實機測試:真的接上 Windows,再由另一個行程錄回來。

    python -m tests.test_usbmic_live        (在 engine 目錄下執行;沒裝元件會跳過)

離線測試(test_usbmic)只能證明我們送出去的資料正確,證明不了 Windows 有原樣交給
Discord。實際踩過:宣告成麥克風時,Windows 11 會自動套上人聲降噪把伴奏整個消掉,
離線測試全部通過、對方卻聽不到。
"""

from __future__ import annotations

import subprocess
import sys
import tempfile
import time
from pathlib import Path

import numpy as np

from ktisv_engine.audio import devices, usbmic
from ktisv_engine.audio.engine import AudioEngine

FAILURES: list[str] = []
FS = 48_000
SECONDS = 12.0
TONES = (997.0, 1501.0)             # 左右不同頻率,順便抓聲道對調

# 扮演 Discord:獨立行程、共享模式
RECORDER = """
import sys, time, numpy as np, sounddevice as sd
index = next(i for i, d in enumerate(sd.query_devices()) if sys.argv[1] in d["name"]
             and d["max_input_channels"] and sd.query_hostapis(d["hostapi"])["name"] == "Windows WASAPI")
blocks = []
with sd.InputStream(device=index, samplerate=48000, channels=2, dtype="float32",
                    callback=lambda data, *_: blocks.append(data.copy())):
    time.sleep(float(sys.argv[2]))
np.save(sys.argv[3], np.concatenate(blocks))
"""


def check(name: str, condition: bool, detail: str = "") -> None:
    print(f"  [{'ok  ' if condition else 'FAIL'}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


def analyse(signal: np.ndarray, freq: float) -> tuple[float, float]:
    """逐 10 ms 擬合正弦。回傳(最小振幅, 相對於振幅的最大殘差)。"""
    t = np.arange(480) / FS
    basis = np.stack([np.sin(2 * np.pi * freq * t), np.cos(2 * np.pi * freq * t)], 1)
    windows = signal[:len(signal) // 480 * 480].reshape(-1, 480).T
    fit = np.linalg.lstsq(basis, windows, rcond=None)[0]
    amplitude = np.hypot(*fit)
    return float(amplitude.min()), float(np.abs(windows - basis @ fit).max() / max(amplitude.max(), 1e-9))


def main() -> int:
    if not usbmic.installed():
        print("沒有安裝虛擬麥克風元件,跳過。")
        return 0
    sys.setswitchinterval(0.001)
    usbmic.start()
    engine = AudioEngine()
    try:
        found = devices.list_devices()
        headphones = [d for d in found["outputs"] if not d["virtual"]]
        engine.headphone_device = next((d for d in headphones if d["default"]), headphones[0])["index"]
        engine.virtual_device = usbmic.DEVICE_INDEX
        engine.params.master_hp.snap(0.0)           # 測試音不要從耳機出來
        engine.params.limiter = False
        position = 0

        def tone(frames: int) -> np.ndarray:
            nonlocal position
            index = np.arange(position, position + frames)
            position += frames
            return np.stack([0.25 * np.sin(2 * np.pi * f * index / FS) for f in TONES],
                            1).astype(np.float32)

        engine.player.read = tone
        time.sleep(3.0)                             # 等 Windows 建好錄音端點
        engine.start()
        time.sleep(1.0)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder, "recorded.npy")
            result = subprocess.run([sys.executable, "-c", RECORDER, usbmic.DEVICE_NAME,
                                     str(SECONDS), str(path)], capture_output=True, text=True)
            check("Windows 有這支錄音裝置,而且錄得起來", path.exists(), result.stderr[-200:])
            if not path.exists():
                return 1
            recorded = np.load(path).astype(np.float64)
        body = recorded[FS:]                        # 降噪要一秒左右才壓得下來,看之後的
        check("錄到的長度正確", len(body) > (SECONDS - 1.5) * FS, f"{len(body) / FS:.1f} 秒")
        for channel, side in enumerate(("左", "右")):
            amplitude, residual = analyse(body[:, channel], TONES[channel])
            check(f"{side}聲道的伴奏沒被 Windows 消掉", amplitude > 0.05, f"最小振幅 {amplitude:.3f}")
            check(f"{side}聲道沒有斷音或雜音", residual < 0.01, f"最大殘差 {residual:.1e}")
    finally:
        engine.stop()
        usbmic.stop()

    print("\n" + ("全部通過。" if not FAILURES else f"失敗 {len(FAILURES)} 項:" + "、".join(FAILURES)))
    return 1 if FAILURES else 0


if __name__ == "__main__":
    raise SystemExit(main())
