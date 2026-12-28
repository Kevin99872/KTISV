"""競態、資源回收與錯誤處理的回歸測試 —— 不開任何音訊裝置、不用 GPU、不連網路。

    python -m tests.test_robustness        (在 engine 目錄下執行)
"""

from __future__ import annotations

import contextlib
import json
import os
import subprocess
import sys
import tempfile
import threading
import time

import numpy as np

from ktisv_engine import ipc, paths
from ktisv_engine.audio import engine as engine_mod
from ktisv_engine.dsp.denoise import MicDenoiser
from ktisv_engine.dsp.eq import GraphicEQ
from ktisv_engine.dsp.pitch import PitchShifter
from ktisv_engine.media import ffmpeg, procs, separator, youtube

FAILURES: list[str] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    mark = "ok  " if condition else "FAIL"
    print(f"  [{mark}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


def raises(fn) -> bool:
    try:
        fn()
    except Exception:
        return True
    return False


def test_ipc_queue_full() -> None:
    print("IPC 佇列塞滿")
    client = ipc._Client(None, None)
    while not client.out.full():
        client.send({"event": "meters"})
    client.close()
    items = []
    while not client.out.empty():
        items.append(client.out.get_nowait())
    check("佇列滿時 close() 仍送得出結束記號", items[-1] is None)


def test_input_validation() -> None:
    print("參數驗證")
    engine = engine_mod.AudioEngine()
    check("set_flag 不能蓋掉推桿", raises(lambda: engine.set_flag("music_fader", True)))
    check("蓋不掉之後混音照常", not raises(lambda: engine._produce(128)))
    check("增益 NaN 被拒絕(dB)", raises(lambda: engine.set_gain_db("master_hp", float("nan"))))
    check("增益 NaN 被拒絕(線性)",
          raises(lambda: engine.set_gain_linear("master_hp", float("nan"))))
    check("被拒絕後維持原值", engine.params.master_hp.target == 0.8)


def test_eq_lost_update() -> None:
    print("EQ:收斂瞬間收到的新目標不能遺失")
    eq = GraphicEQ(48000, 1)
    eq.set_gain(4, 6.0)
    original = eq._advance
    changed = []

    def advance(bands, frames):
        done = original(bands, frames)
        if done and not changed:          # 音訊執行緒剛判定收斂,控制執行緒插進來
            changed.append(True)
            eq.set_gain(4, -6.0)
        return done

    eq._advance = advance
    block = np.zeros((512, 1), np.float32)
    for _ in range(400):
        eq.process(block)
    check("第二次調整有套用", abs(eq._bands[4].cur_gain + 6.0) < 0.01,
          f"{eq._bands[4].cur_gain:.2f} dB")


def stress(process, mutate, seconds: int = 1500) -> str:
    """一條執行緒跑音訊區塊、另一條狂改參數。回傳第一個例外。"""
    stop = threading.Event()

    def control() -> None:
        while not stop.is_set():
            mutate()

    previous = sys.getswitchinterval()
    sys.setswitchinterval(1e-6)
    thread = threading.Thread(target=control, daemon=True)
    thread.start()
    try:
        for _ in range(seconds):
            process()
    except Exception as exc:
        return f"{type(exc).__name__}: {exc}"
    finally:
        stop.set()
        thread.join()
        sys.setswitchinterval(previous)
    return ""


def test_live_parameter_changes() -> None:
    print("播放中改參數")
    rng = np.random.default_rng(0)
    mono = rng.uniform(-0.1, 0.1, (128, 1)).astype(np.float32)
    stereo = np.repeat(mono, 2, axis=1)

    denoise = MicDenoiser(48000, 1)
    denoise.enabled = True
    hum = [0.0]

    def toggle_hum() -> None:
        hum[0] = 50.0 - hum[0]
        denoise.hum_hz = hum[0]

    error = stress(lambda: denoise.process(mono), toggle_hum)
    check("降噪:改濾波器段數不會讓回呼丟例外", not error, error)

    pitch = PitchShifter(48000, 2)
    pitch.semitones = 2
    key = [2]

    def toggle_key() -> None:
        key[0] = 2 - key[0]
        pitch.semitones = key[0]

    error = stress(lambda: pitch.process(stereo), toggle_key)
    check("變調:切換 key 不會讓回呼丟例外", not error, error)


def test_rescan_devices() -> None:
    print("重新掃描裝置")
    devices = engine_mod.devices_mod
    original = devices.list_devices
    table = [{1: "耳機", 2: "麥克風"}]
    devices.list_devices = lambda: {
        "outputs": [{"index": i, "name": n, "hostapi": "W"} for i, n in table[0].items()],
        "inputs": []}
    try:
        engine = engine_mod.AudioEngine()
        calls: list[str] = []
        engine._open_streams = lambda: calls.append("open")
        engine._close_streams = lambda: calls.append("close")
        engine.headphone_device, engine.mic_device = 1, 2
        engine.start()
        calls.clear()

        def rescan() -> None:
            calls.append("rescan")
            table[0] = {5: "耳機"}

        engine.rescan_devices(rescan)
        check("先關串流、掃描、再開", calls == ["close", "rescan", "open"], str(calls))
        check("裝置依名稱找回", engine.headphone_device == 5, str(engine.headphone_device))
        check("拔掉的裝置取消選擇", engine.mic_device is None, str(engine.mic_device))
        check("仍在執行中", engine.running)
    finally:
        devices.list_devices = original


def test_demucs_partial_output() -> None:
    print("Demucs 中斷不留半截快取")
    original = separator._run_demucs, separator.resolve_python, separator.ffmpeg.decode_to_array
    previous = os.environ.get("KTISV_DATA_DIR")
    with tempfile.TemporaryDirectory() as folder:
        os.environ["KTISV_DATA_DIR"] = folder
        song = os.path.join(folder, "song.wav")
        open(song, "wb").write(b"x" * 100)
        runs: list[str] = []

        def fake(interrupt: bool):
            def run(_path, out_root, model, *_args):
                runs.append(out_root)
                os.makedirs(os.path.join(out_root, model), exist_ok=True)
                for name in ("vocals.wav", "no_vocals.wav"):
                    separator.ffmpeg.encode_wav(os.path.join(out_root, model, name),
                                                np.zeros((10, 2), np.float32), 44100)
                if interrupt:
                    raise separator.DemucsError("中斷")
            return run

        try:
            separator.resolve_python = lambda: ""
            separator.ffmpeg.decode_to_array = lambda *a, **k: np.zeros((10, 2), np.float32)
            separator._run_demucs = fake(True)
            raises(lambda: separator.separate(song))
            separator._run_demucs = fake(False)
            separator.separate(song)
            check("中斷後會重新分離", len(runs) == 2, f"{len(runs)} 次")
            separator.separate(song)
            check("完成的結果有進快取", len(runs) == 2, f"{len(runs)} 次")
        finally:
            separator._run_demucs, separator.resolve_python, separator.ffmpeg.decode_to_array = original
            if previous is None:
                os.environ.pop("KTISV_DATA_DIR", None)
            else:
                os.environ["KTISV_DATA_DIR"] = previous


def test_session() -> None:
    print("工作階段")
    from ktisv_engine import session as session_mod

    previous = os.environ.get("KTISV_DATA_DIR")
    with tempfile.TemporaryDirectory() as folder:
        os.environ["KTISV_DATA_DIR"] = folder
        try:
            session = session_mod.Session()
            events: list[str] = []
            session._emit = lambda name, data=None: events.append(name)

            path = session.cmd_save_settings({"data": {"a": 1}})["path"]
            raises(lambda: session.cmd_save_settings({"data": {"a": object()}}))
            with open(path, encoding="utf-8") as fh:
                check("寫入失敗時原設定檔完好", json.load(fh) == {"a": 1})

            engine = session.engine
            engine._open_streams = engine._close_streams = lambda: None
            engine.headphone_device, engine.mic_device = 0, 1
            engine._calibration_clips = [np.zeros(10, np.float32)] * 4
            engine.start()
            session._calibrating = True
            engine.start_calibration()
            engine.stop()
            session._calibration_worker()
            check("校準中停止音訊 → 回報失敗", events[-1:] == ["calibration_failed"], str(events))
            check("之後可以再校準", session._calibrating is False)

            events.clear()
            engine.start()
            engine.start_calibration()
            stall = session_mod.CALIBRATION_STALL_SECONDS
            session_mod.CALIBRATION_STALL_SECONDS = 0.2
            try:
                session._calibration_worker()      # 沒有回呼,進度不會動
            finally:
                session_mod.CALIBRATION_STALL_SECONDS = stall
            check("串流沒回應 → 校準不會永遠卡住", events[-1:] == ["calibration_failed"])

            session.lyrics = {"lines": ["上一首"]}
            old = session._lyrics_cancel
            session._drop_lyrics()
            check("作廢歌詞會清掉舊內容並取消舊工作", session.lyrics is None and old.is_set())
        finally:
            if previous is None:
                os.environ.pop("KTISV_DATA_DIR", None)
            else:
                os.environ["KTISV_DATA_DIR"] = previous


@contextlib.contextmanager
def data_dir():
    previous = os.environ.get("KTISV_DATA_DIR")
    with tempfile.TemporaryDirectory() as folder:
        os.environ["KTISV_DATA_DIR"] = folder
        try:
            yield folder
        finally:
            if previous is None:
                os.environ.pop("KTISV_DATA_DIR", None)
            else:
                os.environ["KTISV_DATA_DIR"] = previous


def wait_until(condition, seconds: float = 10.0) -> bool:
    deadline = time.monotonic() + seconds
    while not condition():
        if time.monotonic() > deadline:
            return False
        time.sleep(0.02)
    return True


def test_tuning_exclusion() -> None:
    print("自動調校與啟停/換裝置互斥")
    from ktisv_engine import session as session_mod

    with data_dir():
        session = session_mod.Session()
        session._emit = lambda name, data=None: None
        engine = session.engine
        engine._open_streams = engine._close_streams = lambda: None
        engine.headphone_device, engine.mic_device = 0, 1
        engine.set_blocksize(256)
        engine.start()
        session.cmd_tune_latency({})
        check("調校真的在跑", wait_until(lambda: engine.blocksize != 256))
        for name, call in (
            ("啟動", lambda: session.cmd_engine_start({})),
            ("重啟", lambda: session.cmd_engine_restart({})),
            ("換裝置", lambda: session.cmd_set_devices({"headphone": 5})),
            ("改音訊選項", lambda: session.cmd_set_audio_options({"blocksize": 64})),
            ("校準", lambda: session.cmd_start_calibration({})),
        ):
            check(f"調校中拒絕{name}", raises(call))
        check("裝置沒有被改掉", engine.headphone_device == 0)

        started = time.monotonic()
        session.cmd_engine_stop({})
        check("停止會中斷調校並生效", not engine.running and not session._tuning,
              f"{time.monotonic() - started:.1f} s")
        check("原本的設定還原", engine.blocksize == 256 and not engine.exclusive_mode)

        engine.start()
        session.cmd_tune_latency({})
        session.shutdown()
        check("關閉引擎時調校不會把串流開回來", not engine.running and not session._tuning)


def test_limiter_bypass() -> None:
    print("限幅器旁通後不吐舊聲音")
    engine = engine_mod.AudioEngine()
    loud = [0.5]
    engine.player.read = lambda frames: np.full((frames, 2), loud[0], np.float32)
    engine.separator.mode = "off"
    engine.separator.process = engine.music_eq.process = lambda x: x

    def peak() -> tuple[float, float]:
        hp, vc = engine._produce(128)
        return float(np.abs(hp).max()), float(np.abs(vc).max())

    for flag, index in (("limiter", 0), ("limiter", 1), ("monitor_send", 0)):
        loud[0] = 0.5
        engine.params.limiter, engine.params.monitor_send = True, False
        for _ in range(40):
            peak()
        setattr(engine.params, flag, flag == "monitor_send")
        loud[0] = 0.0
        for _ in range(40):
            peak()
        setattr(engine.params, flag, flag != "monitor_send")
        check(f"{flag} 切回後({'耳機' if index == 0 else 'Discord'})沒有殘留",
              peak()[index] == 0.0)


def test_decode_cancel() -> None:
    print("解碼可以中途取消")
    command = [sys.executable, "-c", "import time; time.sleep(30)"]
    ffmpeg.ffmpeg_path()                      # 定位本身可能開子行程,要在換掉 Popen 之前
    original = ffmpeg.subprocess.Popen
    spawned = []

    def fake(_cmd, **kwargs):
        spawned.append(original(command, **kwargs))
        return spawned[-1]

    ffmpeg.subprocess.Popen = fake
    stop = threading.Event()
    threading.Timer(0.3, stop.set).start()
    started = time.monotonic()
    try:
        ffmpeg.decode_to_array("x.wav", cancel=stop.is_set)
        outcome = "沒有丟例外"
    except ffmpeg.DecodeCancelled:
        outcome = ""
    finally:
        ffmpeg.subprocess.Popen = original
    check("取消後很快返回", not outcome and time.monotonic() - started < 5, outcome)
    check("ffmpeg 行程已結束", spawned[0].poll() is not None)


def test_decode_limit() -> None:
    print("太長的檔案不會整個讀進記憶體")
    original = ffmpeg.MAX_SECONDS
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "long.wav")
        ffmpeg.encode_wav(path, np.full((48000 * 3, 2), 0.25, np.float32), 48000)
        check("讀得出檔頭寫的長度", abs(ffmpeg.probe_duration(path) - 3.0) < 0.05)
        check("上限以內照常解碼", ffmpeg.decode_to_array(path).shape == (48000 * 3, 2))
        ffmpeg.MAX_SECONDS = 1
        try:
            ffmpeg.decode_to_array(path)
            outcome = "沒有丟例外"
        except ffmpeg.AudioTooLong:
            outcome = ""
        finally:
            ffmpeg.MAX_SECONDS = original
        check("超過上限就停下來", not outcome, outcome)


