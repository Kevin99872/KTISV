"""Windows:KTISV 自己的虛擬麥克風(模擬一支 USB 麥克風)。

為什麼是 USB
------------
Windows 上「其他程式能選的麥克風」一定要有核心驅動,而開著 Secure Boot 的電腦
只載入 Microsoft 簽過的核心驅動。自己寫一支音訊驅動,沒有 EV 憑證與硬體開發者
帳號就簽不了,裝得上去也載不起來。

這裡繞開那個限制,兩段核心程式碼都用現成、簽好的:

* ``usbip-win2``(BSD-2-Clause,Microsoft 簽章)—— 虛擬 USB 主控器,把「經由
  TCP 說 USB/IP 協定的裝置」接成一支真的 USB 裝置。
* Windows 內建的 USB 音效驅動 —— 看到標準的 USB Audio Class 1.0 麥克風就會載入。

KTISV 只要在**使用者層**扮演那支 USB 麥克風:這個模組開一個只聽 127.0.0.1 的
USB/IP 伺服器,回答描述元,並按時間把混音好的聲音一包一包交出去。

時脈
----
麥克風的取樣時脈由裝置決定(非同步端點),所以不需要重取樣:引擎以耳機的時脈
產生聲音,這裡微調每毫秒交出 47~49 個取樣,讓緩衝存量維持在目標附近。
每個取樣都原封不動地送出去,只是「一毫秒幾個」在變。
"""

from __future__ import annotations

import atexit
import collections
import os
import socket
import struct
import subprocess
import sys
import threading
import time

import numpy as np

from .realtime import audio_priority

# 合成的裝置編號:這個「輸出」不經過 PortAudio。要避開 pulse.PULSE_BASE 起跳的範圍。
DEVICE_INDEX = 20_000
DEVICE_NAME = "KTISV Virtual Mic"
HOSTAPI = "KTISV"

SAMPLERATE = 48_000
CHANNELS = 2
FRAME_BYTES = 2 * CHANNELS
FRAMES_PER_MS = SAMPLERATE // 1000
MAX_PACKET = (FRAMES_PER_MS + 2) * FRAME_BYTES

# 固定的埠與匯流排編號:引擎異常結束時驅動會朝同一個位置重連,下次啟動就接得回來
DEFAULT_PORT = 13240
BUSID = "1-1"
# 固定序號,Windows 才會每次都認成同一支麥克風(Discord 的選擇不會跑掉)
SERIAL = "KTISV0001"
# Linux USB gadget「Audio Gadget」的編號。驅動是依類別載入的,與編號無關。
VENDOR_ID, PRODUCT_ID = 0x1D6B, 0x0101
RELEASE = 0x0101                 # 描述元有改就加一,Windows 才不會沿用舊的紀錄
LINE_CONNECTOR = 0x0603

_USBIP_VERSION = 0x0111
_OP_REQ_DEVLIST, _OP_REP_DEVLIST = 0x8005, 0x0005
_OP_REQ_IMPORT, _OP_REP_IMPORT = 0x8003, 0x0003
_CMD_SUBMIT, _CMD_UNLINK, _RET_SUBMIT, _RET_UNLINK = 1, 2, 3, 4
_ST_OK, _ST_NA, _ST_DEV_BUSY = 0, 1, 2
_SPEED_FULL = 2
_EPIPE, _ECONNRESET = -32, -104

_HEADER = struct.Struct(">5I28s")          # 48 位元組;後 28 位元組依指令而異
_SUBMIT = struct.Struct(">Iiiii8s")        # flags, length, start_frame, packets, interval, setup
_RET = struct.Struct(">5I5i8x")            # 標頭 + status, actual, start_frame, packets, errors
_RET_UNL = struct.Struct(">5Ii24x")
_ISO = struct.Struct(">4I")

_MAX_TRANSFER = 1 << 20
_MAX_ISO_PACKETS = 1024


class UsbMicError(RuntimeError):
    pass


# ── 描述元 ──────────────────────────────────────────────────────────────

