"""自訓模型的離線分離(ONNX Runtime)。

跟 Demucs 那條路平行,差別在模型是你自己訓的。ONNX 的契約:輸入 ``mixture``,
輸出 ``vocals``、``accompaniment``,形狀 (batch, 聲道, 取樣),長度固定。

為什麼要切塊
------------
匯出時刻意把片段長度**固定**(不設動態軸),理由寫在它的 docstring:
這個 U-Net 的尺寸對齊邏輯沒辦法安全地匯成動態圖。所以整首歌得由這一端
切塊、重疊相加。片段長度不寫死在這裡 —— 直接從 ONNX 的輸入形狀讀出來,
換了模型也不用改程式。

為什麼要重疊
------------
分塊推論的邊界會有接縫:每一塊的頭尾缺少上下文,模型在那裡的判斷最差。
直接首尾相接會聽到規律的「咔、咔」。做法是讓相鄰塊重疊一半,各自乘上
升降斜坡再相加 —— 接縫被斜坡抹平,而且兩塊的權重恆為 1,不會有音量起伏。

殘留人聲抑制
------------
模型輸出的伴奏 = 混音 − 模型估的人聲。模型沒抓到的那一點人聲就原封不動
留在伴奏裡 —— 聽起來是伴奏背後飄著一層很淡的歌聲。

``suppression`` 在模型之後多做一道頻譜後處理:把模型給的兩軌當成先驗,
逐個時頻格算一個偏向伴奏的 Wiener 遮罩

    遮罩 = |伴奏|² / (|伴奏|² + β·|人聲|²)

β = 1 就是標準 Wiener 濾波;β 越大,只要那一格裡模型認為「有一點人聲」,
就把它從伴奏裡拿掉。拿掉的部分歸人聲軌,所以兩軌相加仍然精確還原原曲。
代價是和人聲同頻同時的樂器會跟著變薄,所以做成可調的強度而不是寫死。

模型放哪
--------
兩個地方,都會出現在選單裡:

* ``%LOCALAPPDATA%\\KTISV\\models\\*.onnx`` —— 使用者自己放的。訓練完把檔案
  丟進去就好,不需要重新打包。同名時以這裡的為準。
* 內建模型 —— 打包版在 ``ktisv-engine.exe`` 旁的 ``models\\``,原始碼樹在
  ``engine/models/``。``build.ps1`` 會把後者複製成前者。
"""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import time
from math import gcd
from typing import Callable

import numpy as np

from ..paths import app_data_dir
from . import ffmpeg, procs, stem_cache
from .separator import Stems


class OnnxSeparatorError(RuntimeError):
    pass


def models_dir() -> str:
    path = os.path.join(app_data_dir(), "models")
    os.makedirs(path, exist_ok=True)
    return path


def bundled_models_dir() -> str:
    """跟著程式一起發佈的模型。打包版在 exe 旁邊,原始碼樹在 engine/models。"""
    if getattr(sys, "frozen", False):
        return os.path.join(os.path.dirname(sys.executable), "models")
    return os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(
        os.path.abspath(__file__)))), "models")


def list_models() -> list[dict]:
    """列出可用的自訓模型。最新的排最前面 —— 沒指定時用的就是剛訓練好的那個。"""
    found: dict[str, dict] = {}
    # 內建的先放、使用者資料夾後放:同名時使用者自己放的覆蓋內建的
    for folder, bundled in ((bundled_models_dir(), True), (models_dir(), False)):
        try:
            names = sorted(os.listdir(folder))
        except OSError:
            continue
        for name in names:
            if not name.lower().endswith(".onnx"):
                continue
            full = os.path.join(folder, name)
            # 同資料夾的 Mel-Band 主體(melband_core.onnx + .npz)不是「混音 → 人聲 / 伴奏」模型,
            # 輸入輸出完全不同;列進來的話,它一旦是最新的檔案就會變成預設、分離直接失敗
            if (os.path.isfile(os.path.splitext(full)[0] + ".npz")
                    or name.lower() == "melband_core.onnx"):
                continue
            try:
                size = os.path.getsize(full)
                mtime = os.path.getmtime(full)
            except OSError:
                continue
            stem = os.path.splitext(name)[0]
            found[stem.lower()] = {"name": stem, "path": full, "bytes": size,
                                   "mtime": mtime, "bundled": bundled,
                                   # RoFormer 學生在 GPU 上最好,但 CPU 只有約 1× 即時(U-Net large 約 3×)
                                   "gpu_preferred": "roformer" in stem.lower()}
    models = sorted(found.values(), key=lambda m: m["mtime"], reverse=True)
    # 預設是清單第一個:有 GPU 時「GPU 優先」的模型排前面,只有 CPU 時排到最後(其餘仍是新的在前)
    has_gpu = device_info()["device"] == "gpu"
    return sorted(models, key=lambda m: 0 if m["gpu_preferred"] == has_gpu else 1)


