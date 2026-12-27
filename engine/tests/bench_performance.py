"""效能基準:即時音訊負載,以及離線分離的時間、記憶體、顯存。

    python -m tests.bench_performance                      # 即時音訊 + 分離(GPU)
    python -m tests.bench_performance --only realtime
    python -m tests.bench_performance --only separate --device cpu
    python -m tests.bench_performance --save base.json     # 存成基準
    python -m tests.bench_performance --compare base.json  # 和基準比較

不開任何音訊裝置。數字會受其他程式影響,比較前後要在同一台電腦、差不多空閒時跑。
分離的聲音輸出也會存在 ``--save`` 旁邊的 .npz,``--compare`` 會算出兩次輸出差多少 dB ——
「只省資源、不動音質」的修改,差異應該小到聽不見(< -80 dB)。
"""

from __future__ import annotations

import argparse
import ctypes
import json
import os
import subprocess
import sys
import tempfile
import threading
import time

import numpy as np

SR = 48000
_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


# ── 記憶體 / 顯存 ────────────────────────────────────────────────────────
def memory_mb() -> dict:
    """這個行程的記憶體(MB):目前、峰值、系統預留。非 Windows 只有峰值。"""
    if sys.platform != "win32":
        import resource
        peak = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss
        return {"peak": peak / (2 ** 20 if sys.platform == "darwin" else 1024)}
    from ctypes import wintypes

    class Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("faults", wintypes.DWORD)] + [
            (n, ctypes.c_size_t) for n in ("peak", "now", "a", "b", "c", "d",
                                           "commit", "commit_peak", "private")]
    c = Counters()
    c.cb = ctypes.sizeof(c)
    kernel32 = ctypes.windll.kernel32
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    ctypes.windll.psapi.GetProcessMemoryInfo(
        wintypes.HANDLE(kernel32.GetCurrentProcess()), ctypes.byref(c), c.cb)
    return {k: getattr(c, k) / 2 ** 20 for k in ("now", "peak", "commit", "commit_peak")}