def _device_descriptor() -> bytes:
    return struct.pack("<BBHBBBBHHHBBBB", 18, 1, 0x0200, 0, 0, 0, 64,
                       VENDOR_ID, PRODUCT_ID, RELEASE, 1, 2, 3, 1)


def _config_descriptor() -> bytes:
    """USB Audio Class 1.0 麥克風:48 kHz、立體聲、16 位元、每毫秒一包。"""
    ac_units = (
        # 輸入端子 1:立體聲「線路輸入」。不能照直覺宣告成麥克風(0x0201):
        # Windows 11 會對每一支 USB 麥克風自動套上人聲降噪(VocaEffectPack),
        # 伴奏會被當成噪音整個消掉 —— 實機量到一秒內就變成靜音。
        struct.pack("<BBBBHBBHBB", 12, 0x24, 0x02, 1, LINE_CONNECTOR, 0, CHANNELS, 0x0003, 0, 0)
        # 輸出端子 3:USB 串流,來源是端子 1
        + struct.pack("<BBBBHBBB", 9, 0x24, 0x03, 3, 0x0101, 0, 1, 0))
    ac_header = struct.pack("<BBBHHBB", 9, 0x24, 0x01, 0x0100, 9 + len(ac_units), 1, 1)
    body = (
        # 介面 0:音訊控制。名稱用產品字串,裝置清單才會顯示 KTISV
        struct.pack("<9B", 9, 4, 0, 0, 0, 1, 1, 0, 2) + ac_header + ac_units
        # 介面 1 替代 0:沒有人在錄音
        + struct.pack("<9B", 9, 4, 1, 0, 0, 1, 2, 0, 0)
        # 介面 1 替代 1:錄音中
        + struct.pack("<9B", 9, 4, 1, 1, 1, 1, 2, 0, 0)
        + struct.pack("<BBBBBH", 7, 0x24, 0x01, 3, 1, 0x0001)
        + struct.pack("<8B", 11, 0x24, 0x02, 0x01, CHANNELS, 2, 16, 1)
        + SAMPLERATE.to_bytes(3, "little")
        + struct.pack("<BBBBHBBB", 9, 5, 0x81, 0x05, MAX_PACKET, 1, 0, 0)
        + struct.pack("<BBBBBH", 7, 0x25, 0x01, 0, 0, 0))
    return struct.pack("<BBHBBBBB", 9, 2, 9 + len(body), 2, 1, 0, 0x80, 50) + body


def _string_descriptor(index: int) -> bytes | None:
    if index == 0:
        return struct.pack("<BBH", 4, 3, 0x0409)
    text = {1: "KTISV", 2: DEVICE_NAME, 3: SERIAL}.get(index)
    if text is None:
        return None
    raw = text.encode("utf-16-le")
    return bytes((len(raw) + 2, 3)) + raw


def _usb_device_record() -> bytes:
    """usbip_usb_device,312 位元組。"""
    return struct.pack(">256s32sIIIHHHBBBBBB", b"/ktisv/virtual-mic", BUSID.encode(),
                       1, 1, _SPEED_FULL, VENDOR_ID, PRODUCT_ID, RELEASE,
                       0, 0, 0, 1, 1, 2)


# ── 時間 ────────────────────────────────────────────────────────────────

def _make_clock():
    """回傳「開機至今的秒數」。

    驅動用 KeQueryInterruptTime 當 USB 影格編號(每毫秒一格),Windows 音效驅動拿
    它跟我們回報的起始影格比對來推算錄音位置;兩邊必須是同一個時鐘。
    """
    if sys.platform == "win32":
        try:
            import ctypes

            query = ctypes.WinDLL("kernelbase").QueryInterruptTimePrecise
            query.argtypes = [ctypes.POINTER(ctypes.c_ulonglong)]
            query.restype = None

            def interrupt_time() -> float:
                value = ctypes.c_ulonglong()
                query(ctypes.byref(value))
                return value.value * 1e-7

            interrupt_time()
            return interrupt_time
        except (OSError, AttributeError):
            pass
    return time.perf_counter


