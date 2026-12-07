"""Linux:PulseAudio / PipeWire(pipewire-pulse)的虛擬裝置與串流導向。

為什麼需要這一層
----------------
Windows 的虛擬麥克風靠核心驅動。Linux 不需要:PulseAudio 與 PipeWire 都能在
**執行時、不用 root** 建立虛擬喇叭(null sink)與虛擬麥克風(remap source),
Discord 這類程式看得到的就是一般的音訊來源。所以 Linux 版沒有「驅動」,
只有這個模組在啟動時用 ``pactl`` 把兩個裝置建起來。

另一個問題是 PortAudio 在 Linux 走 ALSA,而 ALSA 只會列出 ``pulse`` / ``pipewire`` /
``default`` 這幾個橋接用的 PCM,**不會**逐一列出每個喇叭與麥克風。要讓 KTISV 把
音訊送到指定的喇叭(例如虛擬喇叭),做法是:

  1. 用 ``pactl`` 列出所有 sink / source,給每個一個合成編號(``PULSE_BASE`` 起跳),
  2. 開串流時把合成編號換成橋接 PCM 的真實編號,並在開啟的那一刻設
     ``PULSE_SINK`` / ``PULSE_SOURCE`` 環境變數 —— libpulse 在串流連線時讀它。

環境變數是行程全域的,所以開串流的那一小段要上鎖。串流一旦連上就不再受影響。
"""

from __future__ import annotations

import contextlib
import json
import os
import re
import shutil
import subprocess
import sys
import threading

# 合成編號的起點。要遠大於任何 PortAudio 裝置數,才不會跟真實編號撞在一起。
PULSE_BASE = 10_000

SINK_NAME = "ktisv_sink"
SOURCE_NAME = "ktisv_mic"
SINK_LABEL = "KTISV Virtual Speaker"
SOURCE_LABEL = "KTISV Virtual Mic"

HOSTAPI = "PulseAudio"

# 橋接用的 ALSA PCM,依偏好排序。pulse 是 alsa-plugins 的、pipewire 是 pipewire-alsa 的。
_BRIDGE_NAMES = ("pulse", "pipewire", "default")

_env_lock = threading.Lock()
_routes: dict[int, "Route"] = {}
_routes_lock = threading.Lock()


class Route:
    """一個 Pulse sink 或 source。"""

    __slots__ = ("index", "kind", "name", "label", "channels", "samplerate",
                 "is_default", "is_monitor")

    def __init__(self, index: int, kind: str, name: str, label: str,
                 channels: int, samplerate: int, is_default: bool, is_monitor: bool):
        self.index = index
        self.kind = kind              # "output" | "input"
        self.name = name              # pulse 內部名稱,PULSE_SINK / PULSE_SOURCE 的值
        self.label = label            # 使用者看得到的描述
        self.channels = channels
        self.samplerate = samplerate
        self.is_default = is_default
        self.is_monitor = is_monitor


# ── 呼叫 pactl ──────────────────────────────────────────────────────────

def _run(args: list[str], timeout: float = 5.0) -> subprocess.CompletedProcess:
    # 固定 C 語系:pactl 的輸出標籤(Default Sink: …)會隨系統語言翻譯,不固定的話
    # 在中文系統上解析會全部落空。
    env = dict(os.environ, LC_ALL="C", LANG="C")
    return subprocess.run(["pactl", *args], capture_output=True, text=True,
                          timeout=timeout, env=env)


def available() -> bool:
    """這台機器是 Linux、有 pactl、而且音訊伺服器有回應。"""
    if not sys.platform.startswith("linux") or shutil.which("pactl") is None:
        return False
    try:
        return _run(["info"]).returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def _parse_spec(spec) -> tuple[int, int]:
    """從 sample_specification 取出 (聲道數, 取樣率)。新舊版 pactl 格式不同。"""
    if isinstance(spec, dict):
        return int(spec.get("channels", 2) or 2), int(spec.get("rate", 48000) or 48000)
    text = str(spec or "")
    ch = re.search(r"(\d+)ch", text)
    hz = re.search(r"(\d+)Hz", text)
    return (int(ch.group(1)) if ch else 2), (int(hz.group(1)) if hz else 48000)


