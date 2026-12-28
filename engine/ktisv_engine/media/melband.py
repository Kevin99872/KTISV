"""離線人聲分離:Mel-Band RoFormer。

在 KTISV 研究端的精確答案評估上,它比 htdemucs 高 7.75 ± 0.14 分(伴奏 SI-SDR +4.3 dB、
人聲殘留 SIR +7 dB;見 research/TENSORFLOW.md 六之四)。代價是不能即時:整首先跑完再播,
和 Demucs 模式一樣。

走 Demucs 模式的同一條路:``separator.separate(model="melband_roformer")`` 轉到這裡,
結果同樣寫進 stems 快取,第二次載入同一首歌不會重跑。

需要
----
* torch、einops(Demucs 環境本來就有)、beartype、rotary-embedding-torch
* 權重 ``MelBandRoformer.ckpt``(913 MB,MIT,huggingface.co/KimberleyJSN/melbandroformer)。
  依序找:環境變數 ``KTISV_MELBAND_CKPT``、``<模型資料夾>/MelBandRoformer.ckpt``。
"""

from __future__ import annotations

import os
from typing import Callable

import numpy as np

from ..paths import cache_dir
from . import ffmpeg
from .onnx_separator import bundled_models_dir, models_dir
from .separator import Stems, _file_key

MODEL_NAME = "melband_roformer"
CHECKPOINT_NAME = "MelBandRoformer.ckpt"
MODEL_SR = 44100
CHUNK = 352800                       # 8 秒,與該模型官方設定相同
MODEL_CONFIG = dict(
    dim=384, depth=6, stereo=True, num_stems=1, time_transformer_depth=1,
    freq_transformer_depth=1, num_bands=60, dim_head=64, heads=8, attn_dropout=0.0,
    ff_dropout=0.0, flash_attn=True, dim_freqs_in=1025, sample_rate=MODEL_SR,
    stft_n_fft=2048, stft_hop_length=441, stft_win_length=2048, stft_normalized=False,
    mask_estimator_depth=2, multi_stft_resolution_loss_weight=1.0,
    multi_stft_resolutions_window_sizes=(4096, 2048, 1024, 512, 256),
    multi_stft_hop_size=147, multi_stft_normalized=False,
)

_model = None
_model_device = None
_core = None                         # (session, freq_indices, num_bands_per_freq) —— ONNX 路徑

CORE_NAME = "melband_core.onnx"      # research/ktisv_research/melband_onnx.py 匯出的神經網路主體
STFT = dict(n_fft=2048, hop_length=441, win_length=2048, normalized=False, center=True)


def core_path() -> str | None:
    """ONNX 主體(與同名 .npz 常數)。有的話推論走 ONNX Runtime(可用 GPU),沒有就用 torch。"""
    explicit = os.environ.get("KTISV_MELBAND_CORE")
    for path in [explicit, os.path.join(models_dir(), CORE_NAME),
                 os.path.join(bundled_models_dir(), CORE_NAME)]:
        if path and os.path.isfile(path) and os.path.isfile(os.path.splitext(path)[0] + ".npz"):
            return path
    return None


def _backend(device: str = "auto") -> tuple[str, str]:
    """選推論後端,回傳 (後端, torch 裝置)。彈性適配:有 GPU 用 GPU,沒有就 CPU。

    1. torch 有 CUDA(使用者自己裝了 GPU 版 torch)且有權重 → torch 在 GPU 上跑(最快,fp16)
    2. ``KTISV_MELBAND_DML=1`` 且有 ONNX 主體 → ONNX Runtime 試 DirectML(有自檢,失敗退回 CPU)。
       預設不試:8 GB 顯卡上時間軸注意力(每層約 1.2 GB 的注意力矩陣)會讓 GPU 逾時
    3. 沒有 GPU → torch CPU(比 ONNX 主體快);缺 torch 那幾個套件時才用 ONNX 主體跑 CPU
    ``KTISV_MELBAND_BACKEND=torch|onnx`` 可強制指定。
    """
    forced = os.environ.get("KTISV_MELBAND_BACKEND", "auto").lower()
    want_gpu = device in ("", "auto") or device.startswith("cuda")
    import importlib.util
    torch_ok = all(importlib.util.find_spec(m) is not None
                   for m in ("torch", "einops", "beartype", "rotary_embedding_torch"))
    torch_ok = torch_ok and checkpoint_path() is not None
    core_ok = core_path() is not None
    if forced != "onnx" and want_gpu and torch_ok:
        try:
            import torch
            if torch.cuda.is_available():
                return "torch", "cuda"
        except ImportError:
            pass
    if forced != "torch" and core_ok and (forced == "onnx" or os.environ.get("KTISV_MELBAND_DML") == "1"):
        return "onnx", "cpu"
    # 沒有 GPU:CPU 上 torch 比 ONNX 主體快(8 秒片段 54 s vs 86 s,含載入),有就用 torch
    if torch_ok and forced != "onnx":
        return "torch", "cpu"
    if core_ok and forced != "torch":
        return "onnx", "cpu"
    return "torch", "cpu"