_now = _make_clock()


# ── 聲音緩衝 ────────────────────────────────────────────────────────────

class _Feed:
    """引擎寫入、傳送執行緒取出的緩衝,並依存量微調每毫秒的取樣數。"""

    CAPACITY = SAMPLERATE                       # 1 秒
    # 取走一批之後至少還要剩多少。產生端一次來 10 ms 又會遲到,20 ms 才擋得住滿載;
    # 真的斷過就自動加寬。這一路後面還有網路與對方的抖動緩衝,多這點聽不出來。
    MARGIN = SAMPLERATE // 50
    MARGIN_STEP = SAMPLERATE // 200
    MARGIN_MAX = SAMPLERATE // 20

    def __init__(self) -> None:
        self._data = np.zeros((self.CAPACITY, CHANNELS), dtype="<i2")
        self._lock = threading.Lock()
        self._read = 0
        self._fill = 0
        self._primed = False
        self._average: float | None = None
        self._phase = 0.0
        self.margin = self.MARGIN
        self.rate = float(SAMPLERATE)
        self.underruns = 0
        self.overruns = 0

    def set_blocksize(self, blocksize: int) -> None:
        self.margin = max(self.MARGIN, 2 * int(blocksize))

    def reset(self) -> None:
        with self._lock:
            self._read = self._fill = 0
            self._primed = False
            self._average = None
            self._phase = 0.0
            self.rate = float(SAMPLERATE)

    def available(self) -> int:
        return self._fill

    def write(self, block: np.ndarray) -> None:
        pcm = np.rint(np.clip(block, -1.0, 1.0) * 32767.0).astype("<i2")
        count = min(len(pcm), self.CAPACITY)
        pcm = pcm[-count:]
        with self._lock:
            start = (self._read + self._fill) % self.CAPACITY
            first = min(count, self.CAPACITY - start)
            self._data[start:start + first] = pcm[:first]
            self._data[:count - first] = pcm[first:]
            self._fill += count
            if self._fill > self.CAPACITY:      # 沒人取用:丟最舊的
                self._advance(self._fill - self.CAPACITY)

    def _advance(self, count: int) -> None:
        self._read = (self._read + count) % self.CAPACITY
        self._fill -= count

    def pull(self, limits: list[int]) -> tuple[bytes, list[int]]:
        """取出 ``len(limits)`` 毫秒的聲音,回傳 (資料, 每包位元組數)。"""
        target = len(limits) * FRAMES_PER_MS + self.margin
        with self._lock:
            if not self._primed and self._fill >= target:
                self._primed = True
                self._average = None
                self._advance(self._fill - target)
            if self._primed and self._fill > target + SAMPLERATE // 10:
                # 某一端停頓過;慢慢追要好幾秒,直接回到目標
                self._advance(self._fill - target)
                self._average = None
                self.overruns += 1

            if self._primed:
                self._average = float(self._fill) if self._average is None \
                    else self._average + 0.05 * (self._fill - self._average)
                # 約 5 秒收斂;上限 ±0.5%,聽不出音高變化
                correction = (self._average - target) / 5.0
                self.rate = SAMPLERATE + max(-240.0, min(240.0, correction))
            else:
                self.rate = float(SAMPLERATE)

            frames = []
            for limit in limits:
                self._phase += self.rate / 1000.0
                count = min(int(self._phase), limit // FRAME_BYTES)
                self._phase = min(self._phase - count, 1.0)
                frames.append(count)
            total = sum(frames)

            out = np.zeros((total, CHANNELS), dtype="<i2")
            if self._primed:
                have = min(total, self._fill)
                first = min(have, self.CAPACITY - self._read)
                out[:first] = self._data[self._read:self._read + first]
                out[first:have] = self._data[:have - first]
                self._advance(have)
                if have < total:
                    self.underruns += 1
                    self._primed = False
                    self.margin = max(self.margin, min(
                        self.MARGIN_MAX, self.margin + self.MARGIN_STEP))
        return out.tobytes(), [n * FRAME_BYTES for n in frames]


# ── USB/IP 連線 ─────────────────────────────────────────────────────────

def _recv_exact(sock: socket.socket, size: int) -> bytes:
    data = bytearray()
    while len(data) < size:
        chunk = sock.recv(size - len(data))
        if not chunk:
            raise ConnectionError("連線已關閉")
        data += chunk
    return bytes(data)


class _Connection:
    """驅動接上之後的一條連線:一條執行緒讀請求,一條按時間送聲音。"""

    def __init__(self, sock: socket.socket, feed: _Feed) -> None:
        self._sock = sock
        self._feed = feed
        self._send_lock = threading.Lock()
        self._cond = threading.Condition()
        self._pending: collections.deque = collections.deque()
        self._closed = False
        self._config = 0
        self._alt = 0
        self.streaming = False
        self.urb_ms = 10

    def run(self) -> None:
        pacer = threading.Thread(target=self._pace, name="ktisv-usbmic-pace", daemon=True)
        pacer.start()
        try:
            while True:
                self._read_request()
        except (OSError, ValueError, struct.error):
            pass
        finally:
            self.close()
            pacer.join(timeout=2)

    def close(self) -> None:
        with self._cond:
            self._closed = True
            self.streaming = False
            self._cond.notify_all()
        for action in (lambda: self._sock.shutdown(socket.SHUT_RDWR), self._sock.close):
            try:
                action()
            except OSError:
                pass

    def _send(self, data: bytes) -> None:
        with self._send_lock:
            self._sock.sendall(data)

    def _read_request(self) -> None:
        command, seqnum, _devid, direction, endpoint, rest = _HEADER.unpack(
            _recv_exact(self._sock, _HEADER.size))
        if command == _CMD_UNLINK:
            self._unlink(seqnum, struct.unpack_from(">I", rest)[0])
            return
        if command != _CMD_SUBMIT:
            raise ValueError(f"未知的 USB/IP 指令 {command}")

        _flags, length, _frame, packets, _interval, setup = _SUBMIT.unpack(rest)
        if not 0 <= length <= _MAX_TRANSFER or packets > _MAX_ISO_PACKETS:
            raise ValueError("USB/IP 請求大小不合理")
        payload = b"" if direction else _recv_exact(self._sock, length)
        iso = _recv_exact(self._sock, _ISO.size * packets) if packets > 0 else b""

        if endpoint == 0:
            self._control(seqnum, direction, length, setup, payload)
        elif endpoint == 1 and direction and packets > 0:
            with self._cond:
                self._pending.append((seqnum, length, list(_ISO.iter_unpack(iso))))
                self._cond.notify_all()
        else:
            self._reply(seqnum, _EPIPE)

    def _reply(self, seqnum: int, status: int, data: bytes = b"",
               actual: int | None = None) -> None:
        self._send(_RET.pack(_RET_SUBMIT, seqnum, 0, 0, 0, status,
                             len(data) if actual is None else actual, 0, -1, 0) + data)

    def _unlink(self, seqnum: int, target: int) -> None:
        """取消等待中的請求。已經送出的回 0,還沒送的回 ECONNRESET 且不再回覆。"""
        with self._cond:
            keep = [urb for urb in self._pending if urb[0] != target]
            found = len(keep) != len(self._pending)
            self._pending = collections.deque(keep)
        self._send(_RET_UNL.pack(_RET_UNLINK, seqnum, 0, 0, 0,
                                 _ECONNRESET if found else 0))

    # ── 控制端點 ──
    def _control(self, seqnum: int, direction: int, length: int,
                 setup: bytes, payload: bytes) -> None:
        kind, request, value, index, want = struct.unpack("<BBHHH", setup)
        if kind & 0x80:
            data = self._control_in(kind, request, value, index)
            if data is None:
                self._reply(seqnum, _EPIPE)
            else:
                self._reply(seqnum, 0, data[:min(want, length)])
            return
        ok = self._control_out(kind, request, value, index)
        self._reply(seqnum, 0 if ok else _EPIPE, actual=len(payload) if ok else 0)

    def _control_in(self, kind: int, request: int, value: int, index: int) -> bytes | None:
        if kind == 0x80 and request == 6:                        # GET_DESCRIPTOR
            which = value >> 8
            if which == 1:
                return _device_descriptor()
            if which == 2 and value & 0xFF == 0:
                return _config_descriptor()
            if which == 3:
                return _string_descriptor(value & 0xFF)
            return None                                          # 沒有其他描述元
        if request == 0 and kind in (0x80, 0x81, 0x82):          # GET_STATUS
            return b"\x00\x00"
        if kind == 0x80 and request == 8:                        # GET_CONFIGURATION
            return bytes((self._config,))
        if kind == 0x81 and request == 10:                       # GET_INTERFACE
            return bytes((self._alt if index & 0xFF == 1 else 0,))
        if kind == 0xA2 and request in (0x81, 0x82, 0x83):       # 取樣率:固定 48 kHz
            return SAMPLERATE.to_bytes(3, "little")
        return None

    def _control_out(self, kind: int, request: int, value: int, index: int) -> bool:
        if kind == 0x00 and request == 9:                        # SET_CONFIGURATION
            self._config = value & 0xFF
            self._set_alt(0)
            return True
        if kind == 0x01 and request == 11:                       # SET_INTERFACE
            if index & 0xFF == 1:
                self._set_alt(value & 0xFF)
            return True
        if request in (1, 3) and kind in (0x00, 0x01, 0x02):     # CLEAR / SET_FEATURE
            return True
        return kind == 0x22 and request == 0x01                  # SET_CUR 取樣率

    def _set_alt(self, alt: int) -> None:
        with self._cond:
            self._alt = alt
            self.streaming = alt == 1
        self._feed.reset()

    # ── 送聲音 ──
    def _pace(self) -> None:
        """每個請求涵蓋 N 毫秒,時間到了才交出那 N 毫秒的聲音。"""
        try:
            with audio_priority():
                self._pace_loop()
        except OSError:
            self.close()

    def _pace_loop(self) -> None:
        next_start = 0.0
        while True:
            with self._cond:
                while not self._pending and not self._closed:
                    self._cond.wait()
                if self._closed:
                    return
                seqnum, _, packets = self._pending[0]

            now = _now()
            # 稍微晚到就沿用原本的節拍,不然每次延誤都會永久少掉一點聲音
            start = next_start if abs(now - next_start) < 0.1 else now
            due = start + len(packets) / 1000.0
            while (wait := due - _now()) > 0:
                time.sleep(min(wait, 0.02))

            with self._cond:
                # 等待期間可能被取消了
                if self._closed:
                    return
                if not self._pending or self._pending[0][0] != seqnum:
                    continue
                _, length, packets = self._pending.popleft()
            next_start = due
            self.urb_ms = len(packets)
            self._send_packets(seqnum, length, packets, start)

    def _send_packets(self, seqnum: int, length: int, packets: list, start: float) -> None:
        limits = [min(size, MAX_PACKET, max(0, length - offset))
                  for offset, size, _, _ in packets]
        data, sizes = self._feed.pull(limits)
        # 資料要緊密相連,但各包的位移維持對方給的值
        iso = b"".join(_ISO.pack(offset, size, actual, 0)
                       for (offset, size, _, _), actual in zip(packets, sizes))
        frame = int(start * 1000.0) & 0x7FFFFFFF
        self._send(_RET.pack(_RET_SUBMIT, seqnum, 0, 0, 0, 0, len(data),
                             frame, len(packets), 0) + data + iso)


# ── 伺服器 ──────────────────────────────────────────────────────────────

class UsbMicServer:
    """只聽 127.0.0.1 的 USB/IP 伺服器,匯出一支麥克風。"""

    def __init__(self, port: int = DEFAULT_PORT) -> None:
        self.feed = _Feed()
        self._connection: _Connection | None = None
        self._lock = threading.Lock()
        self._closed = False
        self._listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
                # Windows 的 SO_REUSEADDR 會讓別的程式搶走同一個埠
                self._listener.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            self._listener.bind(("127.0.0.1", port))
            self._listener.listen(4)
        except OSError:
            self._listener.close()
            raise
        self.port = self._listener.getsockname()[1]
        threading.Thread(target=self._accept, name="ktisv-usbmic", daemon=True).start()

    @property
    def attached(self) -> bool:
        return self._connection is not None

    @property
    def streaming(self) -> bool:
        connection = self._connection
        return connection is not None and connection.streaming

    def write(self, block: np.ndarray) -> None:
        """音訊回呼呼叫。沒有程式在錄音時幾乎不花時間。"""
        if self.streaming:
            self.feed.write(block)

    def latency_seconds(self) -> float:
        connection = self._connection
        urb = connection.urb_ms / 1000.0 if connection is not None else 0.01
        return urb + self.feed.margin / SAMPLERATE

    def stats(self) -> dict:
        return {"attached": self.attached, "streaming": self.streaming,
                "underruns": self.feed.underruns, "overruns": self.feed.overruns,
                "buffer_ms": round(self.feed.available() / SAMPLERATE * 1000, 1),
                "rate": round(self.feed.rate, 1)}

    def close(self) -> None:
        with self._lock:
            self._closed = True
            connection = self._connection
        self._listener.close()
        if connection is not None:
            connection.close()

    def _accept(self) -> None:
        while True:
            try:
                sock, _ = self._listener.accept()
            except OSError:
                if self._closed:
                    return
                time.sleep(0.05)
                continue
            threading.Thread(target=self._serve, args=(sock,),
                             name="ktisv-usbmic-conn", daemon=True).start()

    def _serve(self, sock: socket.socket) -> None:
        try:
            sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            sock.settimeout(5.0)                 # 只限握手;接上之後可以安靜很久
            _, code, _ = struct.unpack(">HHI", _recv_exact(sock, 8))
            if code == _OP_REQ_DEVLIST:
                sock.sendall(struct.pack(">HHII", _USBIP_VERSION, _OP_REP_DEVLIST, _ST_OK, 1)
                             + _usb_device_record() + bytes((1, 1, 0, 0, 1, 2, 0, 0)))
                return
            if code != _OP_REQ_IMPORT:
                return
            busid = _recv_exact(sock, 32).split(b"\0", 1)[0].decode("ascii", "replace")
            connection = _Connection(sock, self.feed)
            status = _ST_OK
            with self._lock:
                if busid != BUSID or self._closed:
                    status = _ST_NA
                elif self._connection is not None:
                    status = _ST_DEV_BUSY
                else:
                    self._connection = connection
            reply = struct.pack(">HHI", _USBIP_VERSION, _OP_REP_IMPORT, status)
            if status != _ST_OK:
                sock.sendall(reply)
                return
            try:
                sock.sendall(reply + _usb_device_record())
                sock.settimeout(None)
                connection.run()
            finally:
                with self._lock:
                    self._connection = None
        except (OSError, struct.error):
            pass
        finally:
            sock.close()


# ── 驅動(usbip-win2)───────────────────────────────────────────────────

def usbip_exe() -> str | None:
    """已安裝的 usbip.exe;沒裝回傳 None。"""
    if sys.platform != "win32":
        return None
    roots = [os.environ.get("ProgramW6432"), os.environ.get("ProgramFiles")]
    for root in filter(None, roots):
        path = os.path.join(root, "USBip", "usbip.exe")
        if os.path.isfile(path):
            return path
    return None


def _usbip(*args: str, timeout: float = 20.0) -> subprocess.CompletedProcess:
    exe = usbip_exe()
    if exe is None:
        raise UsbMicError("還沒安裝虛擬麥克風元件。")
    return subprocess.run([exe, *args], capture_output=True, text=True, errors="replace",
                          stdin=subprocess.DEVNULL, timeout=timeout,
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))


