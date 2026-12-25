"""即時處理用的二階濾波器(second-order sections):執行與設計。

為什麼不直接用 ``scipy.signal``
-----------------------------
* **啟動**:``import scipy.signal`` 會連帶載入統計、最佳化、內插等整套子套件,在筆電
  上要將近三秒 —— 比引擎其餘部分加起來還久,而即時處理只用得到其中一個濾波核心。
* **每次呼叫**:``sosfilt`` 每次都要重新檢查參數、推斷型別、搬動軸向。對離線處理無所謂,
  但音訊回呼每秒呼叫上千次、每次只有一兩百個取樣,外殼的成本是濾波本身的好幾倍。

所以這裡直接載入 scipy 的同一個編譯核心(輸出逐位元相同),設計公式則是標準的
雙線性轉換閉式解。載不到核心時退回 ``scipy.signal.sosfilt``,只是慢一點。
"""

from __future__ import annotations

import importlib.machinery
import importlib.util
import math
import os

import numpy as np


def _load_core():
    """不經過 ``scipy.signal`` 的 ``__init__``,直接載入它的濾波核心。"""
    spec = importlib.util.find_spec("scipy")
    for root in spec.submodule_search_locations or ():
        for suffix in importlib.machinery.EXTENSION_SUFFIXES:
            path = os.path.join(root, "signal", "_sosfilt" + suffix)
            if not os.path.isfile(path):
                continue
            loader = importlib.machinery.ExtensionFileLoader("scipy.signal._sosfilt", path)
            module = importlib.util.module_from_spec(
                importlib.util.spec_from_loader(loader.name, loader))
            loader.exec_module(module)
            return module._sosfilt
    return None


try:
    _core = _load_core()
except Exception:                        # scipy 內部搬家了:退回公開介面
    _core = None


def sosfilt(sos: np.ndarray, block: np.ndarray, zi: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """沿第 0 軸濾波。

    ``block`` 是 (frames,) 或 (frames, channels),``zi`` 對應為 (sections, 2) 或
    (sections, 2, channels)。回傳 (float64 輸出, 新狀態),不改動傳入的陣列。
    """
    if _core is None:
        from scipy.signal import sosfilt as scipy_sosfilt
        return scipy_sosfilt(sos, block, axis=0, zi=zi)
    sos = np.ascontiguousarray(sos, dtype=np.float64)
    mono = block.ndim == 1
    # 編譯核心不檢查形狀,對不上會寫到陣列外面;這道檢查不能省
    expected = (len(sos), 2) if mono else (len(sos), 2, block.shape[1])
    if zi.shape != expected or sos.shape[1:] != (6,):
        raise ValueError(f"濾波器狀態形狀不符:{zi.shape},應為 {expected}")
    if mono:
        x = np.array(block[np.newaxis, :], dtype=np.float64, order="C")
        state = np.array(zi[np.newaxis], dtype=np.float64, order="C")
        _core(sos, x, state)
        return x[0], state[0]
    x = np.array(block.T, dtype=np.float64, order="C")
    state = np.array(zi.transpose(2, 0, 1), dtype=np.float64, order="C")
    _core(sos, x, state)
    return x.T, state.transpose(1, 2, 0)


def butter2(freq: float, samplerate: float, kind: str) -> np.ndarray:
    """二階 Butterworth,``kind`` 是 "low" 或 "high"。回傳 (1, 6)。"""
    if not 0.0 < freq < samplerate / 2.0:
        raise ValueError(f"截止頻率超出範圍:{freq}")
    k = math.tan(math.pi * freq / samplerate)
    norm = 1.0 / (1.0 + math.sqrt(2.0) * k + k * k)
    a1, a2 = 2.0 * (k * k - 1.0) * norm, (1.0 - math.sqrt(2.0) * k + k * k) * norm
    b = (k * k * norm, 2.0 * k * k * norm, k * k * norm) if kind == "low" \
        else (norm, -2.0 * norm, norm)
    return np.array([[*b, 1.0, a1, a2]], dtype=np.float64)


def notch(freq: float, q: float, samplerate: float) -> np.ndarray:
    """二階陷波(−3 dB 頻寬 = freq / q)。回傳 (1, 6)。"""
    w0 = 2.0 * math.pi * freq / samplerate
    gain = 1.0 / (1.0 + math.tan(w0 / q / 2.0))
    middle = -2.0 * math.cos(w0) * gain
    return np.array([[gain, middle, gain, 1.0, middle, 2.0 * gain - 1.0]], dtype=np.float64)


def frequency_response(sos: np.ndarray, w: np.ndarray) -> np.ndarray:
    """在角頻率 ``w``(弧度/取樣)上的複數響應。"""
    z = np.exp(-1j * np.asarray(w, dtype=np.float64))
    h = np.ones_like(z)
    for b0, b1, b2, a0, a1, a2 in sos:
        h *= (b0 + z * (b1 + z * b2)) / (a0 + z * (a1 + z * a2))
    return h