def available() -> tuple[bool, str]:
    """能不能用。回傳 (可用, 不可用的原因)。

    跟 separator.builtin_ready() 一樣只查模組在不在,不真的 import ——
    這個函式會被 status() 呼叫,不能在那條路上付匯入的代價。
    """
    import importlib.util
    if importlib.util.find_spec("onnxruntime") is None:
        return False, "找不到 onnxruntime"
    if not list_models():
        return False, f"{models_dir()} 裡沒有 .onnx 模型"
    return True, ""


def _gpu_providers(ort) -> list:
    """可用的 GPU 執行裝置,依偏好排序。DirectML 不挑顯卡廠牌(DX12 即可),套件也小;
    裝的是 onnxruntime-gpu 時才會有 CUDA。"""
    available = set(ort.get_available_providers())
    return [p for p in ("DmlExecutionProvider", "CUDAExecutionProvider") if p in available]


_GPU_FAILED: set[str] = set()          # 這次執行中 GPU 自檢沒過的模型,不再重試(每次失敗都會讓驅動重置一次)


def _make_session(model_path: str, allow_gpu: bool = True):
    """建立推論 session:有可用 GPU 就用 GPU,沒有(或自檢沒過)就用 CPU。

    ``KTISV_ONNX_DEVICE``:``auto``(預設)/ ``gpu`` / ``cpu``。``allow_gpu=False`` 給已知在
    DirectML 上會出錯的模型用。GPU 建立失敗(驅動太舊、顯存不足…)也退回 CPU,不讓分離整個失敗。
    """
    import onnxruntime as ort

    want = os.environ.get("KTISV_ONNX_DEVICE", "auto").lower()
    key = os.path.abspath(model_path)
    if want != "cpu" and allow_gpu and key not in _GPU_FAILED:
        for provider in _gpu_providers(ort):
            try:
                # 先在子行程試一次:驅動壞掉時 DirectML 會直接 access violation,
                # 那不是 Python 例外,在這個行程裡發生的話整個引擎就沒了
                if not _gpu_probe(model_path, provider):
                    continue
                session = _gpu_session(ort, model_path, provider)
                if session.get_providers()[0] == provider:
                    if _gpu_self_test(session):
                        return session
                    del session
            except Exception:                       # noqa: BLE001 —— 任何 GPU 問題都退回 CPU
                continue
        _GPU_FAILED.add(key)
    return _cpu_session(model_path)


def _gpu_session(ort, model_path: str, provider: str):
    opts = ort.SessionOptions()
    if provider == "DmlExecutionProvider":
        # DirectML 不支援記憶體樣式最佳化與平行執行
        opts.enable_mem_pattern = False
        opts.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    return ort.InferenceSession(model_path, opts,
                                providers=[provider, "CPUExecutionProvider"])


_GPU_PROBED: set[tuple[str, float, str]] = set()   # 子行程自檢通過過的 (模型, mtime, 裝置)
_PROBE_TIMEOUT = 120.0         # 子行程啟動加載入模型的上限。筆電用電池時會降速,載入可能要好幾十秒,別設太短
# 載入模型之後,兩次試跑的時限。顯存不夠的卡(實測 2 GB 的 MX450)不會失敗,只是一直換頁:
# 一段要 35 秒以上,同一台的 CPU 只要 4 秒。跑得完但比 CPU 慢的卡沒有用處,不必等它。
_PROBE_RUN_LIMIT = 20.0
GPU_PROBE_FLAG = "--gpu-selftest"
_PROBE_LOADED_ENV = "KTISV_GPU_PROBE_LOADED"      # 子行程載入完模型就建立這個檔案


def _probe_command(model_path: str, provider: str) -> tuple[list[str], dict]:
    env = dict(os.environ)
    if getattr(sys, "frozen", False):
        return [sys.executable, GPU_PROBE_FLAG, model_path, provider], env
    # 原始碼樹:讓子行程看得到和我們一樣的套件路徑
    env["PYTHONPATH"] = os.pathsep.join(p for p in sys.path if p)
    return [sys.executable, "-m", "ktisv_engine", GPU_PROBE_FLAG, model_path, provider], env


