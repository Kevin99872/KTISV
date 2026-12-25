"""USB 虛擬麥克風的離線測試 —— 用假的 USB/IP 客戶端扮演驅動,不需要裝任何東西。

    python -m tests.test_usbmic        (在 engine 目錄下執行)

檢查規則照抄驅動端(usbip-win2 的 wsk_receive.cpp):資料要緊密相連、各包位移不變、
實際長度總和相符。違反任何一條,驅動都會直接斷線。
"""

from __future__ import annotations

import socket
import struct
import subprocess
import sys
import threading
import time

import numpy as np

from ktisv_engine.audio import devices, usbmic, virtual_device
from ktisv_engine.audio.engine import AudioEngine
from ktisv_engine.audio.realtime import audio_priority

FAILURES: list[str] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    mark = "ok  " if condition else "FAIL"
    print(f"  [{mark}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


class FakeDriver:
    def __init__(self, port: int, busid: str = usbmic.BUSID) -> None:
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=5)
        self.sock.sendall(struct.pack(">HHI32s", 0x0111, 0x8003, 0, busid.encode()))
        _, self.code, self.status = struct.unpack(">HHI", self.recv(8))
        self.record = self.recv(312) if self.status == 0 else b""
        self.seq = 0

    def recv(self, size: int) -> bytes:
        data = b""
        while len(data) < size:
            chunk = self.sock.recv(size - len(data))
            if not chunk:
                raise ConnectionError
            data += chunk
        return data

    def submit(self, direction: int, endpoint: int, length: int, setup: bytes = bytes(8),
               payload: bytes = b"", packets: int = -1, iso: bytes = b"") -> int:
        self.seq += 1
        self.sock.sendall(struct.pack(">5IIiiii8s", 1, self.seq, 0x10001, direction, endpoint,
                                      0, length, 0, packets, 1, setup) + payload + iso)
        return self.seq

    def control(self, kind: int, request: int, value: int, index: int, length: int,
                payload: bytes = b"") -> tuple[int, bytes]:
        incoming = 1 if kind & 0x80 else 0
        seq = self.submit(incoming, 0, length,
                          struct.pack("<BBHHH", kind, request, value, index, length), payload)
        header = struct.unpack(">5I5i8x", self.recv(48))
        assert header[:2] == (3, seq), header
        return header[5], self.recv(header[6]) if incoming else b""

    def queue(self, packets: int, size: int = usbmic.MAX_PACKET) -> int:
        iso = b"".join(struct.pack(">4I", i * size, size, 0, 0) for i in range(packets))
        return self.submit(1, 1, packets * size, packets=packets, iso=iso)

    def receive(self, packets: int, size: int = usbmic.MAX_PACKET) -> tuple[int, int, bytes, list]:
        header = struct.unpack(">5I5i8x", self.recv(48))
        command, seq, status, actual, frame, count = (
            header[0], header[1], header[5], header[6], header[7], header[8])
        assert command == 3 and status == 0 and count == packets, header
        data = self.recv(actual)
        iso = list(struct.iter_unpack(">4I", self.recv(16 * packets)))
        assert [i[0] for i in iso] == [n * size for n in range(packets)], "位移被改掉"
        assert all(i[2] <= i[1] and i[3] == 0 for i in iso), "實際長度超過上限"
        assert sum(i[2] for i in iso) == actual, "長度總和不符"
        return seq, frame, data, [i[2] for i in iso]