def test_download_cancel() -> None:
    print("下載可以中途取消")
    import yt_dlp

    original = yt_dlp.YoutubeDL
    release = threading.Event()
    hook_result: list[str] = []

    class Fake:
        def __init__(self, options):
            self.hook = options.get("progress_hooks", [None])[0]

        sanitize_info = staticmethod(lambda info, remove_private_keys=False: info)

        def __enter__(self):
            return self

        def __exit__(self, *_):
            return False

        def extract_info(self, url, download):
            release.wait(20)                  # 解析網址卡在網路上
            return {"id": "v"}

        def process_ie_result(self, info, download):
            try:
                self.hook({"status": "downloading"})
                hook_result.append("繼續下載")
            except yt_dlp.utils.DownloadCancelled:
                hook_result.append("中止")
                raise
            return {}

    yt_dlp.YoutubeDL = Fake
    stop = threading.Event()
    threading.Timer(0.3, stop.set).start()
    try:
        with data_dir():
            started = time.monotonic()
            try:
                youtube.download_audio("https://example.invalid/v", cancel=stop.is_set)
                outcome = "沒有丟例外"
            except youtube.YoutubeCancelled:
                outcome = ""
            check("卡在解析時也能立刻取消", not outcome and time.monotonic() - started < 5, outcome)
            release.set()
            check("被丟下的下載之後會自己中止", wait_until(lambda: hook_result) and
                  hook_result == ["中止"], str(hook_result))
    finally:
        release.set()
        yt_dlp.YoutubeDL = original


