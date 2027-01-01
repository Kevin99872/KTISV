"""工作階段控制器 —— 把 IPC 指令接到音訊引擎上。

前端(Avalonia)只跟這一層對話,所有耗時工作(下載、解碼、Demucs)
都在背景執行緒跑,並以 ``progress`` 事件回報。
"""

from __future__ import annotations

import json
import os
import secrets
import threading
import time
import traceback

import numpy as np

from . import BLOCK_SIZE, SAMPLE_RATE, __version__
from .audio import devices as devices_mod
from .audio import usbmic, virtual_device
from .audio.engine import AudioEngine, EngineError
from .dsp.eq import DEFAULT_BANDS
from .ipc import IpcServer
from .media import ffmpeg as ffmpeg_mod
from .media import lyrics as lyrics_mod
from .media import onnx_separator as onnx_mod
from .media import procs
from .media import separator as separator_mod
from .media import youtube
from .paths import settings_path

MODE_REALTIME = "realtime"
MODE_DEMUCS = "demucs"
# 自訓模型(ONNX)。跟 demucs 一樣是離線分離,差別在模型是使用者自己訓的。
# 實測這個架構在 CPU 上只有 9.7x 實時(tiny),進不了音訊回呼,所以只做離線。
MODE_CUSTOM = "custom"

CALIBRATION_STALL_SECONDS = 5.0

# 離線分離同時要放原曲、人聲、伴奏與工作緩衝,一小時的歌峰值就有好幾 GB
SEPARATION_MAX_SECONDS = 3600