# ── 整個行程共用的一支麥克風 ────────────────────────────────────────────

_state_lock = threading.RLock()
_server: UsbMicServer | None = None
_hub_port: int | None = None
_starting: threading.Thread | None = None
last_error = ""


def installed() -> bool:
    return usbip_exe() is not None


def ready() -> bool:
    server = _server
    return server is not None and server.attached


def current() -> UsbMicServer | None:
    """接上 Windows 的麥克風;沒接上回傳 None。"""
    server = _server
    return server if server is not None and server.attached else None


def start() -> None:
    """開伺服器並請驅動接上。已經接上就什麼都不做;失敗丟 UsbMicError。"""
    global _server, last_error
    with _state_lock:
        if ready():
            return
        if not installed():
            raise UsbMicError("還沒安裝虛擬麥克風元件。")
        stop()
        try:
            server = UsbMicServer()
        except OSError as exc:
            last_error = "虛擬麥克風正被另一個 KTISV 使用,請先關掉它。"
            raise UsbMicError(last_error) from exc
        _server = server
        try:
            _attach(server)
        except UsbMicError as exc:
            stop()
            last_error = str(exc)
            raise
        last_error = ""
        threading.Thread(target=_watch, args=(server,), name="ktisv-usbmic-watch",
                         daemon=True).start()


