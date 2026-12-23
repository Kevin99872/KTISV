"""子行程的統一管理 —— 引擎結束時不能留下還在吃 CPU 的子行程。

ffmpeg 解碼、外部 Demucs、GPU 自檢都是子行程。引擎收到 shutdown 時背景執行緒
是 daemon,直接被砍掉、``finally`` 不會執行,子行程就變成孤兒。所以:

* 所有子行程都登記在這裡,``kill_all()`` 一次收掉;
* Windows 另外每個子行程掛一個 job object(``KILL_ON_JOB_CLOSE``)。取消時連
  孫行程一起結束 —— 套件管理器裝的 ffmpeg、venv 的 python 常是跳板程式,
  只殺跳板的話真正在跑的那個還握著管線;引擎被強制結束(工作管理員、前端
  Kill)時也由系統代收。
"""

from __future__ import annotations

import atexit
import contextlib
import os
import subprocess
import threading
from typing import Callable

CREATE_NO_WINDOW = 0x08000000 if os.name == "nt" else 0

_live: set[subprocess.Popen] = set()
_lock = threading.Lock()


def _create_job():
    """建立「最後一個 handle 關掉就砍光成員」的 job object。失敗回傳 0。"""
    try:
        import ctypes
        from ctypes import wintypes

        class Basic(ctypes.Structure):
            _fields_ = [("PerProcessUserTimeLimit", ctypes.c_int64),
                        ("PerJobUserTimeLimit", ctypes.c_int64),
                        ("LimitFlags", wintypes.DWORD),
                        ("MinimumWorkingSetSize", ctypes.c_size_t),
                        ("MaximumWorkingSetSize", ctypes.c_size_t),
                        ("ActiveProcessLimit", wintypes.DWORD),
                        ("Affinity", ctypes.c_size_t),
                        ("PriorityClass", wintypes.DWORD),
                        ("SchedulingClass", wintypes.DWORD)]

        class Extended(ctypes.Structure):
            _fields_ = [("BasicLimitInformation", Basic),
                        ("IoInfo", ctypes.c_uint64 * 6),
                        ("ProcessMemoryLimit", ctypes.c_size_t),
                        ("JobMemoryLimit", ctypes.c_size_t),
                        ("PeakProcessMemoryUsed", ctypes.c_size_t),
                        ("PeakJobMemoryUsed", ctypes.c_size_t)]

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.CreateJobObjectW.restype = wintypes.HANDLE
        kernel32.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
        kernel32.SetInformationJobObject.argtypes = [
            wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
        job = kernel32.CreateJobObjectW(None, None)
        if not job:
            return 0
        info = Extended()
        info.BasicLimitInformation.LimitFlags = 0x2000      # KILL_ON_JOB_CLOSE
        if not kernel32.SetInformationJobObject(job, 9, ctypes.byref(info),
                                                ctypes.sizeof(info)):
            return 0
        return job
    except Exception:
        return 0


def _kernel32():
    import ctypes
    from ctypes import wintypes

    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
    kernel32.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    return kernel32


def _adopt(proc: subprocess.Popen) -> None:
    proc.ktisv_job = 0
    if os.name != "nt":
        return
    job = _create_job()
    if not job:
        return
    try:
        if _kernel32().AssignProcessToJobObject(job, int(proc._handle)):
            proc.ktisv_job = job
        else:
            _kernel32().CloseHandle(job)
    except Exception:
        pass            # 盡力而為:proc.kill() 仍然管得到


def _kill(proc: subprocess.Popen) -> None:
    try:
        with _lock:                 # 與 _release() 互斥:不能對關掉的 handle 下手
            if getattr(proc, "ktisv_job", 0):
                _kernel32().TerminateJobObject(proc.ktisv_job, 1)
        if proc.poll() is None:
            proc.kill()
    except OSError:
        pass


def _release(proc: subprocess.Popen) -> None:
    with _lock:
        _live.discard(proc)
        job, proc.ktisv_job = getattr(proc, "ktisv_job", 0), 0
        if job:
            _kernel32().CloseHandle(job)


def kill_all() -> None:
    """收掉所有還活著的子行程。引擎關閉時呼叫。"""
    with _lock:
        live = list(_live)
    for proc in live:
        _kill(proc)
    for proc in live:
        try:
            proc.wait(timeout=5)
        except (OSError, subprocess.SubprocessError):
            pass


atexit.register(kill_all)


@contextlib.contextmanager
def child(cmd: list[str], cancel: Callable[[], bool] | None = None, **kwargs):
    """``Popen`` 的包裝:離開區塊時子行程一定已經結束並回收。

    ``cancel`` 由另一條執行緒盯著 —— 呼叫端通常正卡在讀子行程的輸出,
    子行程沒印東西的時候自己是檢查不到取消的。
    """
    kwargs.setdefault("creationflags", CREATE_NO_WINDOW)
    kwargs.setdefault("stdin", subprocess.DEVNULL)
    proc = subprocess.Popen(cmd, **kwargs)
    _adopt(proc)
    with _lock:
        _live.add(proc)

    finished = threading.Event()
    if cancel is not None:
        def watch() -> None:
            while not finished.wait(0.1):
                if cancel():
                    _kill(proc)
                    return

        threading.Thread(target=watch, name="ktisv-proc-watch", daemon=True).start()
    try:
        yield proc
    finally:
        finished.set()
        _kill(proc)
        try:
            proc.wait(timeout=10)
        except (OSError, subprocess.SubprocessError):
            pass
        for stream in (proc.stdout, proc.stderr):
            if stream is not None:
                stream.close()
        _release(proc)