def test_descriptors(driver: FakeDriver) -> None:
    print("描述元")
    check("裝置紀錄", len(driver.record) == 312
          and struct.unpack_from(">I", driver.record, 296)[0] == 2)
    status, device = driver.control(0x80, 6, 0x0100, 0, 18)
    check("裝置描述元", status == 0 and len(device) == 18 and device[0] == 18)
    status, head = driver.control(0x80, 6, 0x0200, 0, 9)
    total = struct.unpack_from("<H", head, 2)[0]
    status, config = driver.control(0x80, 6, 0x0200, 0, 255)
    check("設定描述元長度一致", status == 0 and len(config) == total, f"{total} 位元組")

    kinds, offset = [], 0
    while offset < len(config):
        kinds.append((config[offset + 1], config[offset]))
        offset += config[offset]
    check("每個描述元長度相加剛好", offset == total and kinds[0] == (2, 9))
    interfaces = sum(1 for kind, _ in kinds if kind == 4)
    check("一個控制介面、串流介面兩種替代設定", interfaces == 3 and config[4] == 2)
    control = config.index(bytes((9, 0x24, 1)))
    control_total = struct.unpack_from("<H", config, control + 5)[0]
    end = control
    while end < control + control_total:
        end += config[end]
    check("音訊控制區段長度正確", end == control + control_total
          and config[end:end + 3] == bytes((9, 4, 1)))

    for index, text in ((1, "KTISV"), (2, usbmic.DEVICE_NAME), (3, usbmic.SERIAL)):
        _, raw = driver.control(0x80, 6, 0x0300 | index, 0x0409, 255)
        check(f"字串 {index}", raw[2:].decode("utf-16-le") == text and raw[0] == len(raw))
    status, _ = driver.control(0x80, 6, 0x0600, 0, 10)
    check("不支援的描述元回 STALL", status == -32)
    status, _ = driver.control(0x80, 6, 0x03EE, 0, 18)
    check("微軟專用字串回 STALL", status == -32)