def _list_json(what: str) -> list[dict] | None:
    try:
        result = _run(["--format=json", "list", what])
    except (OSError, subprocess.SubprocessError):
        return None
    if result.returncode != 0:
        return None
    try:
        data = json.loads(result.stdout)
    except ValueError:
        return None
    return data if isinstance(data, list) else None


def _list_short(what: str) -> list[dict]:
    """舊版 pactl 沒有 --format=json:退回 short 格式,只拿得到名稱。"""
    try:
        result = _run(["list", "short", what])
    except (OSError, subprocess.SubprocessError):
        return []
    items = []
    for line in result.stdout.splitlines():
        parts = line.split("\t")
        if len(parts) >= 2:
            items.append({"name": parts[1], "description": parts[1],
                          "sample_specification": parts[3] if len(parts) > 3 else ""})
    return items


def _defaults() -> tuple[str, str]:
    try:
        text = _run(["info"]).stdout
    except (OSError, subprocess.SubprocessError):
        return "", ""
    sink = re.search(r"^Default Sink:\s*(.+)$", text, re.M)
    source = re.search(r"^Default Source:\s*(.+)$", text, re.M)
    return (sink.group(1).strip() if sink else ""), (source.group(1).strip() if source else "")


def refresh_routes() -> list[Route]:
    """重新向 pactl 取得所有 sink / source,重建合成編號表。"""
    default_sink, default_source = _defaults()
    routes: list[Route] = []
    index = PULSE_BASE

    for what, kind, default in (("sinks", "output", default_sink),
                                ("sources", "input", default_source)):
        items = _list_json(what)
        if items is None:
            items = _list_short(what)
        for item in items:
            name = str(item.get("name", ""))
            if not name:
                continue
            channels, rate = _parse_spec(item.get("sample_specification"))
            # 某個 sink 的「監聽」來源 —— 不是麥克風,別放進錄音裝置清單。
            # 例外:虛擬麥克風本身是 remap source,不是 monitor,不受影響。
            is_monitor = bool(item.get("monitor_of_sink") is not None
                              and item.get("monitor_of_sink") != "n/a"
                              ) or name.endswith(".monitor")
            routes.append(Route(
                index=index, kind=kind, name=name,
                label=str(item.get("description") or name),
                channels=max(1, channels), samplerate=rate,
                is_default=(name == default), is_monitor=is_monitor))
            index += 1

    with _routes_lock:
        _routes.clear()
        _routes.update({r.index: r for r in routes})
    return routes


def get_route(index: int | None) -> Route | None:
    if index is None or index < PULSE_BASE:
        return None
    with _routes_lock:
        return _routes.get(index)


def is_route(index: int | None) -> bool:
    return index is not None and index >= PULSE_BASE


# ── 把合成編號換成 PortAudio 的橋接裝置 ─────────────────────────────────

def bridge_index(kind: str) -> int | None:
    """找 ALSA 底下的 pulse / pipewire / default PCM,回傳它的 PortAudio 編號。"""
    import sounddevice as sd
    key = "max_input_channels" if kind == "input" else "max_output_channels"
    try:
        hostapis = sd.query_hostapis()
        devices = sd.query_devices()
    except Exception:
        return None
    best: tuple[int, int] | None = None
    for i, dev in enumerate(devices):
        if hostapis[dev["hostapi"]]["name"] != "ALSA" or dev[key] <= 0:
            continue
        name = str(dev["name"]).lower()
        for rank, wanted in enumerate(_BRIDGE_NAMES):
            if name == wanted or name.startswith(wanted + " "):
                if best is None or rank < best[0]:
                    best = (rank, i)
                break
    return best[1] if best else None


