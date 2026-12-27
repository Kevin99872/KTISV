"""音訊裝置列舉與虛擬音效卡偵測。"""

from __future__ import annotations

import sys

import sounddevice as sd

from . import pulse, usbmic

PREFERRED_HOSTAPIS = ("Windows WASAPI", "Core Audio", "PulseAudio",
                      "Windows DirectSound", "MME", "ALSA")

# 只列 WASAPI 的裝置 —— 目標是讓清單長得跟 Windows 的音效設定一樣簡潔。
#
# PortAudio 會把同一個端點在**每個** host API 底下各列一次。這台機器上
# 17 個「輸入裝置」其實只有 3 支真的麥克風,其餘全是同一支的重複項:
#
#   MME              走 legacy waveOut,系統必定多插一層重取樣,延遲高、
#                    音質隨端點設定飄,而且裝置名稱被截到 31 個字元
#                    (「Microphone Array on SoundWire D」)
#   DirectSound      同樣是相容層,沒有任何優勢
#   WDM-KS           直接接驅動的 KS pin,繞過整個 Windows 音訊引擎。
#                    它列出來的多半不是使用者認得的「麥克風」而是驅動內部
#                    的 pin —— 實測 8 個 WDM-KS 輸入裡有 Headset Earphone
#                    與 Speaker 被當成「輸入」列出來(那是監聽 pin),
#                    選了只會錄到無聲。而且 KS 是獨佔的,開了別的程式就搶不到。
#
# WASAPI 是 Windows 現在的原生音訊 API,音效控制台看到的每一個端點都在
# 這裡,所以濾掉其他三個不會讓任何真實裝置消失,只會讓重複項消失。
#
# 使用者從清單裡選到哪一份純屬運氣,選錯就得回控制台調參數 —— 這正是
# 「每次都要重調」的來源。直接不給選,問題就不存在。
#
# 其他平台的對應:macOS 只有 Core Audio 一個;Linux 的 ALSA 只會列出 pulse /
# pipewire 這類橋接 PCM,真正的喇叭與麥克風要靠 pactl(見 pulse.py),
# 那邊產生的項目 host API 叫 "PulseAudio"。沒有 pactl 時一個都不符合,
# _primary_only 會原樣退回 ALSA 的清單。
PRIMARY_HOSTAPI = ("Windows WASAPI" if sys.platform == "win32"
                   else "Core Audio" if sys.platform == "darwin"
                   else "PulseAudio")

VIRTUAL_HINTS = (
    # VB-Audio 家族
    "cable input", "cable output", "vb-audio", "vb audio", "voicemeeter",
    "virtual cable", "virtual audio cable", "vac ",
    # VirtualDrivers/Virtual-Audio-Driver(開源,MIT)
    "virtual audio", "virtual speaker", "virtual mic",
    # JannesP/AudioMirror
    "audio mirror", "audiomirror",
    # KTISV 在 Linux 自己建立的虛擬喇叭與麥克風(見 pulse.py)
    "ktisv virtual", "ktisv_",
    # 其他常見虛擬音訊裝置
    "blackhole", "soundflower", "loopback", "obs virtual",
    "wave link", "nvidia broadcast", "steam streaming",
)

# 已知驅動家族:顯示名稱 → 可辨識的名稱關鍵字。
# 給引導畫面顯示「偵測到 X」,也用來判斷該家族是否兩端俱全。
KNOWN_FAMILIES = (
    ("KTISV Virtual Devices", ("ktisv virtual", "ktisv_")),
    ("VB-CABLE", ("cable input", "cable output")),
    ("BlackHole", ("blackhole",)),                  # macOS,開源
    ("VoiceMeeter", ("voicemeeter",)),
    # 注意:這裡不能用寬鬆的 "virtual audio",否則 VAC 的
    # "Line 1 (Virtual Audio Cable)" 會被誤標成這個家族。
    ("Virtual Audio Driver", ("virtual speaker", "virtual mic",
                              "virtual audio driver")),
    ("AudioMirror", ("audio mirror", "audiomirror")),
    ("Elgato Wave Link", ("wave link",)),
    ("NVIDIA Broadcast", ("nvidia broadcast",)),
    ("VAC", ("vac ", "virtual audio cable")),
)

