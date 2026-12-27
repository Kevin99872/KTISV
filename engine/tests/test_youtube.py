"""YouTube 抓取流程測試。全部用假的 yt-dlp,不連網。

    python -m tests.test_youtube
"""

from __future__ import annotations

import contextlib
import io
import json
import os
import sys
import tempfile
import threading
import time

import yt_dlp

from ktisv_engine.media import lyrics, youtube
from ktisv_engine.session import Session

FAILURES: list[str] = []
URL = "https://www.youtube.com/watch?v=abcdefghijk"
CAPTIONS = json.dumps({"events": [{"tStartMs": 1000, "segs": [{"utf8": "sample line"}]}]})


def check(name: str, condition: bool, detail: str = "") -> None:
    print(f"  [{'ok  ' if condition else 'FAIL'}] {name}{('  — ' + detail) if detail else ''}")
    if not condition:
        FAILURES.append(name)


class FakeYdl:
    extracted = 0
    downloaded = 0
    opened = 0
    fail_downloads = 0

    def __init__(self, options=None):
        self.options = options or {}

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    sanitize_info = staticmethod(lambda info, remove_private_keys=False: info)

    def extract_info(self, url, download):
        FakeYdl.extracted += 1
        time.sleep(0.1)
        if url.startswith("ytsearch"):
            return {"entries": [{"id": "abcdefghijk", "url": URL, "title": "Sample"}]}
        return {"id": "abcdefghijk", "title": "Sample", "duration": 5, "webpage_url": URL,
                "width": 854, "height": 480, "fps": 30,
                "subtitles": {"en": [{"ext": "json3", "url": "https://captions"}]}}

    def prepare_filename(self, info):
        return self.options["outtmpl"].replace("%(ext)s", "webm")

    def process_ie_result(self, info, download):
        if FakeYdl.fail_downloads:
            FakeYdl.fail_downloads -= 1
            raise RuntimeError("HTTP Error 403: Forbidden")
        FakeYdl.downloaded += 1
        with open(self.prepare_filename(info), "wb") as handle:
            handle.write(b"data")
        return info

    def urlopen(self, url):
        FakeYdl.opened += 1
        return io.BytesIO(CAPTIONS.encode())


@contextlib.contextmanager
def sandbox():
    """獨立的資料夾、全新的快取、假的 yt-dlp。"""
    original, before = yt_dlp.YoutubeDL, os.environ.get("KTISV_DATA_DIR")
    FakeYdl.extracted = FakeYdl.downloaded = FakeYdl.opened = FakeYdl.fail_downloads = 0
    with tempfile.TemporaryDirectory() as folder:
        os.environ["KTISV_DATA_DIR"] = folder
        yt_dlp.YoutubeDL = FakeYdl
        youtube._INFO.clear()
        youtube._SEARCHES.clear()
        try:
            yield folder
        finally:
            yt_dlp.YoutubeDL = original
            if before is None:
                os.environ.pop("KTISV_DATA_DIR", None)
            else:
                os.environ["KTISV_DATA_DIR"] = before


def test_canonical() -> None:
    print("同一支影片的各種網址")
    for url in ("https://youtu.be/abcdefghijk?t=30", URL + "&list=PL123&index=2",
                "https://www.youtube.com/watch?list=PL1&v=abcdefghijk",
                "https://m.youtube.com/watch?v=abcdefghijk", "https://music.youtube.com/watch?v=abcdefghijk",
                "https://www.youtube.com/shorts/abcdefghijk"):
        check(url[8:50], youtube.canonical_url(url) == URL)
    for url in ("https://example.com/watch?v=abcdefghijk", "https://www.youtube.com/playlist?list=PL1"):
        check("不是單支影片就原樣保留", youtube.canonical_url(url) == url)


def test_shared_extract() -> None:
    print("音訊、字幕、畫面共用一次解析")
    with sandbox():
        found: dict = {}
        jobs = [threading.Thread(target=lambda: found.update(audio=youtube.download_audio(URL))),
                threading.Thread(target=lambda: found.update(lyrics=lyrics.fetch_youtube(URL))),
                threading.Thread(target=lambda: found.update(video=youtube.download_video(URL)))]
        for job in jobs:
            job.start()
        for job in jobs:
            job.join(10)
        check("三個同時要也只解析一次", FakeYdl.extracted == 1, str(FakeYdl.extracted))
        check("字幕有內容", len(found["lyrics"].lines) == 1)
        check("畫面有尺寸", (found["video"].width, found["video"].height) == (854, 480))
        check("畫面和音訊是不同檔案", found["video"].path != found["audio"].path)

        youtube._INFO.clear()               # 模擬重開程式
        again = youtube.download_audio("https://youtu.be/abcdefghijk")
        lines = lyrics.fetch_youtube(URL).lines
        check("重開後同一首完全不連網", FakeYdl.extracted == 1 and FakeYdl.downloaded == 2
              and FakeYdl.opened == 1 and len(lines) == 1)
        check("標題也記得", again.title == "Sample" and again.duration == 5)

        lyrics.fetch_youtube(URL, refresh=True)
        check("「重新尋找」會真的重抓", FakeYdl.extracted == 2 and FakeYdl.opened == 2)

        os.remove(again.path)
        youtube.download_audio(URL)
        check("音檔被刪掉就重新下載", FakeYdl.downloaded == 3)


def test_retry() -> None:
    print("串流網址過期時重新解析")
    with sandbox():
        youtube.fetch_info(URL)
        FakeYdl.fail_downloads = 1
        info = youtube.download_audio(URL)
        check("403 之後重試成功", os.path.isfile(info.path))
        check("重試用的是新的解析結果", FakeYdl.extracted == 2, str(FakeYdl.extracted))


def test_search() -> None:
    print("搜尋")
    with sandbox():
        first = youtube.search("Some  Song")
        youtube.search("some song")
        check("相同關鍵字直接給上次結果", FakeYdl.extracted == 1)
        check("縮圖是固定尺寸的 JPEG", first[0].thumbnail.endswith("/abcdefghijk/mqdefault.jpg"))

        session = Session()
        events: list = []
        session._emit = lambda name, data=None: events.append((name, data))
        session._busy = True                # 不要觸發預先解析
        session._search_seq = 2
        session._search_worker("old", 5, 1)
        session._search_worker("new", 5, 2)
        check("晚到的舊搜尋不會蓋掉新的", [d["query"] for n, d in events if n == "search_results"] == ["new"])


def test_video_cache_limit() -> None:
    print("畫面快取上限")
    with sandbox():
        folder = youtube.cache_dir("downloads")
        for index, name in enumerate(("a" * 16 + "-v480.mp4", "b" * 16 + "-v480.mp4", "c" * 16 + ".webm")):
            path = os.path.join(folder, name)
            with open(path, "wb") as handle:
                handle.write(b"x" * 100)
            os.utime(path, (index + 1, index + 1))
        removed = youtube.clean_video_cache(limit_bytes=100)
        check("先刪最久沒看的畫面", [os.path.basename(p)[0] for p in removed] == ["a"])
        check("音訊檔不受影響", os.path.isfile(os.path.join(folder, "c" * 16 + ".webm")))


def main() -> int:
    for fn in (test_canonical, test_shared_extract, test_retry, test_search, test_video_cache_limit):
        fn()
        print()
    if FAILURES:
        print(f"{len(FAILURES)} 項未通過: " + ", ".join(FAILURES))
        return 1
    print("全部通過。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
