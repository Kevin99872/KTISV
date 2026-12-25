"""讓自己開的音訊執行緒跟音效卡回呼一樣優先。

PortAudio 的回呼執行緒由 WASAPI 掛上 MMCSS(Windows 的多媒體排程),系統再忙也會
準時被叫起來。自己用 ``threading`` 開的執行緒沒有這個待遇,別的程式吃滿 CPU 時會
晚幾十毫秒才醒,聲音就斷了。
"""

from __future__ import annotations

import contextlib
import sys


@contextlib.contextmanager
def audio_priority():
    """在 with 區段內把目前的執行緒掛上 MMCSS「Pro Audio」。做不到就照舊跑。"""
    handle = avrt = None
    if sys.platform == "win32":
        try:
            import ctypes

            avrt = ctypes.WinDLL("avrt")
            avrt.AvSetMmThreadCharacteristicsW.argtypes = [
                ctypes.c_wchar_p, ctypes.POINTER(ctypes.c_ulong)]
            avrt.AvSetMmThreadCharacteristicsW.restype = ctypes.c_void_p
            avrt.AvRevertMmThreadCharacteristics.argtypes = [ctypes.c_void_p]
            handle = avrt.AvSetMmThreadCharacteristicsW(
                "Pro Audio", ctypes.byref(ctypes.c_ulong()))
        except (OSError, AttributeError):
            handle = None
    try:
        yield bool(handle)
    finally:
        if handle:
            avrt.AvRevertMmThreadCharacteristics(handle)
