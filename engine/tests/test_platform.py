"""多平台支援的離線測試 —— 不開任何音訊裝置,也不需要真的有 Linux / macOS。

    python -m tests.test_platform        (在 engine 目錄下執行)

Linux 的部分用一個假的 pactl(記憶體裡的小狀態機)驗證:建立 / 移除虛擬裝置的
指令順序、重複呼叫不會重複建立、串流導向時環境變數的設定與還原。
真正在 PipeWire / PulseAudio 上能不能出聲,要在實機上測。
"""

from __future__ import annotations

import contextlib
import json
import os
import re
import subprocess
import sys
import tempfile
import types

from ktisv_engine import paths
from ktisv_engine.audio import devices, pulse, virtual_device

FAILURES: list[str] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    mark = "ok  " if condition else "FAIL"
    print(f"  [{mark}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


class FakePactl:
    """記憶體裡的 pactl:只實作 KTISV 會用到的指令。"""

    def __init__(self) -> None:
        self.calls: list[list[str]] = []
        self.next_module = 100
        self.modules: list[tuple[str, str, str]] = []     # (id, 名稱, 參數)
        self.sinks = {"alsa_output.pci.analog": "Built-in Audio Analog Stereo"}
        self.sources = {
            "alsa_input.pci.analog": ("Built-in Audio Analog Stereo", None),
            "alsa_output.pci.analog.monitor":
                ("Monitor of Built-in Audio Analog Stereo", "alsa_output.pci.analog"),
        }
        self.default_sink = "alsa_output.pci.analog"
        self.default_source = "alsa_input.pci.analog"
        self.fail_load: str | None = None

    def done(self, out: str = "", code: int = 0, err: str = ""):
        return subprocess.CompletedProcess([], code, out, err)

    def __call__(self, args: list[str], timeout: float = 5.0):
        self.calls.append(list(args))
        if args == ["info"]:
            return self.done(f"Default Sink: {self.default_sink}\n"
                             f"Default Source: {self.default_source}\n")
        if args[:2] == ["--format=json", "list"]:
            if args[2] == "sinks":
                return self.done(json.dumps([
                    {"name": n, "description": d,
                     "sample_specification": "float32le 2ch 48000Hz"}
                    for n, d in self.sinks.items()]))
            return self.done(json.dumps([
                {"name": n, "description": d, "monitor_of_sink": m,
                 "sample_specification": "s16le 2ch 44100Hz"}
                for n, (d, m) in self.sources.items()]))
        if args[:3] == ["list", "short", "modules"]:
            return self.done("".join(f"{i}\t{n}\t{a}\n" for i, n, a in self.modules))
        if args[0] == "load-module":
            module, *params = args[1:]
            if self.fail_load == module:
                return self.done(code=1, err="Failure: Module initialization failed")
            opts = dict(p.split("=", 1) for p in params)
            label = (opts.get("sink_properties") or opts.get("source_properties") or "")
            label = label.split("=", 1)[-1].strip("'")
            if module == "module-null-sink":
                self.sinks[opts["sink_name"]] = label
                self.sources[opts["sink_name"] + ".monitor"] = (
                    "Monitor of " + label, opts["sink_name"])
            elif module == "module-remap-source":
                self.sources[opts["source_name"]] = (label, None)
            self.modules.append((str(self.next_module), module, " ".join(params)))
            self.next_module += 1
            return self.done(str(self.next_module - 1) + "\n")
        if args[0] == "unload-module":
            for entry in list(self.modules):
                if entry[0] == args[1]:
                    self.modules.remove(entry)
                    _, module, params = entry
                    if module == "module-null-sink":
                        name = re.search(r"sink_name=(\S+)", params).group(1)
                        self.sinks.pop(name, None)
                        self.sources.pop(name + ".monitor", None)
                    else:
                        self.sources.pop(re.search(r"source_name=(\S+)", params).group(1), None)
            return self.done()
        return self.done(code=1, err="unknown command")


@contextlib.contextmanager
def fake_linux(fake: FakePactl):
    saved = (pulse._run, pulse.sys, pulse.shutil)
    pulse._run = fake
    pulse.sys = types.SimpleNamespace(platform="linux")
    pulse.shutil = types.SimpleNamespace(which=lambda name: "/usr/bin/pactl")
    try:
        yield
    finally:
        pulse._run, pulse.sys, pulse.shutil = saved
        pulse._routes.clear()


class RealOsProxy:
    """paths.py 只看 os.name;其餘原樣轉給真的 os。"""

    def __init__(self, name: str) -> None:
        self.name = name

    def __getattr__(self, item):
        return getattr(os, item)


def test_pulse_listing() -> None:
    print("\nLinux:列舉 sink / source")
    fake = FakePactl()
    with fake_linux(fake):
        check("pactl 可用時 available() 為真", pulse.available())
        routes = pulse.refresh_routes()
        check("合成編號從 PULSE_BASE 起跳且互不相同",
              all(r.index >= pulse.PULSE_BASE for r in routes)
              and len({r.index for r in routes}) == len(routes))
        by_name = {r.name: r for r in routes}
        check("預設輸出入有標出來",
              by_name["alsa_output.pci.analog"].is_default
              and by_name["alsa_input.pci.analog"].is_default)
        check("sink 的監聽來源標為 monitor",
              by_name["alsa_output.pci.analog.monitor"].is_monitor
              and not by_name["alsa_input.pci.analog"].is_monitor)
        check("取樣率與聲道從 sample_specification 解析",
              by_name["alsa_input.pci.analog"].samplerate == 44100
              and by_name["alsa_output.pci.analog"].samplerate == 48000
              and by_name["alsa_output.pci.analog"].channels == 2)

        listing = devices.list_devices()
        check("清單只有 PulseAudio 的項目",
              {d["hostapi"] for d in listing["outputs"] + listing["inputs"]} == {"PulseAudio"})
        check("錄音清單不含 sink 的監聽來源",
              [d["name"] for d in listing["inputs"]] == ["Built-in Audio Analog Stereo"],
              str([d["name"] for d in listing["inputs"]]))
        check("還沒建虛擬裝置時偵測不到", not listing["has_virtual_input"])
        check("hostapi_name 認得合成編號",
              devices.hostapi_name(listing["outputs"][0]["index"]) == "PulseAudio")
        check("describe 不丟例外",
              "PulseAudio" in devices.describe(listing["outputs"][0]["index"]))


def test_pulse_virtual_devices() -> None:
    print("\nLinux:建立 / 移除虛擬裝置")
    fake = FakePactl()
    with fake_linux(fake):
        result = pulse.create_virtual_devices()
        check("建立成功", result["ok"] and result["sink"] and result["source"], str(result))
        loads = [c for c in fake.calls if c[0] == "load-module"]
        check("先建喇叭再建麥克風",
              [c[1] for c in loads] == ["module-null-sink", "module-remap-source"])
        check("描述含空白時用單引號包住",
              "sink_properties=device.description='KTISV Virtual Speaker'" in loads[0]
              and "source_properties=device.description='KTISV Virtual Mic'" in loads[1])
        check("麥克風接在喇叭的監聽上",
              f"master={pulse.SINK_NAME}.monitor" in loads[1])

        again = pulse.create_virtual_devices()
        check("重複呼叫不會重複建立",
              again["ok"] and len([c for c in fake.calls if c[0] == "load-module"]) == 2)

        listing = devices.list_devices()
        names = [d["name"] for d in listing["outputs"] + listing["inputs"]]
        check("清單看得到 KTISV 的兩個裝置",
              "KTISV Virtual Speaker" in names and "KTISV Virtual Mic" in names, str(names))
        check("KTISV 自己喇叭的監聽來源不列在錄音清單",
              not any("Monitor of KTISV" in n for n in names), str(names))
        check("兩端都有才算虛擬麥克風就緒",
              listing["has_virtual_input"] and listing["has_virtual_output"])
        check("家族只認成 KTISV,不會誤認成 Virtual Audio Driver",
              listing["virtual_families"] == ["KTISV Virtual Devices"],
              str(listing["virtual_families"]))
        suggested = devices.suggest_virtual_output(listing)
        picked = pulse.get_route(suggested)
        check("自動挑的虛擬輸出是 KTISV 的喇叭",
              picked is not None and picked.name == pulse.SINK_NAME)

        removed = pulse.remove_virtual_devices()
        unloads = [c for c in fake.calls if c[0] == "unload-module"]
        check("移除時先拆麥克風再拆喇叭",
              removed["ok"] and len(unloads) == 2
              and fake.modules == [] and pulse.SINK_NAME not in fake.sinks)

    fake = FakePactl()
    fake.fail_load = "module-remap-source"
    with fake_linux(fake):
        result = pulse.create_virtual_devices()
        check("建立失敗時回報原因而不丟例外",
              not result["ok"] and "麥克風" in result["message"], str(result))


def test_stream_target() -> None:
    print("\nLinux:開串流時導向指定的喇叭 / 麥克風")
    fake = FakePactl()
    with fake_linux(fake):
        pulse.create_virtual_devices()
        listing = devices.list_devices()
        sink = next(d for d in listing["outputs"] if d["name"] == "KTISV Virtual Speaker")
        mic = next(d for d in listing["inputs"] if d["name"] == "KTISV Virtual Mic")

        saved_bridge = pulse.bridge_index
        pulse.bridge_index = lambda kind: 7 if kind == "output" else 8
        os.environ.pop("PULSE_SINK", None)
        os.environ["PULSE_SOURCE"] = "原本的來源"
        try:
            with devices.stream_target(sink["index"]) as target:
                check("輸出:換成橋接裝置並設 PULSE_SINK",
                      target == 7 and os.environ.get("PULSE_SINK") == pulse.SINK_NAME)
            check("離開後 PULSE_SINK 還原為未設定", "PULSE_SINK" not in os.environ)

            with devices.stream_target(mic["index"]) as target:
                check("輸入:換成橋接裝置並設 PULSE_SOURCE",
                      target == 8 and os.environ.get("PULSE_SOURCE") == pulse.SOURCE_NAME)
            check("離開後 PULSE_SOURCE 還原成原值",
                  os.environ.get("PULSE_SOURCE") == "原本的來源")

            try:
                with devices.stream_target(sink["index"]):
                    raise ValueError("開串流失敗")
            except ValueError:
                pass
            check("開串流失敗時環境變數也會還原", "PULSE_SINK" not in os.environ)

            with devices.stream_target(3) as target:
                check("一般的 PortAudio 編號原樣放行", target == 3
                      and "PULSE_SINK" not in os.environ)

            pulse.bridge_index = lambda kind: None
            try:
                with devices.stream_target(sink["index"]):
                    pass
                check("缺橋接裝置時要有清楚的錯誤", False)
            except RuntimeError as exc:
                check("缺橋接裝置時要有清楚的錯誤", "pipewire-alsa" in str(exc))
        finally:
            pulse.bridge_index = saved_bridge
            os.environ.pop("PULSE_SOURCE", None)


def test_other_platforms() -> None:
    print("\n其他平台")
    check("Windows / macOS 上 pulse 不啟用(沒有 linux 平台)", not pulse.available()
          if not sys.platform.startswith("linux") else True)

    names = [{"name": "BlackHole 2ch"}, {"name": "MacBook Pro Microphone"}]
    check("macOS:認得 BlackHole", devices.detect_families(names) == ["BlackHole"])
    check("BlackHole 被當成虛擬裝置", devices._looks_virtual("BlackHole 16ch"))
    listing_outputs = [
        {"index": 0, "name": "MacBook Pro Speakers", "virtual": False,
         "hostapi": "Core Audio"},
        {"index": 1, "name": "BlackHole 2ch", "virtual": True, "hostapi": "Core Audio"},
    ]
    picked = devices.suggest_virtual_output({"outputs": listing_outputs, "inputs": []})
    check("macOS:自動挑 BlackHole 當虛擬輸出", picked == 1)

    saved = virtual_device.platform_kind
    try:
        virtual_device.platform_kind = lambda: "macos"
        info = virtual_device.info()
        check("macOS:給出安裝指令與網址",
              info["install_command"] == "brew install blackhole-2ch"
              and info["url"].startswith("https://") and info["automatic"] is False)
        check("macOS:不會假裝能建立裝置", virtual_device.create()["ok"] is False)
        check("Linux 以外不自動建立", virtual_device.ensure_on_startup() is None)

        virtual_device.platform_kind = lambda: "windows"
        check("Windows:回報需要驅動", virtual_device.info()["platform"] == "windows")
    finally:
        virtual_device.platform_kind = saved

    check("Windows 的 Cable 家族照舊",
          devices.detect_families([{"name": "CABLE Input (VB-Audio Virtual Cable)"}])
          == ["VB-CABLE"])
    check("沒有 pactl 時 Linux 退回 ALSA 清單(主要 host API 不符時原樣保留)",
          devices._primary_only([{"hostapi": "ALSA", "name": "x"}])[0]["name"] == "x")


def test_paths() -> None:
    print("\n資料夾位置")
    saved_env = {k: os.environ.get(k) for k in
                 ("KTISV_DATA_DIR", "XDG_DATA_HOME", "HOME", "USERPROFILE")}
    saved_os, saved_sys = paths.os, paths.sys
    try:
        with tempfile.TemporaryDirectory() as home:
            os.environ.pop("KTISV_DATA_DIR", None)
            os.environ["HOME"] = os.environ["USERPROFILE"] = home

            paths.os, paths.sys = RealOsProxy("posix"), types.SimpleNamespace(platform="darwin")
            mac = paths.app_data_dir()
            check("macOS:~/Library/Application Support/KTISV",
                  mac == os.path.join(home, "Library", "Application Support", "KTISV"), mac)

            paths.sys = types.SimpleNamespace(platform="linux")
            os.environ.pop("XDG_DATA_HOME", None)
            linux = paths.app_data_dir()
            check("Linux:預設 ~/.local/share/KTISV",
                  linux == os.path.join(home, ".local", "share", "KTISV"), linux)

            os.environ["XDG_DATA_HOME"] = os.path.join(home, "xdg")
            check("Linux:尊重 XDG_DATA_HOME",
                  paths.app_data_dir() == os.path.join(home, "xdg", "KTISV"))

            os.environ["KTISV_DATA_DIR"] = os.path.join(home, "custom")
            check("KTISV_DATA_DIR 優先",
                  paths.app_data_dir() == os.path.join(home, "custom"))
    finally:
        paths.os, paths.sys = saved_os, saved_sys
        for key, value in saved_env.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value


def main() -> int:
    test_pulse_listing()
    test_pulse_virtual_devices()
    test_stream_target()
    test_other_platforms()
    test_paths()
    if FAILURES:
        print(f"\n{len(FAILURES)} 項未通過: " + ", ".join(FAILURES))
        return 1
    print("\n全部通過。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
