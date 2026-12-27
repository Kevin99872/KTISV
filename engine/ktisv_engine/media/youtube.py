"""用 yt-dlp 取得影片的音訊軌。

只抓 bestaudio 的單一串流,不做 muxing,所以下載階段本身不需要 ffmpeg;
解碼交給 ``media.ffmpeg``。
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import threading
import time
from dataclasses import dataclass, field
from typing import Callable

from ..paths import cache_dir

_SAFE = re.compile(r"[^\w\-. ]+", re.UNICODE)


@dataclass
class MediaInfo:
    path: str
    title: str = ""
    duration: float = 0.0
    uploader: str = ""
    webpage_url: str = ""
    thumbnail: str = ""

    def to_dict(self) -> dict:
        return {
            "path": self.path,
            "title": self.title,
            "duration": self.duration,
            "uploader": self.uploader,
            "url": self.webpage_url,
            "thumbnail": self.thumbnail,
        }


@dataclass
class SearchResult:
    """搜尋結果的一筆。只做 flat 解析,不碰實際串流,所以很快。"""

    url: str
    title: str
    duration: float = 0.0
    uploader: str = ""
    video_id: str = ""
    thumbnail: str = ""
    view_count: int = 0

    @property
    def duration_text(self) -> str:
        if not self.duration:
            return "—"
        total = int(self.duration)
        hours, rest = divmod(total, 3600)
        minutes, seconds = divmod(rest, 60)
        if hours:
            return f"{hours}:{minutes:02d}:{seconds:02d}"
        return f"{minutes}:{seconds:02d}"

    def to_dict(self) -> dict:
        return {
            "url": self.url,
            "title": self.title,
            "duration": self.duration,
            "duration_text": self.duration_text,
            "uploader": self.uploader,
            "video_id": self.video_id,
            "thumbnail": self.thumbnail,
            "views": self.view_count,
        }


@dataclass
class DownloadOptions:
    cookies_from_browser: str = ""
    proxy: str = ""
    extra_args: list[str] = field(default_factory=list)


class YoutubeError(RuntimeError):
    pass


class YoutubeCancelled(YoutubeError):
    pass


# 同一個網址的下載共用同一組暫存檔。被取消的那次可能還卡在網路上沒收尾,
# 新的一次要等它放手,不能兩條執行緒寫同一個 .part
_STEM_LOCKS: dict[str, threading.Lock] = {}


# ── 影片資訊(音訊、字幕、影片畫面共用)────────────────────────────────
#
# 解析一支影片要 2–4 秒,是整個載入流程裡最久的固定成本。以前音訊抓一次、
# 字幕又抓一次;現在三者共用同一份結果,而且同時來要的人只會觸發一次解析。
_INFO_TTL = 3600.0              # 串流網址大約六小時失效,一小時內重用很安全
_INFO_LIMIT = 24
_INFO: dict[tuple, tuple[float, dict]] = {}
_INFO_LOCKS: dict[tuple, threading.Lock] = {}
_INFO_GUARD = threading.Lock()

_VIDEO_ID = re.compile(
    r"^https?://(?:(?:www|m|music)\.)?(?:youtube\.com/(?:watch\?(?:[^#]*&)?v=|shorts/|live/|embed/)"
    r"|youtu\.be/)([\w-]{11})(?![\w-])", re.IGNORECASE)


def video_id(url: str) -> str:
    """從各種寫法的 YouTube 網址取出影片代碼;不是單支影片就回空字串。"""
    match = _VIDEO_ID.match((url or "").strip())
    return match.group(1) if match else ""


def canonical_url(url: str) -> str:
    """同一支影片只有一種網址。

    分享連結帶的 ``&t=``、``&list=``、``youtu.be`` 短網址都指向同一首歌,
    不統一的話每種寫法各下載一份。
    """
    found = video_id(url)
    return f"https://www.youtube.com/watch?v={found}" if found else (url or "").strip()


def base_options(options: DownloadOptions | None) -> dict:
    """每一次呼叫 yt-dlp 都要帶的設定。"""
    opts: dict = {
        "quiet": True,
        "no_warnings": True,
        "noprogress": True,         # 進度走 progress_hooks,不要印到 stdout(前端會當成日誌)
        "noplaylist": True,
        # 網路半通不通時不能永遠掛著
        "socket_timeout": 20,
    }
    if options is not None and options.proxy:
        opts["proxy"] = options.proxy
    if options is not None and options.cookies_from_browser:
        opts["cookiesfrombrowser"] = (options.cookies_from_browser,)
    return opts


def warm_up() -> None:
    """先把 yt-dlp 載進來。第一次 import 要一兩秒,不該算在使用者的第一次搜尋上。"""
    try:
        import yt_dlp  # noqa: F401
    except ImportError:
        pass                    # 真的要用時會給出看得懂的錯誤


def _info_key(url: str, options: DownloadOptions | None) -> tuple:
    options = options or DownloadOptions()
    return canonical_url(url), options.proxy, options.cookies_from_browser


def forget_info(url: str, options: DownloadOptions | None = None) -> None:
    with _INFO_GUARD:
        _INFO.pop(_info_key(url, options), None)


def fetch_info(url: str, options: DownloadOptions | None = None) -> dict:
    """解析一支影片。短時間內重複要同一支會直接拿到上次的結果。"""
    from yt_dlp import YoutubeDL

    key = _info_key(url, options)
    with _INFO_GUARD:
        lock = _INFO_LOCKS.setdefault(key, threading.Lock())
    with lock:
        with _INFO_GUARD:
            hit = _INFO.get(key)
        if hit and time.monotonic() - hit[0] < _INFO_TTL:
            return hit[1]

        opts = base_options(options)
        opts["ignore_no_formats_error"] = True      # 只有字幕能用時也要拿得到字幕
        with YoutubeDL(opts) as ydl:
            info = ydl.extract_info(key[0], download=False)
            if info and info.get("_type") == "playlist":
                entries = [e for e in info.get("entries") or [] if e]
                if not entries:
                    raise YoutubeError("這個網址沒有可用的影片。")
                info = entries[0]
            if not info:
                raise YoutubeError("這個網址沒有可用的影片。")
            # 和 --load-info-json 同一條路:清掉上一次挑格式留下的痕跡
            info = YoutubeDL.sanitize_info(info, remove_private_keys=True)

        if info.get("is_live"):
            return info                             # 直播狀態隨時會變,不快取
        with _INFO_GUARD:
            _INFO[key] = (time.monotonic(), info)
            while len(_INFO) > _INFO_LIMIT:
                _INFO.pop(min(_INFO, key=lambda k: _INFO[k][0]))
        return info


def _download_with(info: dict, opts: dict) -> tuple[dict, str]:
    """用已經解析好的資訊直接下載,不再重新解析網址。"""
    from yt_dlp import YoutubeDL

    with YoutubeDL(opts) as ydl:
        done = ydl.process_ie_result(json.loads(json.dumps(info)), download=True)
        return done, ydl.prepare_filename(done)


def _meta_path(stem: str) -> str:
    return os.path.join(cache_dir("downloads"), f"{stem}.meta.json")


def _read_meta(stem: str) -> dict | None:
    """下載過的檔案旁邊有一份說明檔,有它就完全不必連網。"""
    try:
        with open(_meta_path(stem), encoding="utf-8") as handle:
            meta = json.load(handle)
        path = os.path.join(cache_dir("downloads"), os.path.basename(meta["file"]))
        if not os.path.isfile(path):
            return None
        meta["path"] = path
        os.utime(path)                              # 清快取時照「最近用過」排序
        return meta
    except (OSError, ValueError, KeyError, TypeError):
        return None


def library() -> list[dict]:
    """本機已經下載過的歌,最近用過的排前面。欄位和搜尋結果一樣,UI 直接沿用。"""
    folder = cache_dir("downloads")
    found = []
    for name in os.listdir(folder):
        if not re.fullmatch(r"[0-9a-f]{16}\.meta\.json", name):     # ``-v<高度>`` 是畫面檔
            continue
        try:
            with open(os.path.join(folder, name), encoding="utf-8") as handle:
                meta = json.load(handle)
            used = os.path.getmtime(os.path.join(folder, os.path.basename(meta["file"])))
            url = meta["url"]
            seconds = int(float(meta.get("duration") or 0))
        except (OSError, ValueError, KeyError, TypeError):
            continue
        minutes, rest = divmod(seconds, 60)
        found.append((used, {
            "url": url,
            "title": meta.get("title") or url,
            "duration": seconds,
            "duration_text": f"{minutes}:{rest:02d}" if seconds else "—",
            "uploader": meta.get("uploader") or "",
            "thumbnail": meta.get("thumbnail") or "",
        }))
    return [item for _, item in sorted(found, key=lambda x: x[0], reverse=True)]


def _write_meta(stem: str, path: str, data: dict) -> None:
    target = _meta_path(stem)
    partial = f"{target}.{threading.get_ident()}.part"
    try:
        with open(partial, "w", encoding="utf-8") as handle:
            json.dump({**data, "file": os.path.basename(path)}, handle, ensure_ascii=False)
        os.replace(partial, target)
    except OSError:
        pass                                        # 沒寫成只是下次要重新解析


def is_url(text: str) -> bool:
    return bool(re.match(r"^https?://", text.strip(), re.IGNORECASE))


def safe_name(text: str, limit: int = 60) -> str:
    cleaned = _SAFE.sub("_", text).strip().strip(".")
    return (cleaned or "audio")[:limit]



# 暫時性的失敗:重試通常就會過。YouTube 對「短時間抓很多首」會回 403 或
# 429,那不是影片有問題 —— 載一整個歌單很容易踩到。
_TRANSIENT = ("403", "429", "too many requests", "timed out", "timeout",
              "connection reset", "temporarily", "unable to download video data")

# 連不出去:跟「YouTube 擋下」是兩回事,要叫使用者檢查自己的網路
_NETWORK = ("getaddrinfo", "name resolution", "name or service not known",
            "nodename nor servname", "network is unreachable", "connection refused",
            "no route to host", "failed to resolve", "urlopen error",
            "timed out", "connection reset", "proxyerror", "unable to connect to proxy")

# 一看就知道重試也沒用的,直接翻成看得懂的話,不要讓使用者盯著英文堆疊。
_FATAL_HINTS = (
    ("sign in to confirm", "YouTube 要求登入驗證。請在設定裡指定要借用 Cookie 的瀏覽器。"),
    ("age-restricted", "這是年齡限制影片,需要登入才能取得。"),
    ("private video", "這是私人影片。"),
    ("members-only", "這是會員限定影片。"),
    # yt-dlp 的措辭不只一種:「Video unavailable」「This video is unavailable」
    # 「is not available in your country」都出現過,所以比對放寬到 unavailable。
    ("unavailable", "這支影片已被移除、設為私人,或在你的地區無法播放。"),
    ("is not available", "這支影片在你的地區無法播放。"),
    ("live event", "這是直播,無法當成音源下載。"),
)


def _describe_failure(message: str) -> tuple[str, bool]:
    """把 yt-dlp 的錯誤翻成人話。回傳 (訊息, 是否值得重試)。"""
    low = message.lower()
    if "certificate" in low:
        return ("無法驗證連線的安全憑證。請確認電腦的日期時間正確,"
                "或檢查防毒軟體/公司網路是否攔截了 HTTPS。"), False
    if "cookie" in low and ("could not" in low or "failed" in low):
        return ("讀不到瀏覽器的 Cookie。請先完全關閉那個瀏覽器再試,"
                "或在下載設定裡改選另一個瀏覽器/不使用。"), False
    if "http error" not in low and any(needle in low for needle in _NETWORK):
        return ("連不上 YouTube。請確認網路有通(可用瀏覽器開 youtube.com 測試);"
                "有設定代理伺服器的話也檢查它。本機音訊檔不需要網路,仍可直接載入。"), True
    if "service unavailable" in low or "http error 5" in low:
        return "YouTube 伺服器暫時有問題,請過幾分鐘再試。", True
    for needle, friendly in _FATAL_HINTS:
        if needle in low:
            return friendly, False
    if any(needle in low for needle in _TRANSIENT):
        return ("YouTube 暫時擋下了這次下載(通常是短時間內抓太多首)。"
                "已自動重試數次仍失敗,請等一兩分鐘再試。"), True
    return ("下載失敗。YouTube 改版時需要更新 KTISV(內含的 yt-dlp),"
            f"也可以改用本機音訊檔。詳細訊息: {message}"), False


def download_audio(url: str,
                   options: DownloadOptions | None = None,
                   progress: Callable[[str, float], None] | None = None,
                   cancel: Callable[[], bool] | None = None) -> MediaInfo:
    """下載並回傳本機音訊檔資訊。相同網址會重用快取。

    ``cancel`` 回傳 True 時丟 ``YoutubeCancelled``,不等網路回應。
    """
    try:
        from yt_dlp import YoutubeDL
    except ImportError as exc:  # pragma: no cover - 由 UI 顯示
        raise YoutubeError(
            "缺少 yt-dlp。安裝版請重新安裝 KTISV;原始碼執行請在 engine 目錄執行 `uv sync`。"
        ) from exc

    options = options or DownloadOptions()
    url = canonical_url(url)
    out_dir = cache_dir("downloads")
    stem = hashlib.sha1(url.encode("utf-8")).hexdigest()[:16]

    def cached() -> MediaInfo | None:
        meta = _read_meta(stem)
        return None if meta is None else MediaInfo(
            path=meta["path"], title=meta.get("title") or "",
            duration=float(meta.get("duration") or 0.0),
            uploader=meta.get("uploader") or "",
            webpage_url=meta.get("url") or url,
            thumbnail=meta.get("thumbnail") or "")

    ready = cached()
    if ready is not None:
        if progress:
            progress("下載完成", 1.0)
        return ready
    stopped = threading.Event()

    def cancelled() -> bool:
        return stopped.is_set() or bool(cancel and cancel())

    def hook(status: dict) -> None:
        if cancelled():
            # yt-dlp 認得這個例外,會原樣往外丟、不當成下載錯誤重試
            from yt_dlp.utils import DownloadCancelled
            raise DownloadCancelled("已取消下載。")
        if progress is None:
            return
        if status.get("status") == "downloading":
            total = status.get("total_bytes") or status.get("total_bytes_estimate") or 0
            done = status.get("downloaded_bytes") or 0
            pct = (done / total) if total else 0.0
            progress("下載中", min(max(pct, 0.0), 1.0))
        elif status.get("status") == "finished":
            progress("下載完成", 1.0)

    ydl_opts: dict = {
        **base_options(options),
        # 優先挑 48 kHz 的純音訊串流。
        #
        # 引擎內部固定跑 48 kHz,所以 48 kHz 的來源可以一路直通、完全不用
        # 重取樣。YouTube 的 opus 一律是 48 kHz,而同一支影片的 m4a 通常是
        # 44.1 kHz —— 兩者位元率差不多(實測 128.9 vs 129.5 kbps),但選到
        # m4a 就會多一次重取樣。
        #
        # (試過把 ffmpeg 的重取樣器調好一點,實測只從 −89.0 dB 進步到
        #  −91.1 dB,不值得為此加參數;直接不重取樣才是對的解法。)
        "format": "bestaudio[asr=48000]/bestaudio/best",
        "outtmpl": os.path.join(out_dir, f"{stem}.%(ext)s"),
        "nocheckcertificate": False,
        "retries": 3,
        # 分段串流同時抓四段;單一檔案的串流不受影響
        "concurrent_fragment_downloads": 4,
        "progress_hooks": [hook],
        "overwrites": False,
        "continuedl": True,
    }

    if progress:
        progress("解析網址", 0.0)

    # 暫時性失敗要自己退避重試。限流是「許多歌曲抓不下來」最常見的原因,
    # 而它幾乎都會在幾秒到一分鐘內自己好 —— 直接把錯誤丟給使用者,看起來
    # 就像那首歌壞掉,其實只是抓太快。
    def attempt_once() -> MediaInfo:
        # 排隊等到鎖的時候,別人(預先下載)可能已經抓好了
        done = cached()
        if done is not None:
            return done
        info, path = _download_with(fetch_info(url, options), ydl_opts)
        return finish(info, path)

    def finish(info: dict, path: str) -> MediaInfo:
        if not os.path.isfile(path):
            # 極少數情況副檔名會被改寫,退而求其次掃描快取目錄
            for name in os.listdir(out_dir):
                # 沒下載完的殘檔、說明檔都不能當成音源
                if name.startswith(stem + ".") and not name.endswith((".part", ".ytdl", ".json")):
                    path = os.path.join(out_dir, name)
                    break
        if not os.path.isfile(path):
            raise YoutubeError("下載完成但找不到輸出檔案。")
        result = MediaInfo(
            path=path,
            title=info.get("title") or os.path.basename(path),
            duration=float(info.get("duration") or 0.0),
            uploader=info.get("uploader") or "",
            webpage_url=info.get("webpage_url") or url,
            thumbnail=info.get("thumbnail") or "",
        )
        _write_meta(stem, path, result.to_dict())
        return result

    attempts = 3
    for attempt in range(attempts):
        try:
            return _run_cancellable(attempt_once, stem, cancelled, stopped)
        except YoutubeError:
            raise
        except Exception as exc:
            if cancelled():
                raise YoutubeCancelled("已取消下載。") from exc
            # 解析結果可能就是失敗的原因(串流網址過期),重試要從頭來
            forget_info(url, options)
            friendly, retryable = _describe_failure(str(exc))
            if not retryable or attempt == attempts - 1:
                raise YoutubeError(friendly) from exc
            wait = 3.0 * (attempt + 1)          # 3 秒、6 秒
            if progress:
                progress(f"下載暫時失敗,{wait:.0f} 秒後重試", 0.0)
            deadline = time.monotonic() + wait
            while time.monotonic() < deadline:
                if cancelled():
                    raise YoutubeCancelled("已取消下載。") from exc
                time.sleep(min(0.1, wait))

    raise YoutubeError("下載失敗。")     # 迴圈一定會 return 或 raise,走不到這裡


# ── 影片畫面 ────────────────────────────────────────────────────────────
@dataclass
class VideoInfo:
    """只有畫面、沒有聲音的影片檔。聲音一律由引擎自己播,畫面跟著它走。"""

    path: str
    width: int = 0
    height: int = 0
    fps: float = 0.0

    def to_dict(self) -> dict:
        return {"path": self.path, "width": self.width,
                "height": self.height, "fps": self.fps}


VIDEO_HEIGHTS = (360, 480, 720)


def video_format(height: int) -> str:
    """H.264 優先:解碼最省 CPU。AV1 在沒有硬體解碼的機器上會搶走音訊的時間。"""
    limit = f"[height<={height}]"
    return "/".join((
        f"bestvideo{limit}[vcodec^=avc1][fps<=30]",
        f"bestvideo{limit}[vcodec^=avc1]",
        f"bestvideo{limit}[vcodec^=vp]",
        f"bestvideo{limit}",
        f"best{limit}",
        "worstvideo",
    ))


def download_video(url: str, options: DownloadOptions | None = None,
                   height: int = 480,
                   progress: Callable[[float], None] | None = None,
                   cancel: Callable[[], bool] | None = None) -> VideoInfo:
    """抓影片的畫面軌。和音訊共用同一次解析,所以幾乎只剩下載時間。"""
    options = options or DownloadOptions()
    url = canonical_url(url)
    stem = f"{hashlib.sha1(url.encode('utf-8')).hexdigest()[:16]}-v{height}"
    stopped = threading.Event()

    def cancelled() -> bool:
        return stopped.is_set() or bool(cancel and cancel())

    def hook(status: dict) -> None:
        if cancelled():
            from yt_dlp.utils import DownloadCancelled
            raise DownloadCancelled("已取消下載。")
        if progress and status.get("status") == "downloading":
            total = status.get("total_bytes") or status.get("total_bytes_estimate") or 0
            if total:
                progress(min(1.0, (status.get("downloaded_bytes") or 0) / total))

    def work() -> VideoInfo:
        meta = _read_meta(stem)
        if meta is None:
            info, path = _download_with(fetch_info(url, options), {
                **base_options(options),
                "format": video_format(height),
                "outtmpl": os.path.join(cache_dir("downloads"), f"{stem}.%(ext)s"),
                "retries": 3,
                "concurrent_fragment_downloads": 4,
                "progress_hooks": [hook],
                "overwrites": False,
                "continuedl": True,
            })
            if not os.path.isfile(path):
                raise YoutubeError("下載完成但找不到輸出檔案。")
            meta = {"path": path, "width": info.get("width"),
                    "height": info.get("height"), "fps": info.get("fps")}
            _write_meta(stem, path, {k: v for k, v in meta.items() if k != "path"})
        return VideoInfo(path=meta["path"], width=int(meta.get("width") or 0),
                         height=int(meta.get("height") or 0),
                         fps=float(meta.get("fps") or 0.0))

    try:
        return _run_cancellable(work, stem, cancelled, stopped)
    except YoutubeError:
        raise
    except Exception as exc:
        if cancelled():
            raise YoutubeCancelled("已取消下載。") from exc
        forget_info(url, options)
        raise YoutubeError(_describe_failure(str(exc))[0]) from exc


def clean_video_cache(limit_bytes: int = 2 * 1024 ** 3) -> list[str]:
    """畫面檔比音訊大得多,超過上限就從最久沒看的開始刪。只動 ``-v<高度>`` 的檔案。"""
    folder = cache_dir("downloads")
    pattern = re.compile(r"^([0-9a-f]{16}-v\d+)\.(?!meta\.json)")
    files = []
    for name in os.listdir(folder):
        match = pattern.match(name)
        if match:
            path = os.path.join(folder, name)
            stat = os.stat(path)
            files.append((stat.st_mtime, stat.st_size, path, match.group(1)))
    total = sum(size for _, size, _, _ in files)
    removed = []
    for _, size, path, stem in sorted(files):
        if total <= limit_bytes:
            break
        try:
            os.remove(path)
            if os.path.isfile(_meta_path(stem)):
                os.remove(_meta_path(stem))
        except OSError:
            continue                    # 正在播的檔案刪不掉,留著
        total -= size
        removed.append(path)
    return removed


def _run_cancellable(work, stem: str, cancelled: Callable[[], bool],
                     stopped: threading.Event):
    """在另一條執行緒跑 ``work``,取消時立刻返回。

    yt-dlp 解析網址的階段沒有任何可以插手的鉤子,只能丟著讓它自己結束;
    它之後若走到下載,progress hook 看到 ``stopped`` 就會中止。
    """
    outcome: list = []
    done = threading.Event()
    lock = _STEM_LOCKS.setdefault(stem, threading.Lock())

    def run() -> None:
        try:
            with lock:
                if not cancelled():
                    outcome.append((True, work()))
        except BaseException as exc:                # noqa: BLE001 —— 原樣交回呼叫端
            outcome.append((False, exc))
        finally:
            done.set()

    threading.Thread(target=run, name="ktisv-download", daemon=True).start()
    while not done.wait(0.1):
        if cancelled():
            break
    if cancelled():
        stopped.set()
        raise YoutubeCancelled("已取消下載。")
    ok, value = outcome[0]
    if not ok:
        raise value
    return value


def local_file_info(path: str) -> MediaInfo:
    return MediaInfo(path=path, title=os.path.splitext(os.path.basename(path))[0])


_SEARCH_TTL = 600.0
_SEARCHES: dict[tuple, tuple[float, list[SearchResult]]] = {}


def search(query: str, limit: int = 12,
           options: DownloadOptions | None = None) -> list[SearchResult]:
    """用關鍵字搜尋 YouTube,回傳候選清單。

    只做 flat 解析(不解析各影片的串流網址),一次查詢大約一兩秒。
    真正要播的那一首才會走 ``download_audio`` 拿完整資訊。
    """
    query = (query or "").strip()
    if not query:
        return []

    try:
        from yt_dlp import YoutubeDL
    except ImportError as exc:
        raise YoutubeError(
            "缺少 yt-dlp。安裝版請重新安裝 KTISV;原始碼執行請在 engine 目錄執行 `uv sync`。"
        ) from exc

    options = options or DownloadOptions()
    limit = max(1, min(30, int(limit)))

    # 找過的關鍵字十分鐘內直接給結果:切回剛才的搜尋不必再等一次
    key = (" ".join(query.lower().split()), limit, options.proxy, options.cookies_from_browser)
    hit = _SEARCHES.get(key)
    if hit and time.monotonic() - hit[0] < _SEARCH_TTL:
        return list(hit[1])

    ydl_opts: dict = {
        **base_options(options),
        "extract_flat": True,
        "skip_download": True,
        "default_search": "ytsearch",
    }

    try:
        with YoutubeDL(ydl_opts) as ydl:
            info = ydl.extract_info(f"ytsearch{limit}:{query}", download=False)
    except Exception as exc:
        friendly, _ = _describe_failure(str(exc))
        raise YoutubeError(f"搜尋失敗: {friendly}") from exc

    results: list[SearchResult] = []
    for entry in (info or {}).get("entries") or []:
        if not entry:
            continue
        video_id = entry.get("id") or ""
        url = entry.get("url") or entry.get("webpage_url") or ""
        if url and not url.startswith("http") and video_id:
            url = f"https://www.youtube.com/watch?v={video_id}"
        if not url:
            continue
        results.append(SearchResult(
            url=url,
            title=entry.get("title") or "(無標題)",
            duration=float(entry.get("duration") or 0.0),
            uploader=entry.get("uploader") or entry.get("channel") or "",
            video_id=video_id,
            thumbnail=_first_thumbnail(entry),
            view_count=int(entry.get("view_count") or 0),
        ))
    if results:
        _SEARCHES[key] = (time.monotonic(), list(results))
        while len(_SEARCHES) > 40:
            _SEARCHES.pop(min(_SEARCHES, key=lambda k: _SEARCHES[k][0]), None)
    return results


def _first_thumbnail(entry: dict) -> str:
    # 清單裡的第一張常是 360×202 的 webp,網址還帶一長串簽章;
    # mqdefault 是固定的 320×180 JPEG,小而且一定有
    if re.fullmatch(r"[\w-]{11}", entry.get("id") or ""):
        return f"https://i.ytimg.com/vi/{entry['id']}/mqdefault.jpg"
    thumbnails = entry.get("thumbnails") or []
    if thumbnails:
        return thumbnails[0].get("url") or ""
    return entry.get("thumbnail") or ""