def test_network_messages() -> None:
    print("連不上網路時的訊息")
    for raw, needle in (
        ("Unable to download webpage: <urlopen error [Errno 11001] getaddrinfo failed>", "網路"),
        ("[SSL: CERTIFICATE_VERIFY_FAILED]", "憑證"),
        ("HTTP Error 503: Service Unavailable", "稍"),
        ("HTTP Error 403: Forbidden", "擋下"),
        ("Video unavailable", "移除"),
    ):
        message = youtube._describe_failure(raw)[0]
        check(f"{raw[:40]}", needle in message or "過幾分鐘" in message and needle == "稍",
              message[:30])


def test_demucs_output_capture() -> None:
    print("行程內 Demucs 只攔自己那條執行緒的輸出")
    stop = threading.Event()
    tap = separator._ProgressTap(None, stop.is_set)
    outside: list[str] = []
    real = sys.stderr

    class Sink:
        def write(self, text):
            outside.append(text)
            return len(text)

        def flush(self):
            pass

    def other() -> None:
        try:
            print("其他執行緒的訊息", file=sys.stderr)
        except Exception as exc:
            outside.append(f"例外 {exc}")

    sys.stderr = Sink()
    try:
        with separator._capture_output(tap):
            held = sys.stderr
            stop.set()
            thread = threading.Thread(target=other)
            thread.start()
            thread.join()
            cancelled = raises(lambda: print("50%", file=sys.stderr))
        restored = isinstance(sys.stderr, Sink)
        held.write("事後")
    finally:
        sys.stderr = real
    check("取消只打到分離的執行緒", cancelled and "其他執行緒的訊息" in outside, str(outside))
    check("結束後串流還原、舊參照仍可寫", restored and "事後" in outside)


