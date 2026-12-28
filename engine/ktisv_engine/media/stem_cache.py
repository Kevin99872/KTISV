"""自訓模型的分離結果快取:同一首歌、同一組設定只分離一次。

放在 ``cache/stems/onnx-<鍵>/``,兩條 16-bit WAV(存之前降 6 dB,超過滿刻度的取樣才不會削掉)。
鍵含歌曲內容、模型檔、精修與抑制設定,任何一個換了都會重新分離。
超過上限就從最久沒唱的開始刪。寫入、讀取失敗都不影響分離本身。
"""
from __future__ import annotations

import os
import shutil
import wave

import numpy as np

from ..paths import cache_dir
from .separator import _file_key, _stems_intact

LIMIT_BYTES = 20 * 1024 ** 3          # 一首 3 分鐘約 70 MB,大約 280 首
_PREFIX = "onnx-"
_SCALE = 16383.0                      # 1.0 → 半刻度
_FRAMES_AT_ONCE = 1 << 18            # 逐段讀寫,整首歌不會多存在一份 float64
_NAMES = ("vocals.wav", "instrumental.wav")


def folder_for(path: str, model_path: str, refine: bool | None,
               suppression: float, samplerate: int, overlap: float) -> str:
    stat = os.stat(model_path)
    mode = {True: "on", False: "off", None: "auto"}[refine]
    tag = (f"{os.path.basename(model_path)}|{stat.st_size}|{int(stat.st_mtime)}|"
           f"r{mode}|s{suppression:.3f}|{samplerate}|o{overlap:.2f}")
    return os.path.join(cache_dir("stems"), _PREFIX + _file_key(path, tag))


def load(folder: str) -> tuple[np.ndarray, np.ndarray] | None:
    """回傳 (vocals, instrumental),各 (n, ch) float32;沒有或不完整回 None。"""
    paths = [os.path.join(folder, name) for name in _NAMES]
    try:
        if not all(os.path.isfile(p) for p in paths) or not _stems_intact(*paths):
            return None
        stems = []
        for path in paths:
            with wave.open(path, "rb") as f:
                channels = f.getnchannels()
                stem = np.empty((f.getnframes(), channels), np.float32)
                at = 0
                while raw := f.readframes(_FRAMES_AT_ONCE):
                    block = np.frombuffer(raw, "<i2").reshape(-1, channels) / _SCALE
                    stem[at:at + len(block)] = block
                    at += len(block)
            stems.append(stem[:at])
            os.utime(path)                      # 清快取時照「最近用過」排序
    except (OSError, ValueError, EOFError, wave.Error):
        return None
    return stems[0], stems[1]


def save(folder: str, vocals: np.ndarray, instrumental: np.ndarray, samplerate: int) -> None:
    partial = folder + ".partial"
    try:
        shutil.rmtree(partial, ignore_errors=True)
        os.makedirs(partial)
        for name, data in zip(_NAMES, (vocals, instrumental)):
            with wave.open(os.path.join(partial, name), "wb") as f:
                f.setnchannels(data.shape[1])
                f.setsampwidth(2)
                f.setframerate(samplerate)
                for start in range(0, len(data), _FRAMES_AT_ONCE):
                    block = np.rint(data[start:start + _FRAMES_AT_ONCE] * _SCALE)
                    f.writeframesraw(np.clip(block, -32768, 32767).astype("<i2").tobytes())
        shutil.rmtree(folder, ignore_errors=True)
        os.replace(partial, folder)             # 整批寫完才改名:半截的檔案不會被當成快取
        trim(os.path.dirname(folder), keep=folder)
    except OSError:
        pass
    finally:
        shutil.rmtree(partial, ignore_errors=True)


def trim(root: str, keep: str = "", limit: int = LIMIT_BYTES) -> None:
    """只動自己的資料夾(``onnx-``),Demucs 那邊的快取不碰。"""
    entries = []
    for name in os.listdir(root):
        folder = os.path.join(root, name)
        if not name.startswith(_PREFIX) or name.endswith(".partial"):
            continue
        try:
            stats = [os.stat(os.path.join(folder, n)) for n in _NAMES]
        except OSError:
            continue
        entries.append((max(s.st_mtime for s in stats), sum(s.st_size for s in stats), folder))
    total = sum(size for _, size, _ in entries)
    for _, size, folder in sorted(entries):
        if total <= limit:
            break
        if folder != keep:
            shutil.rmtree(folder, ignore_errors=True)
            total -= size