def _load_core():
    global _core
    if _core is None:
        import torch
        from .onnx_separator import _make_session
        path = core_path()
        consts = np.load(os.path.splitext(path)[0] + ".npz")
        allow_gpu = os.environ.get("KTISV_MELBAND_DML", "") == "1"
        _core = (_make_session(path, allow_gpu=allow_gpu), torch.from_numpy(consts["freq_indices"]).long(),
                 torch.from_numpy(consts["num_bands_per_freq"]).float())
    return _core


def _onnx_chunks(chunks):
    """(B, 2, CHUNK) torch CPU → 人聲 (B, 2, CHUNK)。前 / 後處理照抄 MelBandRoformer.forward。"""
    import torch

    session, freq_idx, bands_per_freq = _load_core()
    b = chunks.shape[0]
    window = torch.hann_window(STFT["win_length"])
    spec = torch.view_as_real(torch.stft(chunks.reshape(b * 2, -1), **STFT, window=window,
                                         return_complex=True))           # (b·s, f, t, c)
    f, t = spec.shape[1], spec.shape[2]
    spec = spec.reshape(b, 2, f, t, 2).permute(0, 2, 1, 3, 4).reshape(b, f * 2, t, 2)  # b (f s) t c
    feats = spec[:, freq_idx].permute(0, 2, 1, 3).reshape(b, t, -1)                    # b t (f c)
    name = session.get_inputs()[0].name
    masks = np.concatenate([session.run(None, {name: feats[i:i + 1].numpy()})[0] for i in range(b)])
    masks = torch.from_numpy(masks).float()                                            # b n t (f c)
    n = masks.shape[1]
    masks = torch.view_as_complex(masks.reshape(b, n, t, -1, 2).permute(0, 1, 3, 2, 4).contiguous())
    spec_c = torch.view_as_complex(spec.contiguous()).unsqueeze(1)                     # b 1 (f s) t
    idx = freq_idx.view(1, 1, -1, 1).expand(b, n, -1, t)
    summed = torch.zeros(b, n, f * 2, t, dtype=spec_c.dtype).scatter_add_(2, idx, masks)
    out = spec_c * (summed / bands_per_freq.repeat_interleave(2).clamp(min=1e-8).view(1, 1, -1, 1))
    out = out.reshape(b, n, f, 2, t).permute(0, 1, 3, 2, 4).reshape(b * n * 2, f, t)  # (b n s) f t
    out[:, 0] = 0                                                                      # zero_dc
    wave = torch.istft(out, **STFT, window=window, return_complex=False)
    return wave.reshape(b, n, 2, -1)[:, 0, :, :chunks.shape[-1]]


class MelBandError(RuntimeError):
    pass


def checkpoint_path() -> str | None:
    explicit = os.environ.get("KTISV_MELBAND_CKPT")
    if explicit and os.path.isfile(explicit):
        return explicit
    for folder in (models_dir(), bundled_models_dir()):
        candidate = os.path.join(folder, CHECKPOINT_NAME)
        if os.path.isfile(candidate):
            return candidate
    return None


def available() -> tuple[bool, str]:
    """能不能跑。回傳 (可用, 不可用的原因)。不真的載入模型。"""
    import importlib.util
    if core_path() is not None:
        # ONNX 路徑:前 / 後處理只要 torch,主體只要 onnxruntime
        for mod in ("torch", "onnxruntime"):
            if importlib.util.find_spec(mod) is None:
                return False, f"缺少 Python 套件 {mod}"
        return True, ""
    for mod in ("torch", "einops", "beartype", "rotary_embedding_torch"):
        if importlib.util.find_spec(mod) is None:
            return False, f"缺少 Python 套件 {mod}"
    if checkpoint_path() is None:
        return False, (f"找不到權重 {CHECKPOINT_NAME}。請從 huggingface.co/KimberleyJSN/melbandroformer "
                       f"下載(約 913 MB),放進 {models_dir()}(或用 KTISV_MELBAND_CKPT 指定路徑);"
                       "不想下載的話,可改選 Demucs、自訓模型或即時分離")
    return True, ""


def _load(device: str):
    global _model, _model_device
    import torch

    if device in ("", "auto"):
        device = "cuda" if torch.cuda.is_available() else "cpu"
    if _model is not None and _model_device == device:
        return _model, device
    from .melband_roformer.mel_band_roformer import MelBandRoformer

    path = checkpoint_path()
    if path is None:
        raise MelBandError(available()[1])
    model = MelBandRoformer(**MODEL_CONFIG)
    state = torch.load(path, map_location="cpu", weights_only=True)
    if isinstance(state, dict) and "state_dict" in state:
        state = state["state_dict"]
    missing, unexpected = model.load_state_dict(state, strict=False)
    if missing or unexpected:
        raise MelBandError(f"權重與模型不符(缺 {len(missing)}、多 {len(unexpected)} 個參數)")
    _model, _model_device = model.to(device).eval(), device
    return _model, device


