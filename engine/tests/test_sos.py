"""濾波核心與設計公式要跟 scipy 完全對得上。

    python -m tests.test_sos        (在 engine 目錄下執行)
"""

from __future__ import annotations

import subprocess
import sys

import numpy as np

from ktisv_engine.dsp import sos

FAILURES: list[str] = []
FS = 48_000


def check(name: str, condition: bool, detail: str = "") -> None:
    print(f"  [{'ok  ' if condition else 'FAIL'}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


def main() -> int:
    # 要在這個行程匯入 scipy.signal 之前,另開一個乾淨的行程檢查
    loaded = subprocess.run(
        [sys.executable, "-c", "import sys, ktisv_engine.session; print('scipy.signal' in sys.modules)"],
        capture_output=True, text=True).stdout.strip()
    check("引擎啟動不載入 scipy.signal", loaded == "False", loaded)
    check("用的是編譯核心", sos._core is not None)

    from scipy import signal            # 核心先被單獨載入過,正常匯入仍要能用

    rng = np.random.default_rng(1)
    same = untouched = True
    for channels in (0, 1, 2):
        for sections in (1, 4, 10):
            design = np.vstack([signal.butter(2, f, fs=FS, output="sos")
                                for f in rng.uniform(50, 9000, sections)])
            ours = theirs = np.zeros((sections, 2) + ((channels,) if channels else ()))
            for frames in (128, 480, 1, 64):
                block = rng.standard_normal((frames, channels) if channels else frames)
                block = block.astype(np.float32)
                before, state = ours, ours.copy()
                expected, theirs = signal.sosfilt(design, block, axis=0, zi=theirs)
                actual, ours = sos.sosfilt(design, block, zi=ours)
                same &= np.array_equal(expected, actual) and np.array_equal(theirs, ours)
                untouched &= np.array_equal(before, state)
    check("輸出與狀態逐位元相同", same)
    check("不改動傳入的狀態", untouched)
    try:
        sos.sosfilt(design, np.zeros((8, 2)), zi=np.zeros((1, 2, 2)))
        refused = False
    except ValueError:
        refused = True
    check("狀態形狀不符會拒絕", refused)

    error = 0.0
    for freq in (20.0, 80.0, 150.0, 1000.0, 7000.0, 20000.0):
        for kind in ("low", "high"):
            reference = signal.butter(2, freq, kind, fs=FS, output="sos")
            error = max(error, np.abs(sos.butter2(freq, FS, kind) - reference).max())
        for q in (10.0, 30.0):
            reference = signal.tf2sos(*signal.iirnotch(freq, q, fs=FS))
            error = max(error, np.abs(sos.notch(freq, q, FS) - reference).max())
    check("濾波器設計一致", error < 1e-9, f"最大誤差 {error:.1e}")

    w = np.linspace(0.001, 3.1, 500)
    reference = signal.sosfreqz(design, worN=w)[1]
    error = np.abs(sos.frequency_response(design, w) - reference).max()
    check("頻率響應一致", error < 1e-9, f"最大誤差 {error:.1e}")

    a, block = 0.4, rng.standard_normal((300, 1))
    reference = signal.lfilter([1 - a], [1, -a], block, axis=0)
    actual, _ = sos.sosfilt(np.array([[1 - a, 0, 0, 1, -a, 0]]), block, zi=np.zeros((1, 2, 1)))
    check("一階低通一致", np.abs(actual - reference).max() < 1e-12)

    print("\n" + ("全部通過。" if not FAILURES else f"失敗 {len(FAILURES)} 項"))
    return 1 if FAILURES else 0


if __name__ == "__main__":
    raise SystemExit(main())