# KTISV 要寫入的那一端(虛擬「喇叭」)的名稱關鍵字,依偏好排序。
_OUTPUT_PRIORITY = (
    "ktisv virtual speaker",  # Linux:KTISV 自己建立的
    "cable input",            # VB-CABLE(Windows 的必要元件)
    "ktisv virtual mic",      # Windows:舊版裝過的 KTISV USB 麥克風
    "blackhole",              # macOS
    "voicemeeter input",
    "voicemeeter aux input",
    "virtual speaker",        # Virtual-Audio-Driver
    "virtual audio",
    "audio mirror",           # AudioMirror
    "wave link",              # Elgato
    "nvidia broadcast",
)


def _hostapi_name(index: int) -> str:
    try:
        return sd.query_hostapis(index)["name"]
    except Exception:
        return "?"


def refresh() -> None:
    """讓 PortAudio 重新掃描裝置(插拔耳機後呼叫)。"""
    try:
        sd._terminate()
        sd._initialize()
    except Exception:
        pass


def list_devices() -> dict:
    """回傳所有輸入 / 輸出裝置,附上 host API 與虛擬音效卡標記。"""
    inputs: list[dict] = []
    outputs: list[dict] = []
    usbmic.wait_started()

    try:
        default_in, default_out = sd.default.device
    except Exception:
        default_in = default_out = -1

    for index, dev in enumerate(sd.query_devices()):
        host = _hostapi_name(dev["hostapi"])
        entry = {
            "index": index,
            "name": dev["name"],
            "hostapi": host,
            "samplerate": int(dev["default_samplerate"]),
            "virtual": _looks_virtual(dev["name"]),
            # 清單濾到只剩 WASAPI 之後,標上 host API 是純粹的雜訊 ——
            # 每一列都印同一個字。跟 Windows 的音效設定一樣,只顯示名字。
            "label": dev["name"],
        }
        if dev["max_input_channels"] > 0:
            inputs.append({**entry, "channels": dev["max_input_channels"],
                           "default": index == default_in})
        if dev["max_output_channels"] > 0:
            outputs.append({**entry, "channels": dev["max_output_channels"],
                            "default": index == default_out})

    if pulse.available():
        # Linux:ALSA 只有橋接 PCM,改用 pactl 列出的真實喇叭與麥克風
        inputs, outputs = _pulse_devices()

    families = detect_families(inputs + outputs)
    # 家族偵測在過濾之前做:被濾掉的重複項目不影響「裝了哪些驅動」的判斷。
    inputs = _primary_only(inputs)
    outputs = _primary_only(outputs)
    own_mic = usbmic.ready()
    if sys.platform == "win32":
        # 自己的虛擬麥克風不能再當輸入:選了就是把輸出接回輸入。Windows 又常把
        # 新接上的麥克風設成預設,留在清單裡會被自動選中。
        inputs = [d for d in inputs if d["hostapi"] == pulse.HOSTAPI
                  or usbmic.DEVICE_NAME not in d["name"]]
    if own_mic:
        outputs.append(_usb_mic_entry())
        if "KTISV Virtual Devices" not in families:
            families.insert(0, "KTISV Virtual Devices")
    return {
        "inputs": _sorted(inputs),
        "outputs": _sorted(outputs),
        "hostapis": [h["name"] for h in sd.query_hostapis()],
        # 輸出端 = KTISV 要寫入的虛擬喇叭
        "has_virtual_output": any(d["virtual"] for d in outputs),
        # 輸入端 = Discord 要選的虛擬麥克風。兩者都有才算真的可用,
        # 所以引導畫面看的是這個。
        "has_virtual_input": own_mic or any(d["virtual"] for d in inputs),
        "virtual_families": families,
    }


def _usb_mic_entry() -> dict:
    return {"index": usbmic.DEVICE_INDEX, "name": usbmic.DEVICE_NAME,
            "hostapi": usbmic.HOSTAPI, "samplerate": usbmic.SAMPLERATE,
            "virtual": True, "label": usbmic.DEVICE_NAME,
            "channels": usbmic.CHANNELS, "default": False}


