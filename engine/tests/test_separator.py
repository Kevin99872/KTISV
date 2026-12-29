"""離線分離(自訓 ONNX 模型)的測試。不需要模型檔、GPU 或 ffmpeg。

    python -m tests.test_separator
"""

from __future__ import annotations

import os
import sys
import tempfile
import time
import wave

import numpy as np

from ktisv_engine.media import ffmpeg
from ktisv_engine.media import onnx_separator as sep

FAILURES: list[str] = []


def check(name: str, ok: bool, detail: str = "") -> None:
    print(f"  [{'ok  ' if ok else 'FAIL'}] {name}" + (f"  — {detail}" if detail else ""))
    if not ok:
        FAILURES.append(name)


def test_gpu_probe() -> None:
    print("GPU 自檢子行程")
    original = sep._probe_command
    with tempfile.TemporaryDirectory() as folder:
        model = os.path.join(folder, "m.onnx")
        open(model, "wb").close()

        def child(code: str):
            sep._probe_command = lambda *_: ([sys.executable, "-c", code], dict(os.environ))

        try:
            sep._GPU_PROBED.clear()
            # 空指標讀取 = 驅動壞掉時 DirectML 的那種當法
            child("import ctypes; ctypes.string_at(0)")
            check("子行程 access violation → 回 False,這個行程還活著",
                  sep._gpu_probe(model, "X") is False)
            child("raise SystemExit(3)")
            check("自檢沒過 → False", sep._gpu_probe(model, "X") is False)
            child("raise SystemExit(0)")
            check("自檢通過 → True", sep._gpu_probe(model, "X") is True)
            child("raise SystemExit(3)")
            check("通過的結果有記住,不再開子行程", sep._gpu_probe(model, "X") is True)
            os.utime(model, (1, 1))
            check("模型檔換過就重新自檢", sep._gpu_probe(model, "X") is False)
        finally:
            sep._probe_command = original
            sep._GPU_PROBED.clear()


def test_gpu_probe_too_slow() -> None:
    print("GPU 自檢:太慢的顯示卡")
    original = sep._probe_command, sep._PROBE_RUN_LIMIT, sep._PROBE_TIMEOUT
    loaded = f"open(os.environ['{sep._PROBE_LOADED_ENV}'], 'wb').close()"
    with tempfile.TemporaryDirectory() as folder:
        model = os.path.join(folder, "m.onnx")
        open(model, "wb").close()

        def probe(code: str) -> tuple[bool, float]:
            sep._GPU_PROBED.clear()
            sep._probe_command = lambda *_: ([sys.executable, "-c", "import os, time; " + code],
                                             dict(os.environ))
            started = time.monotonic()
            return sep._gpu_probe(model, "X"), time.monotonic() - started

        try:
            sep._PROBE_RUN_LIMIT, sep._PROBE_TIMEOUT = 1.0, 15.0
            ok, took = probe(f"{loaded}; time.sleep(60)")
            check("載入後試跑太久 → False,不等到總上限", not ok and took < 12, f"{took:.1f} 秒")
            ok, took = probe(f"time.sleep(2.5); {loaded}")
            check("只是載入慢、試跑很快 → True", ok, f"{took:.1f} 秒")
            sep._PROBE_TIMEOUT = 1.0
            ok, took = probe("time.sleep(60)")
            check("一直載入不完 → False", not ok and took < 12, f"{took:.1f} 秒")
        finally:
            sep._probe_command, sep._PROBE_RUN_LIMIT, sep._PROBE_TIMEOUT = original
            sep._GPU_PROBED.clear()


def test_resample() -> None:
    print("重取樣 44.1k → 48k")
    t_in = np.arange(44100) / 44100
    t_out = np.arange(48000) / 48000
    for freq in (1000, 10000, 15000):
        x = (0.5 * np.sin(2 * np.pi * freq * t_in)).astype(np.float32)[:, None].repeat(2, 1)
        y = sep._resample(x, 44100, 48000)
        ideal = 0.5 * np.sin(2 * np.pi * freq * t_out)
        mid = slice(1000, 47000)                    # 濾波器的頭尾暫態不算
        snr = 10 * np.log10(np.sum(ideal[mid] ** 2) / np.sum((y[mid, 0] - ideal[mid]) ** 2))
        check(f"{freq // 1000} kHz 失真夠低", snr > 40, f"SNR {snr:.1f} dB")
    check("長度與型別正確", y.shape == (48000, 2) and y.dtype == np.float32, f"{y.shape} {y.dtype}")


def test_encode_wav_atomic() -> None:
    print("分離快取寫檔")
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "vocals.wav")
        ffmpeg.encode_wav(path, np.zeros((100, 2), np.float32), 44100)
        with wave.open(path, "rb") as wf:
            check("寫得出正常的 WAV", wf.getnframes() == 100)
        os.remove(path)

        original = wave.Wave_write.writeframesraw

        interruptions = []

        def interrupted(self, data):
            original(self, data[:40])
            interruptions.append(len(data[:40]))
            raise KeyboardInterrupt

        wave.Wave_write.writeframesraw = interrupted
        try:
            ffmpeg.encode_wav(path, np.zeros((100, 2), np.float32), 44100)
        except KeyboardInterrupt:
            pass
        finally:
            wave.Wave_write.writeframesraw = original
        check("真的有在寫到一半時中斷", interruptions == [40], f"{interruptions}")
        check("寫到一半中斷不會留下半截的快取", os.listdir(folder) == [], f"{os.listdir(folder)}")