def _gpu_probe(model_path: str, provider: str) -> bool:
    """在子行程裡建 GPU session 並自檢。子行程崩潰、逾時、太慢、失敗都回 False。

    時限由這一端計:DirectML 推論到一半時,子行程自己結束(os._exit、TerminateProcess)
    都會被驅動拖住,實測 MX450 要再等 37 秒以上;從外面結束它則是立刻。

    通過的結果記著,同一個模型這次執行只付一次(多載入一遍模型)。
    """
    key = (os.path.abspath(model_path), os.path.getmtime(model_path), provider)
    if key in _GPU_PROBED:
        return True
    cmd, env = _probe_command(model_path, provider)
    try:
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            loaded = os.path.join(folder, "loaded")
            env[_PROBE_LOADED_ENV] = loaded
            with procs.child(cmd, env=env, stdout=subprocess.DEVNULL,
                             stderr=subprocess.DEVNULL) as proc:
                deadline, running = time.monotonic() + _PROBE_TIMEOUT, False
                while (code := proc.poll()) is None:
                    if not running and os.path.exists(loaded):
                        deadline, running = time.monotonic() + _PROBE_RUN_LIMIT, True
                    if time.monotonic() > deadline:
                        return False
                    time.sleep(0.05)
    except (OSError, subprocess.SubprocessError):
        return False
    if code != 0:
        return False
    _GPU_PROBED.add(key)
    return True


def run_gpu_probe(model_path: str, provider: str) -> int:
    """子行程端(``--gpu-selftest``)。回傳結束碼:0 = 這個模型在這個裝置上能用。"""
    if os.name == "nt":
        import ctypes
        # 崩潰時不要跳「程式已停止運作」的對話框,讓父行程直接拿到結束碼
        ctypes.windll.kernel32.SetErrorMode(0x0001 | 0x0002)
    import onnxruntime as ort

    session = _gpu_session(ort, model_path, provider)
    if os.environ.get(_PROBE_LOADED_ENV):
        open(os.environ[_PROBE_LOADED_ENV], "wb").close()
    ok = session.get_providers()[0] == provider and _gpu_self_test(session)
    return 0 if ok else 3


def _gpu_self_test(session) -> bool:
    """GPU session 先試跑兩次。

    DirectML 遇到不擅長的運算(例如舊版匯出的長核 ConvTranspose)會超過 Windows 的 GPU 逾時,
    第一次推論「靜默」回傳全 0,第二次才拋 887A0006 DEVICE_HUNG。所以要跑兩次,而且檢查輸出
    不是全 0;任一不對就判定這個模型不適合在這張卡上跑。新版匯出(ktisv_tf.onnx_dml)不會有這問題。
    """
    try:
        inp = session.get_inputs()[0]
        shape = [d if isinstance(d, int) and d > 0 else 1 for d in inp.shape]
        x = (np.random.default_rng(0).standard_normal(shape) * 0.1).astype(np.float32)
        for _ in range(2):
            out = session.run(None, {inp.name: x})[0]
        return bool(np.isfinite(out).all() and np.abs(out).max() > 0)
    except Exception:                               # noqa: BLE001
        return False


def _is_gpu(session) -> bool:
    return session.get_providers()[0] != "CPUExecutionProvider"