def test_child_processes() -> None:
    print("關閉引擎時收掉子行程")
    sleeper = [sys.executable, "-c", "import time; time.sleep(30)"]
    codes: list[int] = []

    def run() -> None:
        with procs.child(sleeper) as proc:
            codes.append(proc.wait())

    thread = threading.Thread(target=run, daemon=True)
    thread.start()
    check("子行程有登記", wait_until(lambda: procs._live))
    procs.kill_all()
    thread.join(10)
    check("kill_all 會結束子行程", not thread.is_alive() and not procs._live and codes != [0])

    if os.name != "nt":
        return
    # 引擎被強制結束(finally / atexit 都不會跑)時,靠 job object 收掉
    script = ("import subprocess, sys, time\n"
              "from ktisv_engine.media import procs\n"
              "with procs.child([sys.executable, '-c', 'import time; time.sleep(30)']) as p:\n"
              "    print(p.pid, flush=True)\n"
              "    time.sleep(30)\n")
    env = {**os.environ, "PYTHONPATH": os.pathsep.join(p for p in sys.path if p)}
    # venv 的 python.exe 是跳板,要殺的是真正跑腳本的直譯器
    parent = subprocess.Popen([getattr(sys, "_base_executable", sys.executable), "-c", script],
                              stdout=subprocess.PIPE, text=True, env=env)
    try:
        pid = int(parent.stdout.readline())
    finally:
        parent.kill()
        parent.wait()
        parent.stdout.close()

    import ctypes
    kernel32 = ctypes.windll.kernel32
    handle = kernel32.OpenProcess(0x00100000, False, pid)          # SYNCHRONIZE
    gone = not handle or kernel32.WaitForSingleObject(handle, 5000) == 0
    if handle:
        kernel32.CloseHandle(handle)
    check("父行程被強制結束時子行程跟著結束", gone)