class Session:
    def __init__(self, host: str = "127.0.0.1", port: int = 0) -> None:
        self.engine = AudioEngine(SAMPLE_RATE, BLOCK_SIZE)
        self.token = secrets.token_hex(16)
        self.server = IpcServer(self._handle, host, port, self.token, log=self._log)

        self.separation_mode = MODE_REALTIME
        self.remove_vocals = False
        self.remove_instrumental = False
        self.demucs_model = separator_mod.DEFAULT_MODEL
        self.demucs_device = "auto"
        self.demucs_shifts = 0
        self.demucs_overlap = 0.25
        self.custom_model = ""          # 空字串 = 用最新的那個
        # 自訓模型之後的殘留人聲抑制強度(0–1)。預設關閉:只留樂器版的模型
        # 本身殘留已經很低(5 首未見歌曲實測 SIR 33.9 dB),後處理在低強度時
        # 伴奏掉的比殘留少的多(25% → 伴奏 −1.3 dB、殘留幾乎不變),
        # 要拉到 50% 以上才換得到明顯更乾淨(SIR 39.9 dB,伴奏 −2.2 dB)。
        # 所以留給「還聽得到人聲」的人自己往上調。
        self.custom_suppression = 0.0
        # 精修(人聲放大再推論 + 區段去相關):推論時間 ×2、伴奏殘留更少。
        # "auto" = 只有真的跑在 GPU 上才開(CPU 上 RoFormer 本來就不到即時,再 ×2 不實用)。
        self.custom_refine = "auto"      # "auto" | "on" | "off"
        self.download_options = youtube.DownloadOptions()

        self.media: youtube.MediaInfo | None = None
        self._load_thread: threading.Thread | None = None
        self._cancel = threading.Event()
        self._busy = False
        self._busy_stage = ""
        self._busy_progress = 0.0

        # ── 歌詞 ────────────────────────────────────────────────────────
        # 來源只有兩個:音檔旁的 .lrc/.srt,以及影片附帶的字幕。
        self.lyrics_enabled = True
        # 空字串 = 自動挑(照 PREFERRED_LANGUAGES)。使用者選過之後就固定
        # 用他選的,換歌也沿用 —— 會看日文字幕的人下一首多半還是要日文。
        self.lyrics_language = ""
        self.lyrics: dict | None = None
        self._lyrics_thread: threading.Thread | None = None
        self._lyrics_cancel = threading.Event()
        self._lyrics_lock = threading.Lock()

        # ── 影片畫面 / 預先下載 / 搜尋 ───────────────────────────────────
        self.video_enabled = True
        self.video_height = 480
        self._video_cancel = threading.Event()
        self._video_lock = threading.Lock()
        self._prefetch_cancel = threading.Event()
        self._prefetch_url = ""
        self._search_seq = 0

        self._tuning = False
        self._tune_thread: threading.Thread | None = None
        self._tune_cancel = threading.Event()
        # 「檢查是否在調校」與「動串流」要是同一個動作,多條連線才不會鑽空隙
        self._control_lock = threading.RLock()
        self._shutdown_lock = threading.RLock()
        self._calibrating = False
        self._calibration_cancelled = False

        self._stop = threading.Event()
        self._meter_thread: threading.Thread | None = None
        self._meter_hz = 25.0
        self._meters_enabled = True
        self._last_player_state: dict = {}

    # ── 啟動 / 關閉 ─────────────────────────────────────────────────────
    def start(self) -> int:
        port = self.server.start()
        self._meter_thread = threading.Thread(target=self._meter_loop,
                                              name="ktisv-meters", daemon=True)
        self._meter_thread.start()
        threading.Thread(target=self._clean_cache, name="ktisv-cache-clean",
                         daemon=True).start()
        threading.Thread(target=youtube.warm_up, name="ktisv-ytdlp-warmup",
                         daemon=True).start()
        return port

    def _clean_cache(self) -> None:
        try:
            removed = separator_mod.clean_stem_cache()
            if removed:
                self._log(f"清掉 {len(removed)} 份中斷留下的分離快取。")
            youtube.clean_video_cache()
        except Exception:
            self._log(traceback.format_exc())

    def shutdown(self) -> None:
        """可重複呼叫;後到的呼叫者會等到第一個做完(主執行緒靠這點不提早結束)。"""
        with self._shutdown_lock:
            self._cancel.set()
            self._stop.set()
            self._video_cancel.set()
            self._prefetch_cancel.set()
            # 調校中直接停串流的話,調校執行緒隨後又會把它開回來
            self._cancel_tuning(timeout=5.0)
            # 先收子行程:外部 Demucs / ffmpeg 不會因為引擎結束而自己停
            procs.kill_all()
            load = self._load_thread
            if load is not None and load is not threading.current_thread():
                load.join(timeout=2.0)
            procs.kill_all()
            try:
                self.engine.stop()
            except Exception:
                pass
            usbmic.stop()
            self.server.stop()

    def _cancel_tuning(self, timeout: float = 10.0) -> bool:
        """中斷自動調校並等它把串流還原完。回傳是否已經沒有調校在跑。"""
        self._tune_cancel.set()
        thread = self._tune_thread
        if thread is not None and thread is not threading.current_thread():
            thread.join(timeout)
            return not thread.is_alive()
        return True

    def _require_idle_audio(self) -> None:
        if self._tuning:
            raise RuntimeError("正在自動調校延遲,請等它完成(或按停止中斷)後再操作。")

    def wait(self) -> None:
        while not self._stop.is_set():
            time.sleep(0.25)

    # ── 推送迴圈 ────────────────────────────────────────────────────────
    def _meter_loop(self) -> None:
        interval = 1.0 / self._meter_hz
        tick = 0
        while not self._stop.is_set():
            time.sleep(interval)
            if self.server.client_count == 0:
                continue
            try:
                if self._meters_enabled:
                    self.server.broadcast("meters", self.engine.meter_snapshot())
                tick += 1
                if tick % 2 == 0:  # 約 12 Hz:播放位置與引擎統計(逐字歌詞要跟得上)
                    state = self.engine.player.state()
                    self.server.broadcast("player", state)
                    if state.get("finished") and not self._last_player_state.get("finished"):
                        self.server.broadcast("track_finished", state)
                    self._last_player_state = state
                if tick % 25 == 0:  # 1 Hz:整體狀態
                    self.server.broadcast("status", self.status())
            except Exception:
                self._log(traceback.format_exc())

    def _emit(self, event: str, data: object = None) -> None:
        self.server.broadcast(event, data)

    def _log(self, message: str) -> None:
        self._emit("log", {"message": message, "time": time.time()})

    def _progress(self, stage: str, value: float) -> None:
        self._busy_stage = stage
        self._busy_progress = value
        self._emit("progress", {"stage": stage, "value": round(value, 4),
                                "busy": self._busy})

    # ── 狀態 ────────────────────────────────────────────────────────────
    def status(self) -> dict:
        status = self.engine.status()
        status.update({
            "version": __version__,
            "separation_engine": self.separation_mode,
            "remove_vocals": self.remove_vocals,
            "remove_instrumental": self.remove_instrumental,
            "busy": self._busy,
            "stage": self._busy_stage,
            "progress": round(self._busy_progress, 4),
            "media": self.media.to_dict() if self.media else None,
            "ffmpeg": ffmpeg_mod.have_ffmpeg(),
            "eq_bands": list(DEFAULT_BANDS),
            "music_eq": self._eq_state("music"),
            "mic_eq": self._eq_state("mic"),
            "separator": self.engine.separator_info(),
            "demucs_python": separator_mod.resolve_python(),
            "demucs_model": self.demucs_model,
            "demucs_shifts": self.demucs_shifts,
            "demucs_overlap": self.demucs_overlap,
            # 銳利度只有頻譜分離器有;目前用的是 fast 時 separator_info 拿不到,
            # 但介面仍然要顯示得出使用者存過的值
            "separator_sharpness": self.engine._separators["quality"].sharpness,
            "custom_suppression": self.custom_suppression,
            "custom_refine": self.custom_refine,
        })
        return status

    # ── 指令分派 ────────────────────────────────────────────────────────
    def _handle(self, cmd: str, args: dict):
        handler = getattr(self, f"cmd_{cmd}", None)
        if handler is None:
            raise ValueError(f"未知的指令: {cmd}")
        return handler(args)

    # -- 基本 --
    def cmd_ping(self, args: dict) -> dict:
        return {"pong": time.time(), "version": __version__}

    def cmd_get_status(self, args: dict) -> dict:
        return self.status()

    def cmd_virtual_device(self, args: dict) -> dict:
        """虛擬麥克風:查詢 / 建立 / 移除。Linux 會真的動手,其他平台只回報說明。"""
        action = args.get("action", "status")
        if action in ("create", "remove"):
            with self._control_lock:
                self._require_idle_audio()
                result = getattr(virtual_device, action)()
                self.engine.rescan_devices(devices_mod.refresh)
            return result
        return virtual_device.info()

    def cmd_shutdown(self, args: dict) -> dict:
        threading.Timer(0.2, self.shutdown).start()
        return {"ok": True}

    # -- 裝置 --
    def cmd_get_devices(self, args: dict) -> dict:
        with self._control_lock:
            # 調校中重掃會弄壞正在量的串流;回傳目前的清單就好
            if args.get("refresh") and not self._tuning:
                self.engine.rescan_devices(devices_mod.refresh)
        result = devices_mod.list_devices()
        result["suggested_virtual"] = devices_mod.suggest_virtual_output(result)
        return result

    def cmd_set_devices(self, args: dict) -> dict:
        engine = self.engine
        with self._control_lock:
            self._require_idle_audio()
            if "headphone" in args:
                engine.headphone_device = _opt_int(args["headphone"])
            if "virtual" in args:
                engine.virtual_device = _opt_int(args["virtual"])
            if "mic" in args:
                engine.mic_device = _opt_int(args["mic"])
            if "mic_channels" in args:
                engine.mic_channels = max(1, min(2, int(args["mic_channels"])))
            if engine.running and args.get("restart", True):
                engine.restart()
        return self.status()

    def cmd_set_audio_options(self, args: dict) -> dict:
        """低延遲相關設定。兩者都要重開串流才生效。"""
        engine = self.engine
        with self._control_lock:
            self._require_idle_audio()
            if "exclusive_mode" in args:
                engine.exclusive_mode = bool(args["exclusive_mode"])
            if "blocksize" in args:
                engine.set_blocksize(int(args["blocksize"]))
            if engine.running and args.get("restart", True):
                engine.restart()
        return self.status()

    def cmd_start_calibration(self, args: dict) -> dict:
        """音遊式對時校準。播放期間會佔用耳機,所以進度另外用事件回報。"""
        with self._control_lock:
            self._require_idle_audio()
            if self._calibrating:
                raise RuntimeError("已經在校準中。")
            info = self.engine.start_calibration()
            self._calibrating = True
            self._calibration_cancelled = False
            threading.Thread(target=self._calibration_worker,
                             name="ktisv-calibrate", daemon=True).start()
        return info

    def cmd_cancel_calibration(self, args: dict) -> dict:
        self._calibration_cancelled = True
        self.engine.cancel_calibration()
        return {"cancelled": True}

    def _calibration_worker(self) -> None:
        """盯著校準跑完,把進度與結果推給前端。

        校準本身在音訊回呼裡進行,這裡只負責回報 —— 所以輪詢就夠了,
        不必在回呼裡碰任何同步物件。
        """
        try:
            progress, moved_at = None, time.monotonic()
            while True:
                state = self.engine.calibration_state()
                if not state.get("active") and not state.get("finished"):
                    if not self._calibration_cancelled:
                        # 不是使用者取消的(音訊停了):前端還在等,要告訴它
                        self._emit("calibration_failed", {"error": "音訊已停止,校準中斷。"})
                    return
                self._emit("calibration_progress", state)
                if state.get("finished"):
                    break
                # 裝置被拔掉時回呼不再進來,進度永遠不動 —— 不能就這樣卡住
                if state.get("progress") != progress:
                    progress, moved_at = state.get("progress"), time.monotonic()
                elif time.monotonic() - moved_at > CALIBRATION_STALL_SECONDS:
                    self.engine.cancel_calibration()
                    self._emit("calibration_failed", {"error": "音訊沒有回應,校準中斷。"})
                    return
                time.sleep(0.08)

            self._emit("calibration_done", self.engine.calibration_result())
        except Exception as exc:
            self._log(traceback.format_exc())
            self._emit("calibration_failed", {"error": str(exc)[:200]})
        finally:
            self._calibrating = False

    def cmd_set_mic_denoise(self, args: dict) -> dict:
        """麥克風降噪:電源哼聲陷波 + 嘶聲閘門。即時生效。"""
        return self.engine.set_mic_denoise(**args)

    def cmd_set_vc_sync(self, args: dict) -> dict:
        """送給 Discord 那一路的對時(毫秒,可正可負)。即時生效。"""
        applied = self.engine.set_vc_sync_ms(args.get("ms", 0.0))
        return {"vc_sync_ms": applied}

    def cmd_set_music_pitch(self, args: dict) -> dict:
        """升 key / 降 key。半音為單位,0 = 原調。"""
        return self.engine.set_music_pitch(args.get("semitones", 0.0))

    def cmd_set_mic_echo(self, args: dict) -> dict:
        """麥克風回音。所有欄位都是選填,沒帶的就維持原值。"""
        return self.engine.set_mic_echo(
            enabled=None if args.get("enabled") is None else bool(args["enabled"]),
            delay_ms=None if args.get("delay_ms") is None else float(args["delay_ms"]),
            feedback=None if args.get("feedback") is None else float(args["feedback"]),
            mix=None if args.get("mix") is None else float(args["mix"]),
            damping=None if args.get("damping") is None else float(args["damping"]),
        )

    def cmd_get_latency(self, args: dict) -> dict:
        return self.engine.latency_report()

    def cmd_tune_latency(self, args: dict) -> dict:
        """自動調校延遲。掃描期間會反覆開關串流,所以放到背景執行緒。"""
        target = float(args.get("target_ms", 30.0))
        allow_exclusive = bool(args.get("allow_exclusive", True))

        with self._control_lock:
            if self._tuning:
                raise RuntimeError("已經在調校中。")
            if self._calibrating:
                raise RuntimeError("正在校準對時,請先完成或取消校準。")
            self._tuning = True
            self._tune_cancel = threading.Event()
            self._tune_thread = threading.Thread(
                target=self._tune_worker, args=(target, allow_exclusive),
                name="ktisv-tune", daemon=True)
            self._tune_thread.start()
        return {"started": True, "target_ms": target}

    def _tune_worker(self, target: float, allow_exclusive: bool) -> None:
        try:
            result = self.engine.tune_latency(
                target_ms=target,
                allow_exclusive=allow_exclusive,
                cancel=self._tune_cancel,
                progress=lambda stage, value: self._emit(
                    "tune_progress", {"stage": stage, "value": round(value, 3)}))
            self._emit("tune_done", result)
        except Exception as exc:
            self._log(traceback.format_exc())
            self._emit("tune_failed", {"error": str(exc)[:200]})
        finally:
            self._tuning = False

    def cmd_engine_start(self, args: dict) -> dict:
        with self._control_lock:
            self._require_idle_audio()
            return self.engine.start()

    def cmd_engine_stop(self, args: dict) -> dict:
        # 「停止」任何時候都要有效:調校中就先中斷調校
        with self._control_lock:
            if self._tuning and not self._cancel_tuning():
                raise RuntimeError("自動調校還沒收尾(音訊裝置沒有回應),請稍後再按一次停止。")
            return self.engine.stop()

    def cmd_engine_restart(self, args: dict) -> dict:
        with self._control_lock:
            self._require_idle_audio()
            return self.engine.restart()

    # -- 混音 --
    def cmd_set_gain(self, args: dict) -> dict:
        name = args["name"]
        if "db" in args:
            self.engine.set_gain_db(name, float(args["db"]))
        else:
            self.engine.set_gain_linear(name, float(args["value"]))
        return {"name": name, "value": getattr(self.engine.params, name).target}

    def cmd_set_gains(self, args: dict) -> dict:
        for name, value in (args.get("db") or {}).items():
            self.engine.set_gain_db(name, float(value))
        for name, value in (args.get("linear") or {}).items():
            self.engine.set_gain_linear(name, float(value))
        return self.engine.params.as_dict()

    def cmd_set_meters(self, args: dict) -> dict:
        """要不要推送電平表。視窗縮小時沒人看,不必每秒送 25 次;播放位置與狀態照送。"""
        self._meters_enabled = bool(args["enabled"])
        return {"enabled": self._meters_enabled}

    def cmd_set_flag(self, args: dict) -> dict:
        self.engine.set_flag(args["name"], bool(args["value"]))
        return self.engine.params.as_dict()

    # -- 分離 --
    def cmd_set_separation(self, args: dict) -> dict:
        if "remove_vocals" in args:
            self.remove_vocals = bool(args["remove_vocals"])
        if "remove_instrumental" in args:
            self.remove_instrumental = bool(args["remove_instrumental"])
        self._apply_separation()
        return {"remove_vocals": self.remove_vocals,
                "remove_instrumental": self.remove_instrumental,
                "mode": self.engine.separator.mode}

    def cmd_set_separation_engine(self, args: dict) -> dict:
        mode = args.get("mode", MODE_REALTIME)
        if mode not in (MODE_REALTIME, MODE_DEMUCS, MODE_CUSTOM):
            raise ValueError(f"未知的分離引擎: {mode}")
        changed = mode != self.separation_mode
        self.separation_mode = mode
        if "model" in args:
            self.demucs_model = args["model"] or separator_mod.DEFAULT_MODEL
        if "device" in args:
            self.demucs_device = args["device"] or "auto"
        self._apply_separation()
        return {"mode": self.separation_mode, "reload_required":
                changed and self.media is not None}

    def cmd_set_separator_params(self, args: dict) -> dict:
        sep = self.engine.separator
        if "strength" in args:
            sep.strength = max(0.0, min(1.0, float(args["strength"])))
        if "low_cut" in args:
            sep.low_cut = float(args["low_cut"])
        if "high_cut" in args:
            sep.high_cut = float(args["high_cut"])
        if "sharpness" in args and hasattr(sep, "sharpness"):
            sep.sharpness = max(0.5, min(6.0, float(args["sharpness"])))
        return self.engine.separator_info()

    def cmd_set_separator_quality(self, args: dict) -> dict:
        """切換即時分離演算法(fast = 時域零延遲 / quality = 頻譜域)。"""
        return self.engine.set_separator_quality(args.get("quality", "quality"))

    def cmd_set_demucs_params(self, args: dict) -> dict:
        """Demucs 推論參數(UVR 暴露的也是這兩個)。

        改動後已載入的音源不會自動重跑 —— 參數已進快取鍵,重新載入才會生效。
        """
        if "shifts" in args:
            self.demucs_shifts = max(0, min(10, int(args["shifts"])))
        if "overlap" in args:
            self.demucs_overlap = max(0.05, min(0.9, float(args["overlap"])))
        return {"shifts": self.demucs_shifts, "overlap": self.demucs_overlap}

    def _apply_separation(self) -> None:
        realtime = (self.separation_mode == MODE_REALTIME)
        self.engine.apply_separation_flags(self.remove_vocals,
                                           self.remove_instrumental, realtime)

    # -- EQ --
    def _eq(self, target: str):
        if target == "music":
            return self.engine.music_eq
        if target == "mic":
            return self.engine.mic_eq
        raise ValueError(f"未知的 EQ: {target}")

    def _eq_state(self, target: str) -> dict:
        eq = self._eq(target)
        return {"target": target, "enabled": eq.enabled,
                "gains": eq.gains, "bands": eq.band_info(),
                "auto_headroom": eq.auto_headroom,
                "headroom_db": round(eq.headroom_db, 2)}

    def cmd_eq_set_band(self, args: dict) -> dict:
        """改單一頻段。gain / freq / q 都是選填,沒帶的就不動。"""
        eq = self._eq(args["target"])
        eq.set_band(
            int(args["index"]),
            gain=None if args.get("gain") is None else float(args["gain"]),
            freq=None if args.get("freq") is None else float(args["freq"]),
            q=None if args.get("q") is None else float(args["q"]),
        )
        return self._eq_state(args["target"])

    def cmd_eq_set_all(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        eq.set_gains(args["gains"])
        return {"target": args["target"], "gains": eq.gains}

    def cmd_eq_set_bands(self, args: dict) -> dict:
        """整組換掉頻段配置。``bands`` 是 {freq, gain, q} 的陣列。

        注意這會重建所有濾波器狀態 —— 是設定動作,不適合拿來當推桿的回呼。
        """
        eq = self._eq(args["target"])
        eq.set_bands(args["bands"])
        return self._eq_state(args["target"])

    def cmd_eq_add_band(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        index = eq.add_band(
            float(args.get("freq", 1000.0)),
            float(args.get("gain", 0.0)),
            None if args.get("q") is None else float(args["q"]),
        )
        return {**self._eq_state(args["target"]), "index": index}

    def cmd_eq_remove_band(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        eq.remove_band(int(args["index"]))
        return self._eq_state(args["target"])

    def cmd_eq_enable(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        # 不清濾波器狀態:EQ 自己會把增益平滑地收回 0 再旁通,
        # 在這裡清狀態反而會在停用的瞬間爆一聲。
        eq.enabled = bool(args["enabled"])
        return {"target": args["target"], "enabled": eq.enabled}

    def cmd_eq_set_headroom(self, args: dict) -> dict:
        """自動防削波:依 EQ 曲線的最高點把整體壓低同樣的量。"""
        eq = self._eq(args["target"])
        eq.auto_headroom = bool(args["enabled"])
        return self._eq_state(args["target"])

    def cmd_eq_reset(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        eq.reset()
        return {"target": args["target"], "gains": eq.gains}

    def cmd_eq_response(self, args: dict) -> dict:
        eq = self._eq(args["target"])
        freqs = np.logspace(np.log10(20.0), np.log10(20000.0),
                            int(args.get("points", 96)))
        return {"freqs": [round(f, 2) for f in freqs.tolist()],
                "db": [round(v, 3) for v in eq.response(freqs).tolist()],
                "headroom_db": round(eq.headroom_db, 2)}

    def cmd_eq_info(self, args: dict) -> dict:
        return {
            "bands": list(self.engine.music_eq.bands),
            "music": self._eq_state("music"),
            "mic": self._eq_state("mic"),
        }

    # -- 傳輸 --
    def cmd_transport(self, args: dict) -> dict:
        action = args.get("action", "toggle")
        player = self.engine.player
        if action == "play":
            player.play()
        elif action == "pause":
            player.pause()
        elif action == "stop":
            player.stop()
        elif action == "toggle":
            player.toggle()
        else:
            raise ValueError(f"未知的傳輸動作: {action}")
        return player.state()

    def cmd_seek(self, args: dict) -> dict:
        self.engine.player.seek(float(args["position"]))
        return self.engine.player.state()

    def cmd_set_loop(self, args: dict) -> dict:
        self.engine.player.loop = bool(args["value"])
        return self.engine.player.state()

    # -- 載入 --
    def cmd_load(self, args: dict) -> dict:
        if self._busy:
            raise RuntimeError("目前正在處理另一個音源,請先取消。")
        source = (args.get("source") or "").strip()
        if not source:
            raise ValueError("請提供 YouTube 網址或本機音訊檔路徑。")
        autoplay = bool(args.get("autoplay", True))

        # 每次載入用新的旗標:被丟下的下載執行緒握著舊的,不會被這次清掉
        self._cancel = threading.Event()
        self._busy = True
        # 正在預抓的就是這首:讓它抓完,載入會接手同一個檔案;不是就讓出頻寬
        if self._prefetch_url != youtube.canonical_url(source):
            self._prefetch_cancel.set()
        with self._video_lock:
            self._video_cancel.set()
        self._load_thread = threading.Thread(
            target=self._load_worker, args=(source, autoplay),
            name="ktisv-load", daemon=True)
        self._load_thread.start()
        return {"started": True, "source": source}

    def cmd_cancel_load(self, args: dict) -> dict:
        self._cancel.set()
        return {"cancelled": True}

    # -- 搜尋 --
    def cmd_library(self, args: dict) -> dict:
        """本機已經留存的歌(不連網路)。"""
        return {"results": youtube.library()}

    def cmd_search(self, args: dict) -> dict:
        """關鍵字搜尋。網路等待放到背景,結果以 search_results 事件送回。

        若同步等在這裡,這個連線的後續指令(推桿、勾選框)會全部排在後面,
        搜尋的一兩秒內操作會像卡住一樣。
        """
        query = (args.get("query") or "").strip()
        if not query:
            raise ValueError("請輸入要搜尋的關鍵字。")
        limit = int(args.get("limit", 12))
        self._search_seq += 1

        threading.Thread(
            target=self._search_worker, args=(query, limit, self._search_seq),
            name="ktisv-search", daemon=True).start()
        return {"started": True, "query": query}

    def _search_worker(self, query: str, limit: int, seq: int) -> None:
        try:
            results = youtube.search(query, limit, self.download_options)
            if seq != self._search_seq:
                return              # 使用者已經改搜別的,晚到的結果不能蓋掉新的
            self._emit("search_results", {
                "query": query,
                "results": [r.to_dict() for r in results],
            })
            if results and not self._busy:
                # 多半會點第一首,先解析好可以省掉點下去之後的兩三秒。
                # 只做一首:短時間解析太多支會被 YouTube 限流
                try:
                    youtube.fetch_info(results[0].url, self.download_options)
                except Exception:
                    pass            # 真的點了會再試並回報原因
        except Exception as exc:
            if seq != self._search_seq:
                return
            self._log(traceback.format_exc())
            self._emit("search_failed", {"query": query, "error": str(exc)})

    def _load_worker(self, source: str, autoplay: bool) -> None:
        try:
            ffmpeg_mod.ffmpeg_path()        # 沒有 ffmpeg 就別白下載了(例外帶安裝方式)

            if youtube.is_url(source):
                self._progress("解析網址", 0.02)
                if self.lyrics_enabled:
                    # 字幕和音訊同時抓,載入完成時歌詞通常已經在快取裡
                    threading.Thread(
                        target=self._prefetch_lyrics, args=(source,),
                        name="ktisv-lyrics-prefetch", daemon=True).start()
                info = youtube.download_audio(
                    source, self.download_options,
                    progress=lambda stage, v: self._progress(stage, 0.02 + v * 0.38),
                    cancel=self._cancel.is_set)
            else:
                if not os.path.isfile(source):
                    raise FileNotFoundError(f"找不到檔案: {source}")
                info = youtube.local_file_info(source)
                self._progress("讀取本機檔案", 0.40)

            self._check_cancel()
            self._progress("解碼音訊", 0.45)
            mode = self.separation_mode
            if mode in (MODE_DEMUCS, MODE_CUSTOM):
                # 分離器會自己解碼成模型要的取樣率,這裡先解一份只是多佔一首歌的記憶體
                length = info.duration or ffmpeg_mod.probe_duration(info.path)
                if length > SEPARATION_MAX_SECONDS:
                    raise RuntimeError("模型分離最長支援 1 小時,再長會用光記憶體。"
                                       "請改用「即時中央消除」,或選較短的版本。")
                stems = self._run_demucs(info) if mode == MODE_DEMUCS else self._run_custom(info)
            else:
                stems = {"mix": ffmpeg_mod.decode_to_array(
                    info.path, SAMPLE_RATE, 2, cancel=self._cancel.is_set)}
                self._progress("準備即時分離", 0.9)
            if not info.duration:
                info.duration = max(map(len, stems.values())) / SAMPLE_RATE

            self._check_cancel()
            player = self.engine.player
            if self.engine.running and player.playing:
                # 前一首還在放:先讓它走完 8 ms 的淡出再換,不要從波形中間一刀切斷
                player.pause()
                time.sleep(0.03)
            player.load(stems, title=info.title)
            self.media = info
            self._apply_separation()

            self._progress("就緒", 1.0)
            self._emit("loaded", {"media": info.to_dict(),
                                  "player": self.engine.player.state(),
                                  "waveform": self.engine.player.waveform(),
                                  "engine": self.separation_mode})
            if autoplay and self.engine.running:
                self.engine.player.play()

            # 歌詞在背景取得 —— 播放不等它。線上字幕查詢要走網路,
            # 沒有理由讓使用者盯著進度條等。
            if self.lyrics_enabled:
                self._start_lyrics_job(info)
            else:
                self._drop_lyrics()     # 不能讓上一首的歌詞留著
            self._start_video_job(info)
        except Exception as exc:
            # 分離器(Demucs / Mel-Band / ONNX)中途被取消時丟的是它們自己的例外,
            # 不是 _Cancelled —— 看旗標才分得出「使用者取消」和「真的失敗」
            if isinstance(exc, _Cancelled) or self._cancel.is_set():
                self._emit("load_cancelled", {"source": source})
                self._progress("已取消", 0.0)
            else:
                self._log(traceback.format_exc())
                self._emit("load_failed", {"source": source, "error": str(exc)})
                self._progress("失敗", 0.0)
        finally:
            self._busy = False
            self._emit("progress", {"stage": self._busy_stage,
                                    "value": self._busy_progress, "busy": False})

    # ── 影片畫面(背景取得,不阻擋播放)────────────────────────────────
    def _start_video_job(self, info: youtube.MediaInfo | None) -> None:
        """取得目前這首的畫面。聲音已經在播了,畫面好了再接上去。"""
        with self._video_lock:
            self._video_cancel.set()
            cancel = self._video_cancel = threading.Event()
        if info is None or not self.video_enabled:
            self._emit("video", {"state": "none"})
            return
        self._emit("video", {"state": "loading", "url": info.webpage_url,
                             "thumbnail": info.thumbnail})
        threading.Thread(target=self._video_worker, args=(info, cancel),
                         name="ktisv-video", daemon=True).start()

    def _video_worker(self, info: youtube.MediaInfo, cancel: threading.Event) -> None:
        def publish(data: dict) -> None:
            with self._video_lock:
                if not cancel.is_set() and not self._stop.is_set():
                    self._emit("video", data)

        try:
            if info.webpage_url:
                last = [0.0]

                def progress(value: float) -> None:
                    if value - last[0] >= 0.05:
                        last[0] = value
                        publish({"state": "progress", "value": round(value, 3)})

                found = youtube.download_video(
                    info.webpage_url, self.download_options, self.video_height,
                    progress, cancel.is_set).to_dict()
            else:
                size = ffmpeg_mod.probe_video(info.path)
                if size is None:
                    publish({"state": "none"})
                    return
                found = {"path": info.path, **size}
            publish({"state": "ready", "ffmpeg": ffmpeg_mod.ffmpeg_path(),
                     "url": info.webpage_url, **found})
        except youtube.YoutubeCancelled:
            pass
        except Exception as exc:
            if not cancel.is_set():
                self._log(traceback.format_exc())
            publish({"state": "failed", "reason": str(exc)[:200]})

    def cmd_set_video_options(self, args: dict) -> dict:
        """要不要顯示影片畫面、畫質多高。改了就對目前這首立刻生效。"""
        before = (self.video_enabled, self.video_height)
        if "enabled" in args:
            self.video_enabled = bool(args["enabled"])
        if "height" in args:
            height = int(args["height"])
            if height not in youtube.VIDEO_HEIGHTS:
                raise ValueError(f"不支援的畫質: {height}")
            self.video_height = height
        if (self.video_enabled, self.video_height) != before and self.media is not None:
            self._start_video_job(self.media)
        return {"enabled": self.video_enabled, "height": self.video_height}

    # ── 預先下載下一首 ──────────────────────────────────────────────────
    def cmd_prefetch(self, args: dict) -> dict:
        """歌單的下一首先抓下來,換歌時就不用等網路。失敗不吵使用者。"""
        source = (args.get("source") or "").strip()
        if self._busy or not youtube.is_url(source):
            return {"started": False}
        url = youtube.canonical_url(source)
        if url == self._prefetch_url and not self._prefetch_cancel.is_set():
            return {"started": False}
        self._prefetch_cancel.set()
        cancel = self._prefetch_cancel = threading.Event()
        self._prefetch_url = url
        threading.Thread(target=self._prefetch_worker, args=(url, cancel),
                         name="ktisv-prefetch", daemon=True).start()
        return {"started": True}

    def _prefetch_worker(self, url: str, cancel: threading.Event) -> None:
        try:
            youtube.download_audio(url, self.download_options, cancel=cancel.is_set)
            if not cancel.is_set() and self.lyrics_enabled:
                self._prefetch_lyrics(url)
        except Exception:
            cancel.set()                # 讓下一次還能再試

    def _prefetch_lyrics(self, url: str) -> None:
        try:
            lyrics_mod.fetch_youtube(url, self.download_options, self.lyrics_language)
        except Exception:
            pass                        # 正式的歌詞工作會再試並回報原因

    # ── 歌詞(背景取得,不阻擋播放)──────────────────────────────────
    def _start_lyrics_job(self, info: youtube.MediaInfo, refresh: bool = False) -> None:
        """啟動背景歌詞工作。

        會取消前一首還在跑的工作 —— 使用者已經換歌了,舊的結果沒有意義,
        還可能覆蓋掉新歌的歌詞。

        不等舊執行緒結束(它多半卡在網路上,等了只是把指令通道堵住)——
        發布結果時會在同一把鎖裡檢查取消旗標,舊結果蓋不進來。
        """
        cancel = self._drop_lyrics()
        self._emit("lyrics_status", {"state": "searching", "title": info.title})

        self._lyrics_thread = threading.Thread(
            target=self._lyrics_worker, args=(info, cancel, refresh),
            name="ktisv-lyrics", daemon=True)
        self._lyrics_thread.start()

    def _drop_lyrics(self) -> threading.Event:
        """作廢目前的歌詞與進行中的工作,回傳下一個工作用的取消旗標。"""
        with self._lyrics_lock:
            self._lyrics_cancel.set()
            self._lyrics_cancel = threading.Event()
            self.lyrics = None
            return self._lyrics_cancel

    def _lyrics_worker(self, info: youtube.MediaInfo,
                       cancel: threading.Event, refresh: bool = False) -> None:
        def cancelled() -> bool:
            return cancel.is_set() or self._stop.is_set()

        try:
            found = lyrics_mod.load_for_media(
                info.path, info.webpage_url, self.download_options,
                self.lyrics_language, refresh)
            with self._lyrics_lock:
                if cancelled():
                    return

                if not found.is_empty:
                    self.lyrics = found.to_dict()
                    self._emit("lyrics", self.lyrics)
                else:
                    available = list(found.available)
                    reason = "找不到歌詞。可以把同名的 .lrc / .srt / .ass 檔放在音檔旁邊。"
                    if available:
                        reason = ("這個語言沒有字幕。可以在上面改選其他語言,"
                                  "或把同名的 .lrc / .srt / .ass 檔放在音檔旁邊。")
                    self._emit("lyrics_status", {
                        "state": "none",
                        "reason": reason,
                        "available": available,
                    })
        except Exception as exc:
            if not cancelled():
                self._log(traceback.format_exc())
                self._emit("lyrics_status",
                           {"state": "failed", "reason": str(exc)[:200]})

    def cmd_get_lyrics(self, args: dict) -> dict:
        """取得目前的歌詞。``refresh`` 會重新抓一次。"""
        if args.get("refresh") and self.media:
            self._start_lyrics_job(self.media, refresh=True)
            return {"state": "searching"}
        return self.lyrics or {"lines": [], "count": 0, "source": "", "synced": False}

    def cmd_set_lyrics_options(self, args: dict) -> dict:
        """歌詞設定。改語言會立刻重新抓一次。"""
        refetch = False
        if "enabled" in args:
            self.lyrics_enabled = bool(args["enabled"])
        if "language" in args:
            language = str(args["language"] or "")
            if language != self.lyrics_language:
                self.lyrics_language = language
                refetch = True

        if refetch and self.lyrics_enabled and self.media is not None:
            self._start_lyrics_job(self.media)

        return {"enabled": self.lyrics_enabled,
                "language": self.lyrics_language}

    def _run_demucs(self, info: youtube.MediaInfo) -> dict:
        if self.demucs_model == "melband_roformer":
            self._progress("Mel-Band RoFormer 分離中", 0.5)
        else:
            self._progress("Demucs 分離中(第一次會下載模型)", 0.5)
        stems = separator_mod.separate(
            info.path,
            samplerate=SAMPLE_RATE,
            model=self.demucs_model,
            device=self.demucs_device,
            shifts=self.demucs_shifts,
            overlap=self.demucs_overlap,
            progress=lambda stage, v: self._progress(stage, 0.5 + v * 0.45),
            cancel=self._cancel.is_set,
        )
        return {"vocals": stems.vocals, "instrumental": stems.instrumental}

    def _run_custom(self, info: youtube.MediaInfo) -> dict:
        """用自訓的 ONNX 模型分離。"""
        model = self.custom_model
        cpu_fallback = None
        if not model:
            found = onnx_mod.list_models()
            if not found:
                raise RuntimeError(
                    "沒有可用的自訓模型。請改選 Demucs 或即時分離;或把 .onnx 模型放進 "
                    f"{onnx_mod.models_dir()},就會出現在選單裡。")
            model = found[0]["path"]      # list_models 已排好:有 GPU 時 GPU 優先模型在前,其餘最新的在前
            # 預設挑到的是 GPU 優先模型(RoFormer,CPU 上不到即時)時,備一個 CPU 也跑得動的,
            # 萬一 GPU 自檢沒過、掉到 CPU,就改用它,而不是用 CPU 硬跑 GPU 模型
            if found[0].get("gpu_preferred"):
                cpu_fallback = next((m["path"] for m in found if not m.get("gpu_preferred")), None)

        self._progress("自訓模型分離中", 0.5)
        stems = onnx_mod.separate(
            info.path,
            model_path=model,
            samplerate=SAMPLE_RATE,
            suppression=self.custom_suppression,
            progress=lambda stage, v: self._progress(stage, 0.5 + v * 0.45),
            cancel=self._cancel.is_set,
            cpu_fallback_model=cpu_fallback,
            refine={"on": True, "off": False}.get(self.custom_refine),    # auto → None
        )
        return {"vocals": stems.vocals, "instrumental": stems.instrumental}

    # -- 自訓模型 --
    def cmd_list_custom_models(self, args: dict) -> dict:
        ok, why = onnx_mod.available()
        return {"available": ok, "reason": why,
                "dir": onnx_mod.models_dir(),
                "models": onnx_mod.list_models(),
                "selected": self.custom_model,
                "suppression": self.custom_suppression,
                "refine": self.custom_refine}

    def cmd_set_custom_params(self, args: dict) -> dict:
        """自訓模型的後處理參數。改了之後已載入的歌要重新載入才會反映。"""
        if args.get("suppression") is not None:
            self.custom_suppression = max(0.0, min(1.0, float(args["suppression"])))
        if args.get("refine") is not None:
            mode = str(args["refine"]).lower()
            if mode not in ("auto", "on", "off"):
                raise ValueError(f"refine 只能是 auto / on / off,收到 {args['refine']!r}")
            self.custom_refine = mode
        return {"suppression": self.custom_suppression, "refine": self.custom_refine}

    def cmd_set_custom_model(self, args: dict) -> dict:
        path = (args.get("path") or "").strip()
        if path and not os.path.isfile(path):
            raise FileNotFoundError(f"找不到模型:{path}")
        self.custom_model = path
        return {"selected": self.custom_model}

    def _check_cancel(self) -> None:
        if self._cancel.is_set():
            raise _Cancelled()

    # -- Demucs 設定 --
    def cmd_demucs_probe(self, args: dict) -> dict:
        return separator_mod.probe(args.get("python") or None)

    def cmd_melband_status(self, args: dict) -> dict:
        """Mel-Band RoFormer 能不能用(套件與權重),以及權重該放哪裡。"""
        from .media import melband
        ok, why = melband.available()
        backend, device = melband._backend() if ok else ("", "")
        return {"available": ok, "reason": why, "checkpoint": melband.checkpoint_path() or "",
                "models_dir": melband.models_dir(), "backend": backend, "device": device}

    def cmd_set_demucs_python(self, args: dict) -> dict:
        separator_mod.set_python(args.get("path") or "")
        return separator_mod.probe()

    # -- 下載設定 --
    def cmd_set_download_options(self, args: dict) -> dict:
        if "cookies_from_browser" in args:
            self.download_options.cookies_from_browser = args["cookies_from_browser"] or ""
        if "proxy" in args:
            self.download_options.proxy = args["proxy"] or ""
        return {"cookies_from_browser": self.download_options.cookies_from_browser,
                "proxy": self.download_options.proxy}

    # -- 設定檔 --
    def cmd_save_settings(self, args: dict) -> dict:
        data = args.get("data")
        if data is None:
            data = self._snapshot_settings()
        path = settings_path()
        # 先寫暫存檔再改名:寫到一半被關掉的話,原本的設定檔還在
        partial = path + ".part"
        try:
            with open(partial, "w", encoding="utf-8") as fh:
                json.dump(data, fh, ensure_ascii=False, indent=2)
            os.replace(partial, path)
        finally:
            if os.path.exists(partial):
                os.remove(partial)
        return {"path": path}

    def cmd_load_settings(self, args: dict) -> dict:
        path = settings_path()
        if not os.path.isfile(path):
            return {}
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh)

    def cmd_restore_settings(self, args: dict) -> dict:
        """讀回 settings.json 並**套用到引擎上**。前端啟動時呼叫一次。

        跟 load_settings 的差別:那個只把檔案內容交出去,這個真的套用。放在引擎端
        是因為只有這裡知道每個值該交給誰,前端套完只要照 get_status 更新畫面。

        逐段套用、各自容錯:檔案可能是舊版存的(缺欄位)、被手改過、或裡面的
        裝置與模型已經不在了。一段壞掉不該讓其他設定跟著回不來。
        """
        try:
            data = self.cmd_load_settings({})
        except (OSError, ValueError) as exc:
            return {"restored": False, "errors": [f"讀不到設定檔: {exc}"]}
        if not isinstance(data, dict) or not data:
            return {"restored": False, "errors": []}

        errors: list[str] = []
        for name, apply in (
            ("裝置", self._restore_devices_idle),
            ("推桿與開關", self._restore_params),
            ("EQ", self._restore_eq),
            ("效果", self._restore_effects),
            ("分離", self._restore_separation),
        ):
            try:
                apply(data)
            except Exception as exc:
                self._log(traceback.format_exc())
                errors.append(f"{name}: {exc}")
        return {"restored": True, "errors": errors}

    def _restore_devices_idle(self, data: dict) -> None:
        with self._control_lock:
            self._require_idle_audio()
            self._restore_devices(data)

    def _restore_devices(self, data: dict) -> None:
        """依**名稱**找回裝置。

        裝置編號是 PortAudio 當下列舉的順序,插拔耳機或重開機就可能整排位移,
        照舊編號套回去會安靜地接到別的裝置上。名稱找不到時維持目前的選擇。
        """
        saved = data.get("devices") or {}
        names = saved.get("names")
        if not isinstance(names, dict):
            return                      # 舊版存檔只有編號,不冒險套用
        listing = devices_mod.list_devices()
        for role, attr, kind in (("headphone", "headphone_device", "outputs"),
                                 ("virtual", "virtual_device", "outputs"),
                                 ("mic", "mic_device", "inputs")):
            if role not in names:
                continue
            wanted = names[role]
            if not wanted:              # 存的就是「不使用」
                setattr(self.engine, attr, None)
                continue
            matches = [d["index"] for d in listing[kind] if d["name"] == wanted]
            if matches:
                # 同名裝置有好幾個時,原本的編號還在其中就沿用它
                previous = saved.get(role)
                setattr(self.engine, attr,
                        previous if previous in matches else matches[0])

    def _restore_params(self, data: dict) -> None:
        for key, value in (data.get("params") or {}).items():
            current = getattr(self.engine.params, key, None)
            # monitor_send 是校對時用的暫時開關,校完就該關掉,不跟著存檔回來
            if current is None or key == "monitor_send":
                continue
            if isinstance(current, bool):
                self.engine.set_flag(key, bool(value))
            else:
                self.engine.set_gain_linear(key, float(value))

    def _restore_eq(self, data: dict) -> None:
        for target in ("music", "mic"):
            eq = self._eq(target)
            bands = data.get(f"{target}_eq")
            if bands:
                eq.set_bands(bands)
            options = data.get(f"{target}_eq_options") or {}
            if "enabled" in options:
                eq.enabled = bool(options["enabled"])
            if "auto_headroom" in options:
                eq.auto_headroom = bool(options["auto_headroom"])

    def _restore_effects(self, data: dict) -> None:
        if "vc_sync_ms" in data:
            self.engine.set_vc_sync_ms(data["vc_sync_ms"])
        if "music_pitch" in data:
            self.engine.set_music_pitch(data["music_pitch"])
        echo = data.get("mic_echo")
        if echo:
            self.cmd_set_mic_echo(echo)
        denoise = data.get("mic_denoise")
        if denoise:
            keys = ("enabled", "gate_enabled", "highpass_hz", "hum_hz",
                    "auto_hum", "margin_db", "reduction_db")
            self.engine.set_mic_denoise(**{k: denoise[k] for k in keys if k in denoise})

    def _restore_separation(self, data: dict) -> None:
        separator = data.get("separator") or {}
        if separator.get("quality"):
            self.engine.set_separator_quality(separator["quality"])
        self.cmd_set_separator_params(
            {k: separator[k] for k in ("strength", "low_cut", "high_cut")
             if k in separator})
        if separator.get("sharpness") is not None:
            self.engine._separators["quality"].sharpness = max(
                0.5, min(6.0, float(separator["sharpness"])))

        self.cmd_set_demucs_params(data.get("demucs") or {})
        self.demucs_model = (data.get("demucs") or {}).get("model") or self.demucs_model
        custom = data.get("custom") or {}
        model = custom.get("model") or ""
        if not model or os.path.isfile(model):    # 模型檔被移走就維持「用最新的」
            self.custom_model = model
        self.cmd_set_custom_params(custom)

        if "remove_vocals" in data:
            self.remove_vocals = bool(data["remove_vocals"])
        if "remove_instrumental" in data:
            self.remove_instrumental = bool(data["remove_instrumental"])
        mode = data.get("separation_engine")
        if mode in (MODE_REALTIME, MODE_DEMUCS, MODE_CUSTOM):
            self.separation_mode = mode
        self._apply_separation()

    def _snapshot_settings(self) -> dict:
        engine = self.engine
        chosen = {"headphone": engine.headphone_device,
                  "virtual": engine.virtual_device,
                  "mic": engine.mic_device}
        try:
            listing = devices_mod.list_devices()
            known = {d["index"]: d["name"]
                     for d in listing["inputs"] + listing["outputs"]}
        except Exception:
            known = {}
        names = {role: "" if index is None else known.get(index)
                 for role, index in chosen.items()}
        info = engine.separator_info()
        return {
            "devices": {
                **chosen,
                # 查不到名稱的裝置就不寫,還原時維持當下的選擇
                "names": {r: n for r, n in names.items() if n is not None},
            },
            "params": engine.params.as_dict(),
            "vc_sync_ms": engine.vc_sync_ms,
            "music_pitch": engine.music_pitch.semitones,
            "mic_echo": engine.mic_echo.as_dict(),
            # 存整組頻段而不只是增益 —— 頻率與 Q 現在也是使用者調的東西,
            # 只存增益的話,下次讀回來會套到完全不同的頻率上。
            "music_eq": engine.music_eq.band_info(),
            "mic_eq": engine.mic_eq.band_info(),
            "music_eq_options": {"enabled": engine.music_eq.enabled,
                                 "auto_headroom": engine.music_eq.auto_headroom},
            "mic_eq_options": {"enabled": engine.mic_eq.enabled,
                               "auto_headroom": engine.mic_eq.auto_headroom},
            "mic_denoise": engine.mic_denoise.as_dict(),
            "separator": {"quality": info["quality"], "strength": info["strength"],
                          "low_cut": info["low_cut"], "high_cut": info["high_cut"],
                          "sharpness": engine._separators["quality"].sharpness},
            "demucs": {"shifts": self.demucs_shifts, "overlap": self.demucs_overlap,
                       "model": self.demucs_model},
            "custom": {"model": self.custom_model,
                       "suppression": self.custom_suppression,
                       "refine": self.custom_refine},
            "separation_engine": self.separation_mode,
            "remove_vocals": self.remove_vocals,
            "remove_instrumental": self.remove_instrumental,
        }


class _Cancelled(Exception):
    pass


def _opt_int(value) -> int | None:
    if value is None or value == "" or (isinstance(value, int) and value < 0):
        return None
    return int(value)