@contextlib.contextmanager
def stream_target(index: int):
    """開串流用:產生該傳給 PortAudio 的編號,並在開啟期間設好 PULSE_SINK/SOURCE。

    不是 Pulse 路由的編號原樣放行,不上鎖。
    """
    route = get_route(index)
    if route is None:
        yield index
        return
    bridge = bridge_index(route.kind)
    if bridge is None:
        raise RuntimeError(
            "找不到 ALSA 的 pulse / pipewire 橋接裝置。請安裝 "
            "pipewire-alsa(PipeWire)或 alsa-plugins-pulseaudio(PulseAudio)。")
    var = "PULSE_SINK" if route.kind == "output" else "PULSE_SOURCE"
    with _env_lock:
        previous = os.environ.get(var)
        os.environ[var] = route.name
        try:
            yield bridge
        finally:
            if previous is None:
                os.environ.pop(var, None)
            else:
                os.environ[var] = previous


# ── 虛擬喇叭與虛擬麥克風 ────────────────────────────────────────────────

def _modules() -> list[tuple[str, str, str]]:
    """[(id, 模組名, 參數)]。"""
    try:
        result = _run(["list", "short", "modules"])
    except (OSError, subprocess.SubprocessError):
        return []
    rows = []
    for line in result.stdout.splitlines():
        parts = line.split("\t")
        if len(parts) >= 2:
            rows.append((parts[0], parts[1], parts[2] if len(parts) > 2 else ""))
    return rows


def virtual_status() -> dict:
    """虛擬喇叭與虛擬麥克風是否已經存在。"""
    names = {r.name for r in refresh_routes()}
    return {"sink": SINK_NAME in names, "source": SOURCE_NAME in names}


def create_virtual_devices() -> dict:
    """建立虛擬喇叭與虛擬麥克風。可重複呼叫:已存在的不會再建。"""
    if not available():
        return {"ok": False,
                "message": "找不到 pactl,或音訊伺服器沒有回應。"
                           "請確認已安裝 PipeWire(含 pipewire-pulse)或 PulseAudio。"}
    status = virtual_status()
    errors: list[str] = []

    if not status["sink"]:
        # 模組參數是單一字串;描述含空白所以用單引號包起來,libpulse 的 modargs 看得懂
        result = _run(["load-module", "module-null-sink",
                       f"sink_name={SINK_NAME}", "rate=48000", "channels=2",
                       f"sink_properties=device.description='{SINK_LABEL}'"])
        if result.returncode != 0:
            errors.append(f"建立虛擬喇叭失敗:{result.stderr.strip() or result.stdout.strip()}")

    if not status["source"] and not errors:
        result = _run(["load-module", "module-remap-source",
                       f"master={SINK_NAME}.monitor", f"source_name={SOURCE_NAME}",
                       f"source_properties=device.description='{SOURCE_LABEL}'"])
        if result.returncode != 0:
            errors.append(f"建立虛擬麥克風失敗:{result.stderr.strip() or result.stdout.strip()}")

    if errors:
        return {"ok": False, "message": ";".join(errors)}
    return {"ok": True, "message": "虛擬喇叭與虛擬麥克風已就緒。",
            **virtual_status()}


def remove_virtual_devices() -> dict:
    """移除虛擬裝置。先拆麥克風(依附在喇叭的監聽上),再拆喇叭。"""
    if not available():
        return {"ok": False, "message": "找不到 pactl,或音訊伺服器沒有回應。"}
    removed = 0
    for module, marker in (("module-remap-source", f"source_name={SOURCE_NAME}"),
                           ("module-null-sink", f"sink_name={SINK_NAME}")):
        for module_id, name, args in _modules():
            if name == module and marker in args:
                if _run(["unload-module", module_id]).returncode == 0:
                    removed += 1
    return {"ok": True, "message": f"已移除 {removed} 個虛擬裝置模組。"}