def test_chunking() -> None:
    print("分塊與重疊相加")
    seg = 1000
    chunks: list[np.ndarray] = []

    class Half:
        """假模型:人聲 = 伴奏 = 輸入的一半。重疊相加正確的話可以精確還原。"""

        def get_inputs(self):
            return [type("I", (), {"name": "mix", "shape": [1, 2, seg]})()]

        def get_providers(self):
            return ["CPUExecutionProvider"]

        def run(self, _names, feed):
            x = feed["mix"]
            chunks.append(x[0, 0].copy())
            return [x * 0.5, x * 0.5]

    original = sep._make_session, ffmpeg.decode_to_array
    rng = np.random.default_rng(0)
    try:
        sep._make_session = lambda *a, **k: Half()
        with tempfile.NamedTemporaryFile(suffix=".onnx", delete=False) as fh:
            model = fh.name
        for total in (300, 1000, 1001, 1500, 2000, 3123, 4000):
            # 全部非零,補零的片段才認得出來
            audio = (rng.uniform(0.1, 0.5, (total, 2))).astype(np.float32)
            ffmpeg.decode_to_array = lambda *a, **k: audio
            chunks.clear()
            stems = sep.separate("x", model, samplerate=44100)
            error = float(np.max(np.abs(stems.instrumental - audio * 0.5)))
            padded = sum(bool(np.any(c == 0)) for c in chunks)
            ok = len(stems.instrumental) == total and error < 1e-6
            if total >= seg:
                ok = ok and padded == 0
            check(f"長度 {total}:精確還原" + ("、沒有補零的片段" if total >= seg else ""), ok,
                  f"誤差 {error:.1e},{len(chunks)} 塊,補零 {padded} 塊")
    finally:
        sep._make_session, ffmpeg.decode_to_array = original
        os.remove(model)


def test_refine() -> None:
    print("精修:去相關與兩輪推論")
    rng = np.random.default_rng(1)
    n = 44100 * 4
    v = rng.standard_normal((n, 2)).astype(np.float32) * 0.1
    clean = rng.standard_normal((n, 2)).astype(np.float32) * 0.1

    # 1) 伴奏估計裡混了 0.3 倍人聲 → 扣掉一部分;乾淨的伴奏不被傷到
    leaky = clean + 0.3 * v
    out = sep.decorrelate_vocal_leak(leaky, v)

    def coef(x):                      # 投影到人聲上的係數
        return float(np.sum(x * v) / np.sum(v * v))

    check("同相的人聲殘留被扣掉(0.3 → 0.2 以下)", coef(out) < 0.2, f"{coef(leaky):.3f} → {coef(out):.3f}")
    keep = float(np.sum(out ** 2) / np.sum(leaky ** 2))
    check("沒有被挖空(能量保留 70% 以上)", keep > 0.7, f"能量比 {keep:.3f}")
    check("長度與形狀不變", out.shape == leaky.shape and out.dtype == np.float32, f"{out.shape} {out.dtype}")
    untouched = sep.decorrelate_vocal_leak(clean, v)
    err = float(np.sum((untouched - clean) ** 2) / np.sum(clean ** 2))
    # 白噪音在 0.77 秒的窗內本來就有偶然的相關,會被扣掉約 1% 能量(0.04 dB);真音樂更少
    check("跟人聲不相關的伴奏幾乎原封不動(能量損失 3% 以下)", err < 0.03, f"相對誤差 {err:.4f}")

    # 2) refine_vocals:伴奏 + 人聲 = 混音;第二輪的輸入是 混音 + 第一輪人聲
    audio = clean + v
    seen = []

    def second(x):
        seen.append(x.copy())
        return v * (1.0 + sep.REFINE_BOOST)     # 假模型:剛好回答「人聲放大後」的人聲

    instrumental, vocals = sep.refine_vocals(audio, v * 0.9, second)
    check("第二輪輸入 = 混音 + 第一輪人聲", np.allclose(seen[0], audio + sep.REFINE_BOOST * v * 0.9, atol=1e-6))
    check("伴奏 + 人聲 = 混音", float(np.max(np.abs(instrumental + vocals - audio))) < 1e-5,
          f"{float(np.max(np.abs(instrumental + vocals - audio))):.1e}")

    # 3) separate():refine 開 → 推論兩輪;自動模式在 CPU 上不開
    seg, calls = 1000, [0]

    class Half:
        def get_inputs(self):
            return [type("I", (), {"name": "mix", "shape": [1, 2, seg]})()]

        def get_providers(self):
            return ["CPUExecutionProvider"]

        def run(self, _names, feed):
            calls[0] += 1
            x = feed["mix"]
            return [x * 0.5, x * 0.5]

    original = sep._make_session, ffmpeg.decode_to_array
    audio = rng.uniform(-0.3, 0.3, (3000, 2)).astype(np.float32)
    try:
        sep._make_session = lambda *a, **k: Half()
        ffmpeg.decode_to_array = lambda *a, **k: audio
        with tempfile.NamedTemporaryFile(suffix=".onnx", delete=False) as fh:
            model = fh.name
        sep.separate("x", model, samplerate=44100, refine=False)
        one = calls[0]
        calls[0] = 0
        stems = sep.separate("x", model, samplerate=44100, refine=True)
        check("refine=True → 推論次數 ×2", calls[0] == 2 * one, f"{one} → {calls[0]}")
        check("精修後長度不變、沒有 NaN", len(stems.instrumental) == 3000 and bool(np.all(np.isfinite(stems.instrumental))))
        check("精修後 伴奏 + 人聲 = 混音", float(np.max(np.abs(stems.instrumental + stems.vocals - audio))) < 1e-4)
        calls[0] = 0
        sep.separate("x", model, samplerate=44100, refine=None)
        check("auto(CPU)→ 不精修", calls[0] == one, f"{calls[0]} 次")
    finally:
        sep._make_session, ffmpeg.decode_to_array = original
        os.remove(model)


