"""虛擬麥克風 / 喇叭的跨平台入口。

三個平台的做法完全不同,這裡把差異收斂成同一組介面:

* **Windows** —— 需要核心驅動(VB-CABLE 或內建的 Virtual Audio Driver),安裝要
  系統管理員權限,由前端的 DriverInstaller 處理。引擎這邊只負責偵測。
* **Linux** —— 不需要驅動。PulseAudio / PipeWire 可以在執行時、不用 root 建立
  虛擬喇叭與虛擬麥克風,引擎啟動時自動建好(見 pulse.py)。
* **macOS** —— 要建立虛擬音效卡必須是經過簽章與公證的 AudioServerPlugIn,
  自己做需要 Apple 開發者帳號。改為偵測並引導安裝開源的 BlackHole。
"""

from __future__ import annotations

import os
import sys

from . import pulse

BLACKHOLE_URL = "https://existential.audio/blackhole/"
BLACKHOLE_BREW = "brew install blackhole-2ch"


def platform_kind() -> str:
    if sys.platform == "win32":
        return "windows"
    if sys.platform == "darwin":
        return "macos"
    if sys.platform.startswith("linux"):
        return "linux"
    return "other"


def info() -> dict:
    """目前平台怎麼取得虛擬麥克風,以及(若可判斷)是否已經備妥。"""
    kind = platform_kind()
    if kind == "linux":
        if not pulse.available():
            return {"platform": kind, "automatic": True, "ready": False,
                    "message": "找不到 pactl,或音訊伺服器沒有回應。請安裝 PipeWire"
                               "(含 pipewire-pulse)或 PulseAudio。"}
        status = pulse.virtual_status()
        ready = status["sink"] and status["source"]
        return {"platform": kind, "automatic": True, "ready": ready, **status,
                "message": "虛擬喇叭與虛擬麥克風已就緒。" if ready
                           else "尚未建立虛擬裝置。"}
    if kind == "macos":
        return {"platform": kind, "automatic": False, "ready": None,
                "install_command": BLACKHOLE_BREW, "url": BLACKHOLE_URL,
                "message": f"請安裝 BlackHole:{BLACKHOLE_BREW}"}
    if kind == "windows":
        return {"platform": kind, "automatic": False, "ready": None,
                "message": "要把聲音送給 Discord 需要虛擬音效卡驅動:用介面上的安裝引導,"
                           "或自行安裝 VB-CABLE(https://vb-audio.com/Cable/),"
                           "裝完按「重新整理」。沒裝也能用耳機聽與唱。"}
    return {"platform": kind, "automatic": False, "ready": None,
            "message": "這個平台沒有支援的虛擬音效卡。"}


def create() -> dict:
    if platform_kind() == "linux":
        return pulse.create_virtual_devices()
    return {"ok": False, **info()}


def remove() -> dict:
    if platform_kind() == "linux":
        return pulse.remove_virtual_devices()
    return {"ok": False, "message": "這個平台的虛擬裝置不是由 KTISV 建立的。"}


def ensure_on_startup() -> dict | None:
    """Linux:引擎啟動時自動建好虛擬裝置。失敗不影響引擎,只回報結果。

    設環境變數 KTISV_NO_VIRTUAL=1 可關閉(例如已經自己用 pw-loopback 建了裝置)。
    """
    if platform_kind() != "linux" or os.environ.get("KTISV_NO_VIRTUAL") == "1":
        return None
    try:
        return pulse.create_virtual_devices()
    except Exception as exc:                          # 絕不能讓引擎起不來
        return {"ok": False, "message": f"建立虛擬裝置時發生例外:{exc}"}