def _unload() -> None:
    """放掉模型。權重有 900 MB 左右,留著等下一首會一直佔住記憶體或顯存;
    分離一首要幾分鐘,重新載入只要幾秒。"""
    global _model, _model_device, _core
    _model = _model_device = _core = None
    import torch
    if torch.cuda.is_available():
        torch.cuda.empty_cache()


def _vocals(mixture: np.ndarray, device: str, overlap: float, batch: int,
            progress: Callable[[str, float], None] | None,
            cancel: Callable[[], bool] | None) -> np.ndarray:
    """(n, 2) float32 @ 44.1 kHz → 人聲 (n, 2)。Hann 窗加權的重疊相加。"""
    import torch

    backend, device = _backend(device)
    use_onnx = backend == "onnx"          # ONNX:前 / 後處理在 CPU;主體由 ONNX Runtime 決定跑 GPU 或 CPU
    if not use_onnx:
        model, device = _load(device)
    n = len(mixture)
    hop = max(1, int(CHUNK * (1.0 - min(max(overlap, 0.0), 0.9))))
    window = torch.hann_window(CHUNK, periodic=False, device=device)
    starts = list(range(-(CHUNK - hop), n, hop))
    x = torch.from_numpy(np.ascontiguousarray(mixture.T)).to(device)
    out = torch.zeros_like(x)
    weight = torch.zeros(n, device=device)
    use_amp = device.startswith("cuda")
    with torch.inference_mode():
        for i in range(0, len(starts), batch):
            if cancel and cancel():
                raise MelBandError("已取消")
            group = starts[i:i + batch]
            chunks = torch.zeros(len(group), 2, CHUNK, device=device)
            for j, s in enumerate(group):
                a, b = max(0, s), min(n, s + CHUNK)
                chunks[j, :, a - s:b - s] = x[:, a:b]
            if use_onnx:
                est = _onnx_chunks(chunks)
            else:
                with torch.autocast("cuda", dtype=torch.float16, enabled=use_amp):
                    est = model(chunks)
            est = est.float()
            if est.dim() == 4:                                  # (B, stems, 2, T)
                est = est[:, 0]
            for j, s in enumerate(group):
                a, b = max(0, s), min(n, s + CHUNK)
                lo = a - s
                out[:, a:b] += est[j, :, lo:lo + b - a] * window[lo:lo + b - a]
                weight[a:b] += window[lo:lo + b - a]
            if progress:
                progress("Mel-Band RoFormer 分離中", min(0.9, (i + len(group)) / len(starts) * 0.9))
    return (out / weight.clamp_min(1e-6)).T.cpu().numpy()


def separate(path: str,
             samplerate: int = 48000,
             device: str = "auto",
             overlap: float = 0.5,
             progress: Callable[[str, float], None] | None = None,
             cancel: Callable[[], bool] | None = None) -> Stems:
    """把音訊檔分成人聲與伴奏。結果寫進 stems 快取,同一首歌、同樣參數只跑一次。"""
    key = _file_key(path, f"{MODEL_NAME}|o{overlap:.2f}")
    folder = cache_dir("stems", key)
    vocals_path = os.path.join(folder, "vocals.wav")
    inst_path = os.path.join(folder, "instrumental.wav")

    if not (os.path.isfile(vocals_path) and os.path.isfile(inst_path)):
        if progress:
            progress("解碼音訊", 0.02)
        mixture = ffmpeg.decode_to_array(path, MODEL_SR, 2, cancel=cancel)
        ok, why = available()
        if not ok:
            raise MelBandError(why)
        batch = 4 if _backend(device)[1] == "cuda" else 1
        try:
            vocals = _vocals(mixture, device, overlap, batch, progress, cancel)
        finally:
            _unload()
        instrumental = np.subtract(mixture, vocals, out=mixture)
        ffmpeg.encode_wav(vocals_path, vocals, MODEL_SR)
        ffmpeg.encode_wav(inst_path, instrumental, MODEL_SR)
        del mixture, vocals, instrumental

    if progress:
        progress("載入分離結果", 0.95)
    vocals = ffmpeg.decode_to_array(vocals_path, samplerate, 2, cancel=cancel)
    instrumental = ffmpeg.decode_to_array(inst_path, samplerate, 2, cancel=cancel)
    n = min(len(vocals), len(instrumental))
    if progress:
        progress("完成", 1.0)
    return Stems(vocals=vocals[:n], instrumental=instrumental[:n], samplerate=samplerate, source=path)