def test_stale_cache() -> None:
    print("舊版留下的半截快取")
    with data_dir():
        def make(key: str, names, truncate: str = "", age: float = 48 * 3600) -> str:
            folder = os.path.join(paths.cache_dir("stems", key), "htdemucs")
            os.makedirs(folder, exist_ok=True)
            for name in names:
                full = os.path.join(folder, name)
                ffmpeg.encode_wav(full, np.zeros((1000, 2), np.float32), 44100)
                if name == truncate:
                    with open(full, "r+b") as fh:
                        fh.truncate(600)
            stamp = time.time() - age
            for entry in [folder, os.path.dirname(folder)] + [
                    os.path.join(folder, n) for n in os.listdir(folder)]:
                os.utime(entry, (stamp, stamp))
            return os.path.dirname(folder)

        pair = ("vocals.wav", "no_vocals.wav")
        good = make("good", pair)
        cut = make("cut", pair, truncate="no_vocals.wav")
        single = make("single", pair[:1])
        fresh = make("fresh", pair[:1], age=0)
        foreign = make("foreign", pair[:1])
        note = os.path.join(foreign, "my-notes.txt")
        open(note, "w").close()
        separator.clean_stem_cache()
        check("完整的快取保留", os.path.isdir(good))
        check("截斷與缺一軌的刪掉", not os.path.isdir(cut) and not os.path.isdir(single))
        check("剛寫入的不動", os.path.isdir(fresh))
        check("有不認得的檔案就不動", os.path.isfile(note))

        first = os.path.join(good, "htdemucs", "vocals.wav")
        second = os.path.join(good, "htdemucs", "no_vocals.wav")
        check("完整性判斷:完整", separator._stems_intact(first, second))
        with open(second, "r+b") as fh:           # 寫入中斷:長度還沒回填
            fh.seek(40)
            fh.write(b"\0\0\0\0")
        check("完整性判斷:長度沒回填", not separator._stems_intact(first, second))


