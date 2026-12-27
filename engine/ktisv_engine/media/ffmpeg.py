"""ffmpeg 定位與音訊解碼。

不要求使用者自行安裝 ffmpeg:先找 PATH,再找 ``imageio-ffmpeg`` 內附的
靜態執行檔,最後才看環境變數指定的路徑。
"""

from __future__ import annotations

import functools
import glob
import os
import shutil
import subprocess
import sys
from typing import Callable

import numpy as np

from . import procs


class FfmpegNotFound(RuntimeError):
    pass


class DecodeCancelled(RuntimeError):
    pass


def _missing_message() -> str:
    """打包版的使用者沒有 pip 可用,給他做得到的步驟。"""
    system = ("winget install ffmpeg" if sys.platform == "win32"
              else "brew install ffmpeg" if sys.platform == "darwin"
              else "sudo apt install ffmpeg(或你的發行版對應指令)")
    if getattr(sys, "frozen", False):
        first = ("安裝的檔案可能不完整,或被防毒軟體隔離了:請重新安裝 KTISV。"
                 f"也可以自行安裝 ffmpeg({system})")
    else:
        first = f"請在 engine 目錄執行 `uv sync`,或安裝 ffmpeg({system})"
    return (f"找不到 ffmpeg,無法解碼任何音訊。{first},裝完重新啟動 KTISV。"
            "已經裝在別處的話,把環境變數 KTISV_FFMPEG 設成它的完整路徑。")


def _bundled_ffmpeg() -> str | None:
    """打包版:直接在 PyInstaller 解壓出來的目錄裡找 ffmpeg。

    不先問 imageio_ffmpeg 是有原因的 —— 它靠
    ``importlib.resources.files("imageio_ffmpeg.binaries")`` 定位執行檔,
    凍結之後那條路很容易斷(少收一個 __init__.py 就找不到),而且斷掉時
    它不會拋錯,而是安靜地退回「系統 ffmpeg」再失敗。exe 就在我們自己
    打包進去的位置,自己找比較可靠。
    """
    base = getattr(sys, "_MEIPASS", None)
    if not base:
        return None
    pattern = os.path.join(base, "imageio_ffmpeg", "binaries", "ffmpeg*")
    for candidate in sorted(glob.glob(pattern)):
        if os.path.isfile(candidate) and not candidate.lower().endswith(".md"):
            return candidate
    return None


@functools.lru_cache(maxsize=1)
def ffmpeg_path() -> str:
    explicit = os.environ.get("KTISV_FFMPEG")
    if explicit and os.path.isfile(explicit):
        return explicit

    found = shutil.which("ffmpeg")
    if found:
        return found

    bundled = _bundled_ffmpeg()
    if bundled:
        return bundled

    try:
        import imageio_ffmpeg

        return imageio_ffmpeg.get_ffmpeg_exe()
    except Exception:
        pass

    raise FfmpegNotFound(_missing_message())


def have_ffmpeg() -> bool:
    try:
        ffmpeg_path()
        return True
    except FfmpegNotFound:
        return False


def probe_video(path: str) -> dict | None:
    """本機檔案有沒有畫面。回傳寬、高、fps;只有封面圖的音樂檔算沒有。"""
    import re

    with procs.child([ffmpeg_path(), "-hide_banner", "-i", path], None,
                     stdout=subprocess.DEVNULL, stderr=subprocess.PIPE) as proc:
        _, errors = proc.communicate()
    for line in errors.decode("utf-8", "replace").splitlines():
        if "Video:" not in line or "attached pic" in line:
            continue
        size = re.search(r"[ ,](\d{2,5})x(\d{2,5})[ ,]", line)
        if size:
            rate = re.search(r"([\d.]+) fps", line)
            return {"width": int(size.group(1)), "height": int(size.group(2)),
                    "fps": float(rate.group(1)) if rate else 0.0}
    return None


def decode_to_array(path: str, samplerate: int = 48000,
                    channels: int = 2,
                    cancel: Callable[[], bool] | None = None) -> np.ndarray:
    """把任意音訊/影片檔解碼成 (frames, channels) 的 float32 陣列。

    ``cancel`` 回傳 True 時立刻結束 ffmpeg 並丟 ``DecodeCancelled``。
    """
    cmd = [
        ffmpeg_path(),
        "-hide_banner", "-loglevel", "error",
        "-i", path,
        "-vn",
        "-f", "f32le",
        "-acodec", "pcm_f32le",
        "-ac", str(channels),
        "-ar", str(samplerate),
        "-",
    ]
    with procs.child(cmd, cancel, stdout=subprocess.PIPE,
                     stderr=subprocess.PIPE) as proc:
        # communicate 要在同一條呼叫裡把兩個管線讀完;取消由 child() 的
        # 看守執行緒直接結束 ffmpeg,這裡就會返回
        out, errors = proc.communicate()
        code = proc.returncode
    if cancel and cancel():
        raise DecodeCancelled("已取消解碼。")
    if code != 0:
        err = errors.decode("utf-8", "replace").strip()
        raise RuntimeError(
            "ffmpeg 解碼失敗,檔案可能損毀、不完整或不是音訊/影片檔。"
            f"詳細訊息: {err or code}")

    audio = np.frombuffer(out, dtype="<f4")
    if audio.size == 0:
        raise RuntimeError("解碼結果是空的音訊。")
    usable = (audio.size // channels) * channels
    return np.ascontiguousarray(audio[:usable].reshape(-1, channels), dtype=np.float32)


def encode_wav(path: str, audio: np.ndarray, samplerate: int) -> None:
    """把 float32 陣列寫成 16-bit WAV(給 Demucs 當輸入用)。"""
    import wave

    clipped = np.clip(audio, -1.0, 1.0)
    pcm = (clipped * 32767.0).astype("<i2")
    # 先寫到暫存檔再改名:分離結果會當快取用,寫到一半被關掉的話,
    # 留下的半截檔案之後每次都會被當成「已經分離好了」
    partial = path + ".part"
    try:
        with wave.open(partial, "wb") as wf:
            wf.setnchannels(audio.shape[1])
            wf.setsampwidth(2)
            wf.setframerate(samplerate)
            wf.writeframes(pcm.tobytes())
        os.replace(partial, path)
    finally:
        if os.path.exists(partial):
            os.remove(partial)
