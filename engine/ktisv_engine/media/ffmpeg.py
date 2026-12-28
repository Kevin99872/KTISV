"""ffmpeg 定位與音訊解碼。

不要求使用者自行安裝 ffmpeg:先找 PATH,再找 ``imageio-ffmpeg`` 內附的
靜態執行檔,最後才看環境變數指定的路徑。
"""

from __future__ import annotations

import functools
import glob
import os
import shutil
import re
import subprocess
import sys
import tempfile
from typing import Callable

import numpy as np

from . import procs


class FfmpegNotFound(RuntimeError):
    pass


class DecodeCancelled(RuntimeError):
    pass


class AudioTooLong(RuntimeError):
    pass


# 整首歌都放在記憶體裡(48 kHz 立體聲每小時約 1.3 GB),沒有上限的話
# 一支十小時的影片就會把記憶體吃光。
MAX_SECONDS = 3 * 3600
_READ_BYTES = 4 * 1024 * 1024
_FRAMES_AT_ONCE = 1 << 18           # 逐段轉檔時一次處理的長度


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


def _describe(path: str) -> str:
    """ffmpeg 對這個檔案的描述文字。只讀檔頭,不解碼。"""
    with procs.child([ffmpeg_path(), "-hide_banner", "-i", path], None,
                     stdout=subprocess.DEVNULL, stderr=subprocess.PIPE) as proc:
        _, errors = proc.communicate()
    return errors.decode("utf-8", "replace")


def probe_duration(path: str) -> float:
    """檔頭寫的長度(秒);沒寫或讀不到就是 0。"""
    found = re.search(r"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)", _describe(path))
    if not found:
        return 0.0
    hours, minutes, seconds = found.groups()
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds)


def probe_video(path: str) -> dict | None:
    """本機檔案有沒有畫面。回傳寬、高、fps;只有封面圖的音樂檔算沒有。"""
    for line in _describe(path).splitlines():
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
    超過 ``MAX_SECONDS`` 就停下來丟 ``AudioTooLong``。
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
    limit = MAX_SECONDS * samplerate * channels * 4
    blocks: list[bytes] = []
    size = 0
    # 錯誤訊息寫到暫存檔:兩個都用管線的話要同時讀,只讀一邊會互相卡死
    with tempfile.TemporaryFile() as log:
        with procs.child(cmd, cancel, stdout=subprocess.PIPE, stderr=log) as proc:
            # 取消由 child() 的看守執行緒直接結束 ffmpeg,這裡就會讀到結尾
            while block := proc.stdout.read(_READ_BYTES):
                size += len(block)
                if size > limit:
                    raise AudioTooLong("這個檔案超過 3 小時,整首放進記憶體會不夠用。"
                                       "請改用較短的版本,或先剪成幾段。")
                blocks.append(block)
            code = proc.wait()
        log.seek(0)
        errors = log.read()
    if cancel and cancel():
        raise DecodeCancelled("已取消解碼。")
    if code != 0:
        err = errors.decode("utf-8", "replace").strip()
        raise RuntimeError(
            "ffmpeg 解碼失敗,檔案可能損毀、不完整或不是音訊/影片檔。"
            f"詳細訊息: {err or code}")

    frames = size // (4 * channels)
    if frames == 0:
        raise RuntimeError("解碼結果是空的音訊。")
    # 搬一塊、放掉一塊:整首歌不會同時存在兩份
    audio = np.empty((frames, channels), dtype="<f4")
    target = memoryview(audio).cast("B")
    blocks.reverse()
    at = 0
    while blocks:
        block = blocks.pop()[:len(target) - at]
        target[at:at + len(block)] = block
        at += len(block)
    return audio


def encode_wav(path: str, audio: np.ndarray, samplerate: int) -> None:
    """把 float32 陣列寫成 16-bit WAV(給 Demucs 當輸入用)。"""
    import wave

    # 先寫到暫存檔再改名:分離結果會當快取用,寫到一半被關掉的話,
    # 留下的半截檔案之後每次都會被當成「已經分離好了」
    partial = path + ".part"
    try:
        with wave.open(partial, "wb") as wf:
            wf.setnchannels(audio.shape[1])
            wf.setsampwidth(2)
            wf.setframerate(samplerate)
            for start in range(0, len(audio), _FRAMES_AT_ONCE):
                block = np.clip(audio[start:start + _FRAMES_AT_ONCE], -1.0, 1.0)
                wf.writeframesraw((block * 32767.0).astype("<i2").tobytes())
        os.replace(partial, path)
    finally:
        if os.path.exists(partial):
            os.remove(partial)