def _cpu_session(model_path: str):
    import onnxruntime as ort

    opts = ort.SessionOptions()
    # 這是離線工作,但引擎同時還在跑音訊回呼。放任 ORT 吃滿所有核心會
    # 讓音訊執行緒搶不到 CPU,聽起來就是分離時破音。留一半給音訊。
    threads = max(1, (os.cpu_count() or 2) // 2)
    opts.intra_op_num_threads = threads
    opts.inter_op_num_threads = 1
    # 預先規劃的記憶體樣式會和 arena 各佔一份:16 秒的歌實測峰值 3516 → 1985 MB,
    # 輸出逐位元相同、速度沒有差別。連 arena 也關掉可以再少 300 MB,但慢三成,不划算。
    opts.enable_mem_pattern = False
    return ort.InferenceSession(model_path, opts,
                                providers=["CPUExecutionProvider"])


def device_info() -> dict:
    """給前端顯示:這次分離會用哪個裝置。"""
    try:
        import onnxruntime as ort
    except ImportError:
        return {"device": "none", "providers": []}
    gpu = _gpu_providers(ort) if os.environ.get("KTISV_ONNX_DEVICE", "auto").lower() != "cpu" else []
    return {"device": "gpu" if gpu else "cpu", "providers": gpu or ["CPUExecutionProvider"]}


def _segment_length(session) -> int:
    """從 ONNX 的輸入形狀讀出片段取樣數。"""
    shape = session.get_inputs()[0].shape
    length = shape[-1]
    if not isinstance(length, int) or length <= 0:
        raise OnnxSeparatorError(
            f"這個模型的輸入長度是動態的({shape}),但 export.py 應該匯出固定長度。")
    return length


class _CpuFallback(Exception):
    """GPU 中途出事、而且有 CPU 專用模型可換:整首改用那個模型重來。"""


def _vocal_gain(session) -> float:
    """匯出時乘進 vocals 輸出的增益(metadata ``vocal_gain``);舊檔沒寫就是 1。"""
    try:
        return float(session.get_modelmeta().custom_metadata_map.get("vocal_gain", 1.0))
    except Exception:
        return 1.0


def _meta_float(session, key: str, default: float) -> float:
    """ONNX metadata 裡的數值參數;模型沒寫就用引擎預設。

    精修的 ``refine_gain``、``decorrelate_beta`` 每個模型調出來的最佳值不同,所以跟著模型檔走。
    """
    try:
        return float(session.get_modelmeta().custom_metadata_map.get(key, default))
    except Exception:
        return default


def _run_chunks(holder: list, audio: np.ndarray, seg: int, channels: int,
                cancel: Callable[[], bool] | None,
                progress: Callable[[float], None] | None,
                cpu_fallback_model: str | None,
                overlap: float | None = None,
                vocals_only: bool = False) -> tuple[np.ndarray, np.ndarray | None]:
    """整首切塊(預設重疊一半、斜坡加權)送進模型,回傳 (vocals, instrumental),各 (n, ch)。

    ``vocals_only``:不累積伴奏(回傳 None),省一首歌的記憶體。
    ``holder`` = ``[session, model_path]``:GPU 中途掛掉改用 CPU 時,從那一塊接著做。
    """
    session, model_path = holder
    in_name = session.get_inputs()[0].name
    total = len(audio)
    overlap = DEFAULT_OVERLAP if overlap is None else overlap
    fade = int(seg * min(max(overlap, 0.0), 0.5))     # 相鄰兩塊重疊的長度
    hop = seg - fade
    # 升降斜坡。相鄰兩塊的斜坡相加恆為 1,所以重疊區不會有音量起伏。
    ramp = np.linspace(0.0, 1.0, fade, endpoint=False, dtype=np.float32)
    window = np.concatenate([ramp, np.ones(hop - fade, dtype=np.float32), 1.0 - ramp])[:, None]

    padded = total + seg
    acc_v = np.zeros((padded, channels), dtype=np.float32)
    acc_i = None if vocals_only else np.zeros((padded, channels), dtype=np.float32)
    weight = np.zeros((padded, 1), dtype=np.float32)

    # 最後一塊對齊歌曲結尾,讓模型看到的是完整一段真實音訊。照固定間隔切到底的話,
    # 最後一塊大半是補零,結尾的分離明顯較差(實測最後 4 秒伴奏 SDR 少 0.2 dB),
    # 還多跑一次推論。比一個片段短的歌就是單一塊。
    starts = list(range(0, total - seg, hop)) + [total - seg] if total > seg else [0]
    last = len(starts) - 1
    for n, start in enumerate(starts):
        if cancel and cancel():
            raise OnnxSeparatorError("已取消分離。")

        # 頭尾不做淡入淡出。
        #
        # 中間的每個取樣都被兩塊蓋到,斜坡相加為 1,除回去剛好還原。但最前面
        # 的 hop 個取樣只有第一塊蓋到,權重就是那條從 0 開始的斜坡 —— 除以
        # 一個趨近 0 的數,float32 的誤差被放大。實測直通測試在開頭 100 個
        # 取樣的誤差達 0.132(接縫處反而是 0)。
        # 讓第一塊的前半段與最後一塊的後半段維持 1.0,那些位置的權重就不會
        # 趨近 0,誤差回到 1e-7 量級。
        w = window
        if n == 0 or n == last:
            w = window.copy()
            if n == 0:
                w[:fade] = 1.0
            if n == last:
                w[hop:] = 1.0
        chunk = np.zeros((seg, channels), dtype=np.float32)
        take = min(seg, total - start)
        chunk[:take] = audio[start:start + take]

        # ONNX 要 (batch, channel, sample)
        x = np.ascontiguousarray(chunk.T[None, ...], dtype=np.float32)
        try:
            voc, acc = session.run(None, {in_name: x})[:2]
        except Exception as exc:
            if not _is_gpu(session):
                raise OnnxSeparatorError(f"推論失敗:{exc}") from exc
            # GPU 中途出事(驅動重置、顯存被搶光…)
            _GPU_FAILED.add(os.path.abspath(model_path))
            if cpu_fallback_model and os.path.isfile(cpu_fallback_model):
                # GPU 專用模型不在 CPU 上硬跑:整首改用 CPU 模型重來(不把兩個模型的輸出拼在一起)
                raise _CpuFallback() from exc
            # 否則改用 CPU 從這一塊接著做
            session = holder[0] = _cpu_session(model_path)
            try:
                voc, acc = session.run(None, {in_name: x})[:2]
            except Exception as exc2:
                raise OnnxSeparatorError(f"推論失敗:{exc2}") from exc2

        v = np.ascontiguousarray(voc[0].T)      # (seg, ch)
        acc_v[start:start + seg] += v * w
        if acc_i is not None:
            acc_i[start:start + seg] += np.ascontiguousarray(acc[0].T) * w
        weight[start:start + seg] += w

        if progress:
            progress((n + 1) / len(starts))

    # 頭尾各只有一塊覆蓋,權重不是 1,要除回來
    np.maximum(weight, 1e-6, out=weight)
    acc_v /= weight                             # 就地除:長歌多一份就是幾百 MB
    if acc_i is None:
        return acc_v[:total], None
    acc_i /= weight
    return acc_v[:total], acc_i[:total]


def separate(path: str,
             model_path: str,
             samplerate: int = 48000,
             suppression: float = 0.0,
             progress: Callable[[str, float], None] | None = None,
             cancel: Callable[[], bool] | None = None,
             cpu_fallback_model: str | None = None,
             refine: bool | None = None,
             use_cache: bool = True) -> Stems:
    """用自訓的 ONNX 模型分離。回傳跟 Demucs 那條路相同的 Stems。

    ``cpu_fallback_model``:``model_path`` 是只適合 GPU 的模型時,萬一這次只能在 CPU 上跑
    (沒有 GPU、GPU 自檢沒過),改用這個 CPU 也跑得動的模型。

    ``refine``:精修(「人聲放大再推論」+ 區段去相關,見 ``refine_vocals``)。推論時間 ×2,
    所以 ``None`` = 只有真的跑在 GPU 上才開。
    """
    if not os.path.isfile(model_path):
        raise OnnxSeparatorError(f"找不到模型:{model_path}")

    # 分離過的歌直接讀回來:連模型都不用載入。設定或模型檔換了,鍵就不同。
    folder = None
    if use_cache and os.path.isfile(path):
        folder = stem_cache.folder_for(path, model_path, refine, suppression, samplerate,
                                       DEFAULT_OVERLAP)
        hit = stem_cache.load(folder)
        if hit is not None:
            if progress:
                progress("完成", 1.0)
            return Stems(vocals=hit[0], instrumental=hit[1], samplerate=samplerate, source=path)

    if progress:
        progress("載入模型", 0.02)
    try:
        session = _make_session(model_path)
        if cpu_fallback_model and not _is_gpu(session) and os.path.isfile(cpu_fallback_model):
            model_path = cpu_fallback_model
            session = _make_session(model_path)
    except Exception as exc:
        raise OnnxSeparatorError(f"無法載入模型:{exc}") from exc

    seg = _segment_length(session)
    channels = session.get_inputs()[0].shape[1]
    channels = channels if isinstance(channels, int) else 2
    if refine is None:
        refine = _is_gpu(session)
    started_on_gpu = _is_gpu(session)
    # 模型是用某個取樣率訓練的,而 export.py 預設 44100。先照模型的取樣率
    # 推論,最後再轉成引擎要的取樣率 —— 不能拿 48k 的資料餵給 44.1k 訓的模型。
    model_sr = _model_samplerate(session)
    # 之後只有 holder 拿著模型:清掉它,記憶體與顯存就立刻還給系統
    holder = [session, model_path]
    del session

    if progress:
        progress("解碼音訊", 0.05)
    audio = ffmpeg.decode_to_array(path, model_sr, channels, cancel=cancel)   # (n, ch)
    total = len(audio)
    if total == 0:
        raise OnnxSeparatorError("解碼後沒有音訊。")

    share = 0.85 / (2 if refine else 1)

    def stage(index: int, label: str):
        if not progress:
            return None
        return lambda f: progress(label, 0.05 + (index + f) * share)

    fall_back = False
    try:
        vocals, instrumental = _run_chunks(holder, audio, seg, channels, cancel,
                                           stage(0, "分離中"), cpu_fallback_model)
        if refine and started_on_gpu and not _is_gpu(holder[0]):
            refine = False                  # 第一輪做到一半 GPU 掉了:不在 CPU 上補做第二輪
        if refine:
            gain = _vocal_gain(holder[0])

            def second_pass(x: np.ndarray) -> np.ndarray:
                again = _run_chunks(holder, x, seg, channels, cancel,
                                    stage(1, "精修"), cpu_fallback_model,
                                    vocals_only=True)[0]
                again /= gain
                return again

            # 第一輪的伴奏用不到了;人聲交出去、這裡不留參照,精修才能沿用它的記憶體
            vocals /= gain
            first = [vocals]
            del vocals, instrumental
            instrumental, vocals = refine_vocals(
                audio, first.pop(), second_pass,
                final_gain=_meta_float(holder[0], "refine_gain", REFINE_GAIN),
                beta=_meta_float(holder[0], "decorrelate_beta", _DEC_BETA),
                cancel=cancel, samplerate=model_sr)
    except _CpuFallback:
        fall_back = True
    # 後面的抑制與重取樣用不到模型,先放掉。改用 CPU 重來也要等離開 except 才做:
    # 例外還活著的話會連帶抓住 GPU 模型,變成兩個模型同時佔記憶體。
    holder.clear()
    if fall_back:
        del audio
        return separate(path, cpu_fallback_model, samplerate, suppression, progress, cancel,
                        refine=False, use_cache=False)

    if suppression > 0:
        if progress:
            progress("抑制殘留人聲", 0.91)
        instrumental = suppress_vocal_leak(audio, vocals, suppression, cancel)
        vocals = (audio - instrumental).astype(np.float32)
    del audio

    if samplerate != model_sr:
        if progress:
            progress("重取樣", 0.95)
        vocals = _resample(vocals, model_sr, samplerate)
        instrumental = _resample(instrumental, model_sr, samplerate)

    if progress:
        progress("完成", 1.0)
    n = min(len(vocals), len(instrumental))
    # 有顯卡、這次卻掉到 CPU(多半沒做精修)的結果不留:下次顯卡正常時要重做
    if folder and (started_on_gpu or device_info()["device"] != "gpu"):
        stem_cache.save(folder, vocals[:n], instrumental[:n], samplerate)
    return Stems(vocals=vocals[:n], instrumental=instrumental[:n],
                 samplerate=samplerate, source=path)


def _model_samplerate(session) -> int:
    """ONNX metadata 裡的 samplerate;舊檔沒寫就當 44100(export.py 的預設)。"""
    try:
        meta = session.get_modelmeta().custom_metadata_map
        return int(meta.get("samplerate", 44100))
    except Exception:
        return 44100


DEFAULT_OVERLAP = 0.25
"""相鄰兩塊重疊的比例(上限 0.5)。越少越快。
24 段副歌實測 0.25 和 0.5 分數沒有差別(嚴格殘留 +0.02 dB),推論次數少約三成。"""


_POST_NFFT = 2048
_POST_HOP = 512
_POST_BLOCK_SECONDS = 30.0
_POST_FLOOR = 0.03
"""遮罩下限(約 −30 dB)。完全歸零的格子在 iSTFT 之後會變成「音樂噪聲」
那種零碎的叮叮聲,留一點底比挖成真空好聽。"""


def suppression_beta(strength: float) -> float:
    """強度 0–1 → Wiener 遮罩的 β。1 → 約 +18 dB 的偏向。"""
    strength = min(1.0, max(0.0, float(strength)))
    return 10.0 ** (1.8 * strength)


def _blockwise(total: int, channels: int, samplerate: int, fade: int,
               cancel: Callable[[], bool] | None,
               process: Callable[[int, int], np.ndarray]) -> np.ndarray:
    """30 秒一塊呼叫 ``process(start, stop)`` → (stop-start, ch),交叉淡接後拼成整首。

    一首五分鐘的歌一次做 STFT 要好幾百 MB 的複數陣列,而這幾種後處理都是局部運算,
    分塊不會改變結果(只有淡接區是兩塊的平均,兩者本來就幾乎相同)。
    """
    block = int(_POST_BLOCK_SECONDS * samplerate)
    out = np.zeros((total, channels), dtype=np.float32)
    weight = np.zeros((total, 1), dtype=np.float32)
    start = 0
    while start < total:
        if cancel and cancel():
            raise OnnxSeparatorError("已取消分離。")
        stop = min(total, start + block + fade)
        n = stop - start
        cleaned = process(start, stop)

        # 兩端淡接權重:相鄰兩塊在重疊區的權重相加恆為 1
        w = np.ones((n, 1), dtype=np.float32)
        if start > 0:
            ramp = min(fade, n)
            w[:ramp, 0] = np.linspace(0.0, 1.0, ramp, endpoint=False)
        if stop < total:
            ramp = min(fade, n)
            w[n - ramp:, 0] *= np.linspace(1.0, 0.0, ramp, endpoint=False)
        out[start:stop] += cleaned * w
        weight[start:stop] += w
        if stop >= total:
            break
        start = stop - fade

    np.maximum(weight, 1e-6, out=weight)
    out /= weight
    return out


def suppress_vocal_leak(mixture: np.ndarray, vocals: np.ndarray,
                        strength: float,
                        cancel: Callable[[], bool] | None = None,
                        samplerate: int = 44100) -> np.ndarray:
    """回傳清掉殘留人聲的伴奏,(n, ch) float32。"""
    from scipy.signal import stft, istft

    if strength <= 0:
        return (mixture - vocals).astype(np.float32)
    beta = suppression_beta(strength)
    total, channels = mixture.shape
    window = "hann"

    def process(start: int, stop: int) -> np.ndarray:
        mix_block, voc_block = mixture[start:stop], vocals[start:stop]
        n = stop - start
        cleaned = np.empty((n, channels), dtype=np.float32)
        for ch in range(channels):
            _, _, mix_spec = stft(mix_block[:, ch], nperseg=_POST_NFFT,
                                  noverlap=_POST_NFFT - _POST_HOP, window=window)
            _, _, voc_spec = stft(voc_block[:, ch], nperseg=_POST_NFFT,
                                  noverlap=_POST_NFFT - _POST_HOP, window=window)
            acc_power = np.abs(mix_spec - voc_spec) ** 2
            voc_power = np.abs(voc_spec) ** 2
            mask = acc_power / (acc_power + beta * voc_power + 1e-10)
            np.maximum(mask, _POST_FLOOR, out=mask)
            _, rebuilt = istft(mix_spec * mask, nperseg=_POST_NFFT,
                               noverlap=_POST_NFFT - _POST_HOP, window=window)
            take = min(n, len(rebuilt))
            cleaned[:take, ch] = rebuilt[:take]
            if take < n:
                cleaned[take:, ch] = 0.0
        return cleaned

    return _blockwise(total, channels, samplerate, _POST_NFFT * 4, cancel, process)


# 精修(推論階段的提分,見 research/TENSORFLOW.md「推論階段提分實驗」)
REFINE_BOOST = 1.0          # 第二輪輸入 = 混音 + REFINE_BOOST × 第一輪人聲
REFINE_GAIN = 1.0           # 最後伴奏 = 混音 − REFINE_GAIN × 人聲(嚴格殘留指標在選擇集與確認集都是 1.0 最好;
#                             出貨的不精修路線烤進模型的是 1.04)
_DEC_NFFT, _DEC_HOP = 4096, 1024
_DEC_FRAMES = 33            # 約 0.77 秒
_DEC_BETA = 0.5
_DEC_MAX_ALPHA = 0.5        # 每個格子最多扣掉人聲估計的一半,免得挖掉伴奏


def decorrelate_vocal_leak(accompaniment: np.ndarray, vocals: np.ndarray,
                           frames: int = _DEC_FRAMES, beta: float = _DEC_BETA,
                           cancel: Callable[[], bool] | None = None,
                           samplerate: int = 44100) -> np.ndarray:
    """自適應去相關:每個頻率、每 ``frames`` 格時間,找出伴奏估計裡跟人聲估計同相的部分,扣掉 ``beta`` 倍。

    真正的伴奏跟人聲不相關,所以伴奏估計裡剩下的相關成分多半是漏掉的人聲。
    ``vocals`` 是模型原始的人聲估計(沒乘增益)。回傳 (n, ch) float32。
    """
    from scipy.ndimage import uniform_filter1d
    from scipy.signal import istft, stft

    total, channels = accompaniment.shape
    kw = dict(nperseg=_DEC_NFFT, noverlap=_DEC_NFFT - _DEC_HOP, window="hann")

    def smooth(p: np.ndarray) -> np.ndarray:
        # 邊緣補零、除以完整視窗(跟 avg_pool1d(count_include_pad=True) 一樣)
        return uniform_filter1d(p, size=frames, axis=-1, mode="constant", cval=0.0)

    def process(start: int, stop: int) -> np.ndarray:
        n = stop - start
        if n < 2 * _DEC_NFFT:               # 不到幾個視窗長:沒什麼可估的(scipy 也會縮短視窗而出錯)
            return accompaniment[start:stop].astype(np.float32)
        _, _, A = stft(accompaniment[start:stop], axis=0, **kw)        # (f, ch, t)
        _, _, V = stft(vocals[start:stop], axis=0, **kw)
        cross = A * V.conj()
        power = smooth(np.abs(V) ** 2)
        num = smooth(cross.real) + 1j * smooth(cross.imag)
        alpha = num / (power + 1e-4 * power.mean() + 1e-12)
        alpha *= np.minimum(1.0, _DEC_MAX_ALPHA / (np.abs(alpha) + 1e-9))
        _, rebuilt = istft(A - beta * alpha * V, time_axis=-1, freq_axis=0, **kw)   # (ch, n)
        rebuilt = rebuilt.T
        out = np.zeros((n, channels), dtype=np.float32)
        take = min(n, len(rebuilt))
        out[:take] = rebuilt[:take]
        return out

    fade = _DEC_HOP * frames * 2
    return _blockwise(total, channels, samplerate, fade, cancel, process)


def refine_vocals(audio: np.ndarray, vocals_raw: np.ndarray,
                  second_pass: Callable[[np.ndarray], np.ndarray],
                  final_gain: float = REFINE_GAIN,
                  cancel: Callable[[], bool] | None = None,
                  samplerate: int = 44100,
                  beta: float = _DEC_BETA) -> tuple[np.ndarray, np.ndarray]:
    """人聲放大再推論 + 區段去相關。回傳 (伴奏, 人聲)。

    ``vocals_raw``:第一輪的人聲估計(不含增益),**會被改寫**(沿用它的記憶體)。``second_pass(x)``:對 x 再分離一次、回傳人聲估計(不含增益)。

    1. 把第一輪人聲加回混音(人聲 +6 dB),模型更容易認出前一輪漏掉的尾巴;輸出除以 1+boost。
    2. 伴奏 = 混音 − 增益 × 人聲;再把伴奏裡跟人聲同相的部分扣掉一半。
    確認集(65 首沒看過):自訓 d192 嚴格殘留指標 +1.13 dB、伴奏 SI-SDR +0.08;成本是推論時間 ×2。
    """
    boosted = vocals_raw
    boosted *= REFINE_BOOST
    boosted += audio
    vocals_new = second_pass(boosted) / (1.0 + REFINE_BOOST)
    del boosted, vocals_raw
    instrumental = final_gain * vocals_new
    np.subtract(audio, instrumental, out=instrumental)
    instrumental = decorrelate_vocal_leak(instrumental, vocals_new, beta=beta, cancel=cancel, samplerate=samplerate)
    del vocals_new
    return instrumental, (audio - instrumental).astype(np.float32)


def _resample(x: np.ndarray, src_sr: int, dst_sr: int) -> np.ndarray:
    """多相濾波重取樣。

    之前用線性內插,等於對 44.1k → 48k 的結果套了一個很差的低通:10 kHz 以上
    明顯變悶,而且鏡像頻率會折回來。人聲與伴奏是直接拿去播放的,聽得出來。
    """
    n_out = int(round(len(x) * dst_sr / src_sr))
    if n_out <= 0:
        return x[:0]
    from scipy.signal import resample_poly

    g = gcd(src_sr, dst_sr)
    out = resample_poly(x, dst_sr // g, src_sr // g, axis=0)
    return np.ascontiguousarray(out[:n_out], dtype=np.float32)
