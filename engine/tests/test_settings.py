"""設定存檔與還原的往返測試 —— 不開任何音訊裝置。

    python -m tests.test_settings        (在 engine 目錄下執行)
"""

from __future__ import annotations

import json
import os
import sys
import tempfile

FAILURES: list[str] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    mark = "ok  " if condition else "FAIL"
    print(f"  [{mark}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


def close(a, b, tol: float = 1e-6) -> bool:
    if isinstance(a, dict):
        return a.keys() == b.keys() and all(close(a[k], b[k], tol) for k in a)
    if isinstance(a, list):
        return len(a) == len(b) and all(close(x, y, tol) for x, y in zip(a, b))
    if isinstance(a, float):
        return abs(a - b) <= tol
    return a == b


def fake_devices(outputs: list[tuple[int, str]], inputs: list[tuple[int, str]]):
    def listing() -> dict:
        return {"outputs": [{"index": i, "name": n} for i, n in outputs],
                "inputs": [{"index": i, "name": n} for i, n in inputs]}
    return listing


def change_everything(session) -> None:
    """把每一類設定都改成非預設值。"""
    engine = session.engine
    engine.headphone_device, engine.virtual_device, engine.mic_device = 3, None, 7
    engine.set_gain_db("music_fader", -12.0)
    engine.set_gain_db("send_mic_monitor", -60.0)
    engine.set_flag("monitor_self", True)
    engine.set_flag("monitor_send", True)
    session.cmd_eq_add_band({"target": "music", "freq": 1500.0, "gain": 4.0, "q": 3.0})
    session.cmd_eq_set_band({"target": "mic", "index": 2, "gain": -5.0})
    session.cmd_eq_enable({"target": "mic", "enabled": False})
    session.cmd_eq_set_headroom({"target": "music", "enabled": False})
    engine.set_vc_sync_ms(-85.0)
    engine.set_music_pitch(-3)
    engine.set_mic_echo(enabled=True, delay_ms=260.0, feedback=0.5, mix=0.4, damping=0.2)
    engine.set_mic_denoise(enabled=True, gate_enabled=False, hum_hz=60.0,
                           margin_db=9.0, reduction_db=25.0)
    session.cmd_set_separator_params({"strength": 0.7, "low_cut": 220.0,
                                      "high_cut": 7000.0, "sharpness": 3.5})
    engine.set_separator_quality("fast")
    session.cmd_set_demucs_params({"shifts": 2, "overlap": 0.5})
    session.cmd_set_custom_params({"suppression": 0.6, "refine": "off"})
    session.cmd_set_separation({"remove_vocals": True})
    session.cmd_set_separation_engine({"mode": "custom"})


def main() -> int:
    with tempfile.TemporaryDirectory() as folder:
        os.environ["KTISV_DATA_DIR"] = folder
        from ktisv_engine import session as session_mod
        from ktisv_engine.paths import settings_path

        devices = session_mod.devices_mod
        devices.list_devices = fake_devices([(3, "耳機 A")], [(7, "麥克風 B")])

        print("沒有存檔")
        result = session_mod.Session().cmd_restore_settings({})
        check("回報沒有還原、不算錯誤",
              result == {"restored": False, "errors": []}, str(result))

        print("往返")
        source = session_mod.Session()
        change_everything(source)
        source.cmd_save_settings({})
        saved = source._snapshot_settings()

        # 重開機之後裝置編號位移,名稱不變
        devices.list_devices = fake_devices([(0, "別的喇叭"), (9, "耳機 A")],
                                            [(3, "別的麥克風"), (11, "麥克風 B")])
        target = session_mod.Session()
        result = target.cmd_restore_settings({})
        check("還原沒有錯誤", result == {"restored": True, "errors": []}, str(result))
        found = (target.engine.headphone_device, target.engine.mic_device)
        check("裝置依名稱找回,不是照舊編號", found == (9, 11), str(found))
        check("存成「不使用」的裝置仍是不使用", target.engine.virtual_device is None)
        check("校對用的 monitor_send 不跟著回來",
              target.engine.params.monitor_send is False)

        again = target._snapshot_settings()
        for key in saved:
            if key in ("devices", "params"):
                continue
            same = close(saved[key], again.get(key))
            check(f"{key} 一致", same,
                  "" if same else f"{saved[key]} != {again.get(key)}")
        expected = {**saved["params"], "monitor_send": False}
        check("推桿與開關一致", close(expected, again["params"]))

        print("壞掉的存檔")
        with open(settings_path(), "w", encoding="utf-8") as handle:
            json.dump({"music_eq": [{"freq": "亂寫"}], "vc_sync_ms": 40.0,
                       "custom": {"model": "Z:/不存在.onnx"}}, handle)
        broken = session_mod.Session()
        result = broken.cmd_restore_settings({})
        check("有一段壞掉時,其他段照樣還原",
              broken.engine.vc_sync_ms == 40.0 and len(result["errors"]) == 1,
              str(result["errors"]))
        check("不存在的模型不套用", broken.custom_model == "")

        with open(settings_path(), "w", encoding="utf-8") as handle:
            handle.write("{ 不是 json")
        result = session_mod.Session().cmd_restore_settings({})
        check("檔案不是 JSON 時不丟例外",
              result["restored"] is False and bool(result["errors"]), str(result))

    if FAILURES:
        print(f"{len(FAILURES)} 項未通過: " + ", ".join(FAILURES))
        return 1
    print("全部通過。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