def _pulse_devices() -> tuple[list[dict], list[dict]]:
    """把 pactl 的 sink / source 轉成跟 PortAudio 清單同樣形狀的項目。"""
    inputs: list[dict] = []
    outputs: list[dict] = []
    for route in pulse.refresh_routes():
        entry = {
            "index": route.index,
            "name": route.label,
            "hostapi": pulse.HOSTAPI,
            "samplerate": route.samplerate,
            "virtual": _looks_virtual(route.label) or _looks_virtual(route.name),
            "label": route.label,
            "channels": route.channels,
            "default": route.is_default,
        }
        if route.kind == "output":
            outputs.append(entry)
        elif not route.is_monitor or (entry["virtual"]
                                      and "ktisv" not in route.name.lower()):
            # 一般喇叭的監聽來源不是麥克風,不列。例外:別人建的虛擬喇叭,它的
            # 監聽常被拿來當虛擬麥克風(Linux 上很常見的做法)。KTISV 自己的
            # 喇叭監聽則不列 —— 它跟「KTISV Virtual Mic」是同一份聲音,只會選錯。
            inputs.append(entry)
    return inputs, outputs


def hostapi_name(index: int | None) -> str:
    """裝置所屬的 host API 名稱;查不到回傳空字串。"""
    if index is None:
        return ""
    if index == usbmic.DEVICE_INDEX:
        return usbmic.HOSTAPI
    if pulse.is_route(index):
        return pulse.HOSTAPI if pulse.get_route(index) else ""
    try:
        return sd.query_hostapis(sd.query_devices(index)["hostapi"])["name"]
    except Exception:
        return ""


def default_samplerate(index: int) -> int:
    route = pulse.get_route(index)
    if route is not None:
        return route.samplerate
    return int(sd.query_devices(index)["default_samplerate"])


def stream_target(index: int):
    """開串流時用的 context manager;見 pulse.stream_target。"""
    return pulse.stream_target(index)


def detect_families(devices: list[dict]) -> list[str]:
    """從裝置名稱認出已安裝了哪些虛擬音訊驅動家族。"""
    lowered = [d["name"].lower() for d in devices]
    # KTISV 自己的裝置叫 "KTISV Virtual Speaker / Mic",名稱裡有 "virtual speaker"
    # 會被「Virtual Audio Driver」的關鍵字誤認 —— 比對其他家族時先把它們排除。
    foreign = [n for n in lowered if "ktisv" not in n]
    found: list[str] = []
    for label, hints in KNOWN_FAMILIES:
        pool = lowered if label.startswith("KTISV") else foreign
        if any(hint in name for name in pool for hint in hints):
            found.append(label)
    return found


def _sorted(items: list[dict]) -> list[dict]:
    def key(item: dict):
        try:
            rank = PREFERRED_HOSTAPIS.index(item["hostapi"])
        except ValueError:
            rank = len(PREFERRED_HOSTAPIS)
        return (rank, item["name"].lower())

    return sorted(items, key=key)


def _looks_virtual(name: str) -> bool:
    lowered = name.lower()
    return any(hint in lowered for hint in VIRTUAL_HINTS)


def _primary_only(items: list[dict]) -> list[dict]:
    """只保留 PRIMARY_HOSTAPI 的裝置。見該常數上方的說明。

    保險:該方向若一個 WASAPI 裝置都沒有就原樣退回。非 Windows 平台
    (Core Audio / ALSA)本來就不會有 "Windows WASAPI",不能把清單清空。
    """
    kept = [d for d in items if d["hostapi"] == PRIMARY_HOSTAPI]
    return kept if kept else items


def suggest_virtual_output(devices: dict | None = None) -> int | None:
    """猜一個最可能是「送進 Discord 的虛擬喇叭」的輸出裝置。

    以 _OUTPUT_PRIORITY 的順序比對,讓不同驅動家族都能被自動選中;
    WASAPI 的同名裝置優先(延遲較低)。
    """
    devices = devices or list_devices()
    candidates = [d for d in devices["outputs"] if d["virtual"]]
    if not candidates:
        return None

    def rank(item: dict) -> tuple[int, int]:
        name = item["name"].lower()
        for i, wanted in enumerate(_OUTPUT_PRIORITY):
            if wanted in name:
                return (i, 0 if item["hostapi"] == "Windows WASAPI" else 1)
        return (len(_OUTPUT_PRIORITY),
                0 if item["hostapi"] == "Windows WASAPI" else 1)

    return min(candidates, key=rank)["index"]


def describe(index: int) -> str:
    if index == usbmic.DEVICE_INDEX:
        return usbmic.DEVICE_NAME
    route = pulse.get_route(index)
    if route is not None:
        return f"{route.label} ({pulse.HOSTAPI})"
    try:
        dev = sd.query_devices(index)
        return f"{dev['name']} ({_hostapi_name(dev['hostapi'])})"
    except Exception:
        return f"#{index}"