def test_melband_core_bundling() -> None:
    print("melband_core 模型")
    from ktisv_engine.media import melband, onnx_separator

    with data_dir() as folder:
        bundled = os.path.join(folder, "bundled")
        os.makedirs(bundled)
        original = onnx_separator.bundled_models_dir, melband.bundled_models_dir
        onnx_separator.bundled_models_dir = melband.bundled_models_dir = lambda: bundled
        try:
            core = os.path.join(bundled, "melband_core.onnx")
            open(core, "wb").close()
            check("缺 .npz 時不會被當成一般模型",
                  not any("melband" in m["name"] for m in onnx_separator.list_models()))
            open(os.path.join(bundled, "melband_core.npz"), "wb").close()
            check("隨程式附的 melband_core 找得到",
                  os.environ.get("KTISV_MELBAND_CORE") is not None or melband.core_path() == core)
        finally:
            onnx_separator.bundled_models_dir, melband.bundled_models_dir = original


def test_external_demucs_cancel() -> None:
    print("外部 Demucs 沒有輸出時也能取消")
    previous = os.environ.get("PYTHONPATH")
    with data_dir() as folder:
        package = os.path.join(folder, "demucs")
        os.makedirs(package)
        with open(os.path.join(package, "__main__.py"), "w") as fh:
            fh.write("import time; time.sleep(30)\n")
        os.environ["PYTHONPATH"] = folder
        stop = threading.Event()
        threading.Timer(0.5, stop.set).start()
        started = time.monotonic()
        try:
            separator._run_demucs("x.wav", folder, "htdemucs", sys.executable, "cpu",
                                  0, 0.25, None, stop.is_set)
            message = ""
        except separator.DemucsError as exc:
            message = str(exc)
        finally:
            if previous is None:
                os.environ.pop("PYTHONPATH", None)
            else:
                os.environ["PYTHONPATH"] = previous
        check("很快回報取消", "取消" in message and time.monotonic() - started < 8, message)
        check("沒有殘留子行程", not procs._live)


def main() -> int:
    for fn in (test_ipc_queue_full, test_input_validation, test_eq_lost_update,
               test_live_parameter_changes, test_rescan_devices,
               test_demucs_partial_output, test_session,
               test_tuning_exclusion, test_limiter_bypass, test_decode_cancel, test_decode_limit,
               test_download_cancel, test_network_messages, test_demucs_output_capture,
               test_child_processes, test_stale_cache, test_melband_core_bundling,
               test_external_demucs_cancel):
        fn()
        print()
    if FAILURES:
        print(f"{len(FAILURES)} 項未通過: " + ", ".join(FAILURES))
        return 1
    print("全部通過。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