def _attach(server: UsbMicServer) -> None:
    global _hub_port
    location = ("-r", "127.0.0.1", "-b", BUSID)
    port_args = ("-t", str(server.port))
    try:
        # 上次若異常結束,驅動可能還在自動重連;先停掉,免得跟這次搶
        _usbip(*port_args, "attach", *location, "--stop")
        # low-latency:zero-copy 接收在 0.9.8.1 有藍屏回報(usbip-win2 issue 209)
        result = _usbip(*port_args, "attach", *location, "--once", "--terse",
                        "--receive-mode", "low-latency")
    except (OSError, subprocess.SubprocessError) as exc:
        raise UsbMicError(f"無法接上虛擬麥克風:{exc}") from exc
    if result.returncode != 0 or not server.attached:
        detail = (result.stderr or result.stdout).strip()[-300:]
        raise UsbMicError("無法接上虛擬麥克風。剛裝好元件的話,請先重新開機。"
                          f"詳細訊息: {detail or result.returncode}")
    text = result.stdout.strip()
    _hub_port = int(text) if text.isdigit() else None


def _watch(server: UsbMicServer) -> None:
    """掉線就接回去。

    usbip-win2 的關機排程有時會在剛開機時把裝置拔掉(issue 215),驅動更新或
    睡眠喚醒也可能。伺服器物件不換,正在跑的音訊引擎不需要知道這件事。
    """
    global last_error
    failures = 0
    while failures < 5:
        time.sleep(2.0 * (failures + 1))
        with _state_lock:
            if _server is not server:           # 已經停用,或換了一個
                return
            if server.attached:
                failures = 0
                continue
            try:
                _attach(server)
                last_error = ""
                failures = 0
            except UsbMicError as exc:
                last_error = str(exc)
                failures += 1


def stop() -> None:
    """拔掉麥克風並關閉伺服器。"""
    global _server, _hub_port
    with _state_lock:
        server, port = _server, _hub_port
        _server = _hub_port = None
        if server is None:
            return
        if port is not None and server.attached:
            try:                                 # 先正常拔除,驅動才不會當成斷線去重連
                _usbip("detach", "-p", str(port), timeout=5)
            except (OSError, subprocess.SubprocessError, UsbMicError):
                pass
        server.close()


def start_in_background() -> None:
    """引擎啟動時呼叫。接上要一兩秒,不值得讓整個引擎等它。"""
    global _starting

    def work() -> None:
        try:
            start()
        except UsbMicError as exc:
            print(f"[virtual-device] {exc}", file=sys.stderr, flush=True)

    _starting = threading.Thread(target=work, name="ktisv-usbmic-start", daemon=True)
    _starting.start()


def wait_started(timeout: float = 4.0) -> None:
    """正在接上的話等一下,列裝置時才不會剛好漏掉它。"""
    thread = _starting
    if thread is not None and thread.is_alive():
        thread.join(timeout)


atexit.register(stop)