def vram_mb() -> dict:
    """每張 NVIDIA 顯卡目前用掉的顯存。沒有 nvidia-smi 時是空的。"""
    try:
        out = subprocess.run(
            ["nvidia-smi", "--query-gpu=name,memory.used", "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=10, creationflags=_NO_WINDOW).stdout
        return {k.strip(): int(v) for k, v in
                (line.rsplit(",", 1) for line in out.strip().splitlines())}
    except (OSError, ValueError, subprocess.SubprocessError):
        return {}


# ── 即時音訊 ────────────────────────────────────────────────────────────
def bench_realtime(seconds: float = 10.0) -> dict:
    """效果全開跑混音核心,回傳各段佔「一個 block 的時間預算」的百分比。"""
    from ktisv_engine.audio.engine import BLOCK_SIZE, AudioEngine

    rng = np.random.default_rng(1)
    engine = AudioEngine(blocksize=BLOCK_SIZE)
    engine.player.load({"mix": rng.standard_normal((SR * 60, 2), dtype=np.float32) * 0.1})
    engine.player.play()
    engine._mic_stream = object()               # 讓 _produce 認為麥克風已開
    engine.separator.mode = "remove_vocals"
    engine.set_music_pitch(2)
    engine.set_mic_echo(enabled=True)
    engine.set_mic_denoise(enabled=True)
    for eq in (engine.music_eq, engine.mic_eq):
        eq.enabled = True
        for i in range(len(eq.bands)):
            eq.set_gain(i, 3.0)                 # 增益 0 的頻段會被略過,量不到真正的成本

    spent: dict[str, float] = {}

    def watch(owner, label: str) -> None:
        inner = owner.process

        def timed(*args, **kwargs):
            t = time.perf_counter()
            result = inner(*args, **kwargs)
            spent[label] = spent.get(label, 0.0) + time.perf_counter() - t
            return result
        owner.process = timed

    for owner, label in ((engine.separator, "即時分離"), (engine.music_pitch, "變調"),
                         (engine.music_eq, "音樂 EQ"), (engine.mic_eq, "麥克風 EQ"),
                         (engine.mic_denoise, "降噪"), (engine.mic_echo, "回音")):
        watch(owner, label)

    mic = rng.standard_normal((BLOCK_SIZE, 1), dtype=np.float32) * 0.05

    def block() -> float:
        engine._mic_ring.write(mic)
        t = time.perf_counter()
        engine._produce(BLOCK_SIZE)
        return time.perf_counter() - t

    for _ in range(500):
        block()
    spent.clear()
    times = np.array([block() for _ in range(int(SR * seconds / BLOCK_SIZE))])
    budget = BLOCK_SIZE / SR
    result = {"平均 %": times.mean() / budget * 100,
              "p99 %": np.percentile(times, 99) / budget * 100}
    for label, total in spent.items():
        result[f"{label} %"] = total / (len(times) * budget) * 100
    return result


# ── 離線分離 ────────────────────────────────────────────────────────────
def _test_song(path: str, seconds: float) -> None:
    """可重現的假歌:和弦 + 置中的顫音旋律 + 噪音。只用來比較前後,不代表分離品質。"""
    from ktisv_engine.media import ffmpeg

    t = np.arange(int(44100 * seconds)) / 44100
    rng = np.random.default_rng(7)
    voice = 0.2 * np.sin(2 * np.pi * 330 * t + 4 * np.sin(2 * np.pi * 5.5 * t))
    left = sum(0.08 * np.sin(2 * np.pi * f * t) for f in (110, 220, 277.2))
    right = sum(0.08 * np.sin(2 * np.pi * f * t) for f in (110, 164.8, 329.6))
    noise = rng.standard_normal((len(t), 2)) * 0.01
    ffmpeg.encode_wav(path, (np.column_stack([left + voice, right + voice]) + noise)
                      .astype(np.float32), 44100)


def separate_child(model: str, song: str, output: str) -> None:
    """在乾淨的行程裡跑一次真正的 separate(),量峰值與跑完之後還剩多少。"""
    import gc

    import onnxruntime  # noqa: F401 —— 套件本身的記憶體不算在分離頭上

    from ktisv_engine.media import onnx_separator

    before, vram_before = memory_mb(), vram_mb()
    peak_vram = dict(vram_before)
    done = threading.Event()

    def poll() -> None:
        while not done.wait(0.3):
            for name, used in vram_mb().items():
                peak_vram[name] = max(peak_vram.get(name, 0), used)

    watcher = threading.Thread(target=poll, daemon=True)
    watcher.start()
    used_device = []
    make = onnx_separator._make_session

    def spy(*args, **kwargs):
        session = make(*args, **kwargs)
        used_device.append(session.get_providers()[0])
        return session

    onnx_separator._make_session = spy
    started = time.perf_counter()
    stems = onnx_separator.separate(song, model)
    elapsed = time.perf_counter() - started
    done.set()
    watcher.join()
    np.savez(output, vocals=stems.vocals, instrumental=stems.instrumental)
    stems_mb = (stems.vocals.nbytes + stems.instrumental.nbytes) / 2 ** 20
    del stems
    after_now = memory_mb()                     # 不先 gc:要看的是平常會不會自己放掉
    gc.collect()
    time.sleep(1.0)
    after, vram_after = memory_mb(), vram_mb()
    result = {"裝置": used_device[-1], "秒數": elapsed, "音軌 MB": stems_mb}
    for key, label in (("peak", "記憶體峰值 MB"), ("commit_peak", "預留峰值 MB")):
        if key in after:
            result[label] = after[key]
    if "now" in after:
        result["分離後多佔 MB"] = after_now["now"] - before["now"]
        result["分離後多預留 MB"] = after["commit"] - before["commit"]
    for name, used in vram_after.items():
        result[f"{name} 顯存峰值增加 MB"] = peak_vram[name] - vram_before.get(name, 0)
        result[f"{name} 分離後多佔 MB"] = used - vram_before.get(name, 0)
    print("RESULT " + json.dumps(result, ensure_ascii=True), flush=True)


def bench_separate(device: str, seconds: float, output: str) -> dict:
    from ktisv_engine.media import onnx_separator

    models = onnx_separator.list_models()
    if not models:
        return {"略過": "沒有 .onnx 模型"}
    with tempfile.TemporaryDirectory() as folder:
        song = os.path.join(folder, "song.wav")
        _test_song(song, seconds)
        env = dict(os.environ, KTISV_ONNX_DEVICE=device, PYTHONIOENCODING="utf-8")
        run = subprocess.run([sys.executable, "-m", "tests.bench_performance", "--child",
                              models[0]["path"], song, output],
                             capture_output=True, text=True, encoding="utf-8", env=env,
                             creationflags=_NO_WINDOW)
    for line in run.stdout.splitlines():
        if line.startswith("RESULT "):
            return json.loads(line[7:])
    return {"失敗": run.stderr[-1500:]}


def difference_db(a_path: str, b_path: str) -> dict:
    """兩次分離輸出的差異,相對於原本的音量。"""
    result = {}
    with np.load(a_path) as a, np.load(b_path) as b:
        for name in a.files:
            x, y = a[name], b[name]
            n = min(len(x), len(y))
            error = float(np.mean((x[:n] - y[:n]) ** 2))
            level = float(np.mean(x[:n] ** 2))
            result[name] = 10 * np.log10(max(error, 1e-20) / max(level, 1e-20))
    return result


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--only", choices=("realtime", "separate"))
    parser.add_argument("--device", choices=("gpu", "cpu"), default="gpu")
    parser.add_argument("--seconds", type=float, default=16.0, help="分離用的測試歌長度")
    parser.add_argument("--save", help="把結果存成這個 .json")
    parser.add_argument("--compare", help="和這個 .json 比較")
    parser.add_argument("--child", nargs=3, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.child:
        separate_child(*args.child)
        return 0

    results: dict[str, dict] = {}
    if args.only != "separate":
        results["即時音訊"] = bench_realtime()
    with tempfile.TemporaryDirectory() as folder:
        output = os.path.splitext(args.save)[0] + ".npz" if args.save \
            else os.path.join(folder, "out.npz")
        if args.only != "realtime":
            results[f"分離({args.device})"] = bench_separate(args.device, args.seconds, output)

        base = {}
        if args.compare:
            with open(args.compare, encoding="utf-8") as fh:
                base = json.load(fh)
        for title, values in results.items():
            print(title)
            for name, value in values.items():
                old = base.get(title, {}).get(name)
                text = f"{value:9.1f}" if isinstance(value, float) else str(value)
                print(f"  {name:28s} {text}" + (f"   原本 {old:.1f}"
                      if isinstance(old, (int, float)) else ""))
        if args.compare:
            reference = os.path.splitext(args.compare)[0] + ".npz"
            if os.path.isfile(reference) and os.path.isfile(output):
                for name, db in difference_db(reference, output).items():
                    print(f"  輸出差異 {name}: {db:.1f} dB")
    if args.save:
        with open(args.save, "w", encoding="utf-8") as fh:
            json.dump(results, fh, ensure_ascii=False, indent=2)
    return 1 if any("失敗" in v for v in results.values()) else 0


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