def test_stream(server: usbmic.UsbMicServer, driver: FakeDriver) -> None:
    print("串流")
    check("設定裝置", driver.control(0x00, 9, 1, 0, 0)[0] == 0)
    check("還沒開始錄音", not server.streaming)
    check("開始錄音", driver.control(0x01, 11, 1, 1, 0)[0] == 0 and server.streaming)

    # 產生端:每 10 ms 一批的正弦波,故意跑快 300 ppm,模擬耳機自己的時脈
    stop = threading.Event()
    ppm = 300e-6
    tone_step = 2 * np.pi * 997.0 / usbmic.SAMPLERATE

    def produce() -> None:
        position, begin = 0, time.perf_counter()
        while not stop.is_set():
            index = np.arange(position, position + 480)
            wave = (0.5 * np.sin(tone_step * index)).astype(np.float32)
            server.write(np.column_stack((wave, -wave)))
            position += 480
            wait = begin + position / (usbmic.SAMPLERATE * (1 + ppm)) - time.perf_counter()
            if wait > 0:
                time.sleep(wait)

    def run() -> None:                          # 音效卡回呼本來就有 MMCSS
        with audio_priority():
            produce()

    producer = threading.Thread(target=run, daemon=True)
    producer.start()

    seconds, packets = 8, 10
    for _ in range(4):
        driver.queue(packets)
    chunks, frames, sizes, gaps = [], [], [], []
    last = begin = time.perf_counter()
    order_ok, expected = True, driver.seq - 3
    for _ in range(seconds * 1000 // packets):
        seq, frame, data, lengths = driver.receive(packets)
        order_ok &= seq == expected
        expected += 1
        driver.queue(packets)
        now = time.perf_counter()
        gaps.append(now - last)
        last = now
        chunks.append(data)
        frames.append(frame)
        sizes.extend(lengths)
    elapsed = time.perf_counter() - begin
    buffered, underruns = server.feed.available() / 48, server.feed.underruns
    stop.set()
    producer.join()

    check("請求依序完成", order_ok)
    check("節奏正確", abs(elapsed - seconds) < 0.05, f"{seconds} 秒的聲音花了 {elapsed:.3f} 秒")
    check("沒有大延誤", max(gaps[1:]) < 0.03, f"最大間隔 {max(gaps[1:]) * 1000:.1f} ms")
    steps = np.diff(frames)
    check("影格編號連續", bool(np.all(np.abs(steps - packets) <= 1)))
    check("影格編號與系統時鐘一致", abs(frames[-1] - usbmic._now() * 1000) < 60,
          f"差 {usbmic._now() * 1000 - frames[-1]:.0f} ms")
    check("每包 47~49 個取樣", 47 * 4 <= min(sizes) and max(sizes) <= 49 * 4,
          f"{min(sizes) // 4}~{max(sizes) // 4}")

    pcm = np.frombuffer(b"".join(chunks), dtype="<i2").reshape(-1, 2).astype(np.float64)
    first = int(np.flatnonzero(pcm[:, 0])[0])
    check("很快就有聲音", first < usbmic.SAMPLERATE // 10,
          f"{first / 48:.1f} ms 後")
    tone = pcm[first + 480:, 0] / 32767.0
    # 正弦波滿足 x[n+1] = 2cos(w)x[n] − x[n−1];漏掉或重複任何取樣都會破壞它
    residual = tone[2:] - (2 * np.cos(tone_step) * tone[1:-1] - tone[:-2])
    check("一個取樣都沒掉", bool(np.max(np.abs(residual)) < 2e-4),
          f"最大殘差 {np.max(np.abs(residual)):.1e}、欠載 {underruns} 次")
    check("左右聲道沒對調", bool(np.allclose(pcm[:, 0], -pcm[:, 1], atol=1)))
    check("存量穩定", 5 < buffered < 60,
          f"{buffered:.1f} ms、速率 {server.feed.rate:.0f} Hz")


def test_unlink(server: usbmic.UsbMicServer, driver: FakeDriver) -> None:
    print("取消與停止")
    for _ in range(4):                          # 上一段測試還排著的
        driver.receive(10)
    first, second = driver.queue(200), driver.queue(200)
    driver.seq += 1
    driver.sock.sendall(struct.pack(">6I24x", 2, driver.seq, 0, 0, 0, second))
    command, seq, _, _, _, status = struct.unpack(">5Ii24x", driver.recv(48))
    check("等待中的請求可以取消", (command, seq, status) == (4, driver.seq, -104))
    seq, _, data, _ = driver.receive(200)
    check("其他請求照常完成", seq == first)
    check("引擎沒送聲音時是靜音", not any(data[-1000:]))
    driver.seq += 1
    driver.sock.sendall(struct.pack(">6I24x", 2, driver.seq, 0, 0, 0, first))
    check("已完成的請求取消回 0", struct.unpack(">5Ii24x", driver.recv(48))[5] == 0)
    check("停止錄音", driver.control(0x01, 11, 0, 1, 0)[0] == 0 and not server.streaming)


def test_connections() -> None:
    print("連線")
    server = usbmic.UsbMicServer(0)
    try:
        driver = FakeDriver(server.port)
        check("接上", driver.status == 0 and server.attached)
        check("同時只接受一個", FakeDriver(server.port).status == 2)
        check("不認得的編號會拒絕", FakeDriver(server.port, "9-9").status == 1)
        with socket.create_connection(("127.0.0.1", server.port)) as junk:
            junk.sendall(b"GET / HTTP/1.1\r\n\r\n")
        driver.sock.close()
        time.sleep(0.2)
        check("斷線後狀態歸零", not server.attached)
        again = FakeDriver(server.port)
        check("可以重新接上", again.status == 0)
        again.sock.sendall(struct.pack(">5IIiiii8s", 1, 1, 0, 0, 0, 0, 2 ** 31 - 1, 0, -1, 0,
                                       bytes(8)))
        try:
            closed = again.sock.recv(1) == b""
        except OSError:
            closed = True
        check("不合理的大小直接斷線", closed)
    finally:
        server.close()


def test_engine() -> None:
    """引擎端:選了虛擬麥克風、沒選耳機時由自己的執行緒推動。"""
    print("引擎")
    server = usbmic.UsbMicServer(0)
    old = usbmic._server
    usbmic._server = server
    engine = AudioEngine()
    try:
        driver = FakeDriver(server.port)
        listing = devices.list_devices()
        check("清單看得到虛擬麥克風",
              any(d["index"] == usbmic.DEVICE_INDEX for d in listing["outputs"])
              and listing["has_virtual_output"] and listing["has_virtual_input"])
        check("自動選到它", devices.suggest_virtual_output(listing) == usbmic.DEVICE_INDEX)
        check("沒有出現在輸入清單",
              not any(usbmic.DEVICE_NAME in d["name"] for d in listing["inputs"])
              or sys.platform != "win32")

        driver.control(0x01, 11, 1, 1, 0)
        engine.virtual_device = usbmic.DEVICE_INDEX
        engine.start()
        time.sleep(0.5)
        check("有在產生聲音", server.feed.available() > 0)
        status = engine.status()
        check("狀態回報", status["usb_mic"]["streaming"] and status["last_error"] == "")
        check("延遲合理", 5 < status["latency"]["vc_out_ms"] < 60,
              f"{status['latency']['vc_out_ms']} ms")
        engine.stop()
        check("停得下來", engine._pump_thread is None and engine._usb_mic is None)

        engine.headphone_device, engine.virtual_device = usbmic.DEVICE_INDEX, None
        try:
            engine.start()
            refused = False
        except Exception:
            refused = True
        check("不能拿它當耳機", refused)
    finally:
        engine.stop()
        usbmic._server = old
        server.close()


def test_lifecycle() -> None:
    """假的 usbip.exe:attach 就用假驅動連進來,跟真的一樣由對方主動連線。"""
    print("接上、斷線重連、拔除")
    calls: list[tuple] = []
    drivers: list[FakeDriver] = []
    refuse = False

    def fake_usbip(*args: str, timeout: float = 20.0) -> subprocess.CompletedProcess:
        calls.append(args)
        if "attach" in args and "--stop" not in args:
            if refuse:
                return subprocess.CompletedProcess(args, 1, "", "driver missing")
            drivers.append(FakeDriver(int(args[args.index("-t") + 1])))
            return subprocess.CompletedProcess(args, 0, "3\n", "")
        if args[0] == "detach":
            drivers[-1].sock.close()
        return subprocess.CompletedProcess(args, 0, "", "")

    real = usbmic._usbip, usbmic.installed
    kind = virtual_device.platform_kind
    usbmic._usbip, usbmic.installed = fake_usbip, lambda: True
    virtual_device.platform_kind = lambda: "windows"
    try:
        check("接上之前回報未就緒", virtual_device.info()["ready"] is False)
        result = virtual_device.create()
        check("建立後就緒", result["ok"] and result["ready"], result["message"])
        attach = next(c for c in calls if "attach" in c and "--stop" not in c)
        check("不使用有藍屏回報的 zero-copy",
              attach[attach.index("--receive-mode") + 1] == "low-latency")
        found = devices.list_devices()
        check("裝置清單出現虛擬麥克風",
              any(d["index"] == usbmic.DEVICE_INDEX for d in found["outputs"]))
        server = usbmic.current()

        drivers[-1].sock.close()                # 驅動把裝置拔掉了
        deadline = time.monotonic() + 8
        while len(drivers) < 2 and time.monotonic() < deadline:
            time.sleep(0.05)
        time.sleep(0.2)
        check("斷線後自動接回", len(drivers) == 2 and usbmic.ready())
        check("重連沿用同一個伺服器", usbmic.current() is server)

        check("拔除", virtual_device.remove()["ok"] and not usbmic.ready())
        check("有正常通知驅動拔除", calls[-1] == ("detach", "-p", "3"), str(calls[-1]))

        refuse = True
        result = virtual_device.create()
        check("接不上時說明原因而不是丟例外",
              not result["ok"] and "driver missing" in result["message"], result["message"])
        refuse = False
        check("失敗後可以重試", virtual_device.create()["ok"])
        usbmic.stop()
    finally:
        usbmic._usbip, usbmic.installed = real
        virtual_device.platform_kind = kind


def main() -> int:
    server = usbmic.UsbMicServer(0)
    try:
        driver = FakeDriver(server.port)
        test_descriptors(driver)
        test_stream(server, driver)
        test_unlink(server, driver)
    finally:
        server.close()
    test_connections()
    test_engine()
    test_lifecycle()
    print("\n" + ("全部通過。" if not FAILURES else f"失敗 {len(FAILURES)} 項:" + "、".join(FAILURES)))
    return 1 if FAILURES else 0


if __name__ == "__main__":
    raise SystemExit(main())