def test_cancel_during_separation() -> None:
    print("分離中取消")
    import threading

    from ktisv_engine import session as session_mod

    def load(cancel_first: bool) -> list[str]:
        events: list[str] = []
        s = session_mod.Session.__new__(session_mod.Session)    # 不開伺服器與音訊
        s._cancel = threading.Event()
        s._emit = lambda name, data: events.append(name)
        s._progress = lambda *a: None
        s._log = lambda *a: None
        s._busy_stage, s._busy_progress = "", 0.0

        def boom(_source):
            if cancel_first:
                s._cancel.set()
            raise sep.OnnxSeparatorError("已取消分離。" if cancel_first else "推論失敗")

        original = session_mod.youtube.is_url, session_mod.ffmpeg_mod.have_ffmpeg
        session_mod.youtube.is_url, session_mod.ffmpeg_mod.have_ffmpeg = boom, lambda: True
        try:
            s._load_worker("song.mp3", False)
        finally:
            session_mod.youtube.is_url, session_mod.ffmpeg_mod.have_ffmpeg = original
        return events

    events = load(cancel_first=True)
    check("分離器因取消而丟例外 → 回報已取消,不是失敗",
          "load_cancelled" in events and "load_failed" not in events, f"{events}")
    events = load(cancel_first=False)
    check("真的失敗仍回報失敗", "load_failed" in events, f"{events}")


def test_release_model() -> None:
    print("分離後釋放模型")
    import weakref

    seg = 1000
    alive: list[weakref.ref] = []

    class Model:
        def __init__(self, broken: bool) -> None:
            self.broken = broken

        def get_inputs(self):
            return [type("I", (), {"name": "mix", "shape": [1, 2, seg]})()]

        def get_providers(self):
            return ["DmlExecutionProvider" if self.broken else "CPUExecutionProvider"]

        def run(self, _names, feed):
            if self.broken:
                raise RuntimeError("887A0006")
            return [feed["mix"] * 0.5, feed["mix"] * 0.5]

    def make(path, *_a, **_k):
        held.append(sum(ref() is not None for ref in alive))
        model = Model(broken="gpu" in os.path.basename(path))
        alive.append(weakref.ref(model))
        return model

    def resample(x, *_a):
        held.append(sum(ref() is not None for ref in alive))
        return x

    audio = np.random.default_rng(0).uniform(0.1, 0.5, (2500, 2)).astype(np.float32)
    original = sep._make_session, ffmpeg.decode_to_array, sep._resample
    failed = set(sep._GPU_FAILED)
    with tempfile.TemporaryDirectory() as folder:
        paths = [os.path.join(folder, name) for name in ("gpu.onnx", "small.onnx")]
        for path in paths:
            open(path, "wb").close()
        try:
            sep._make_session, sep._resample = make, resample
            ffmpeg.decode_to_array = lambda *a, **k: audio
            held: list[int] = []
            sep.separate("x", paths[1], samplerate=48000)
            check("重取樣之前就放掉模型", held == [0, 0, 0], f"當時還活著的模型數 {held}")
            alive.clear()
            held = []
            sep.separate("x", paths[0], samplerate=44100, cpu_fallback_model=paths[1])
            check("改用 CPU 模型之前先放掉 GPU 模型", held == [0, 0], f"{held}")
        finally:
            sep._make_session, ffmpeg.decode_to_array, sep._resample = original
            sep._GPU_FAILED.clear()
            sep._GPU_FAILED.update(failed)


def main() -> int:
    for fn in (test_gpu_probe, test_gpu_probe_too_slow, test_chunking, test_resample, test_encode_wav_atomic,
               test_refine, test_cancel_during_separation,
               test_release_model):
        fn()
        print()
    if FAILURES:
        print(f"{len(FAILURES)} 項未通過: " + ", ".join(FAILURES))
        return 1
    print("全部通過。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
