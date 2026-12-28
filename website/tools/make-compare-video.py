"""新舊介面對照影片:舊版截圖往右掃成新版。

用法: python make-compare-video.py <舊截圖資料夾> <ffmpeg 路徑>
舊截圖可從版本紀錄取出:git show 368e8e7:website/public/media/shot-karaoke.zh.webp
新截圖讀 website/public/media/(先跑 capture.ps1 -Only shots)。
"""
import json
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

SITE = Path(__file__).resolve().parent.parent
MEDIA = SITE / "public" / "media"
W, H, FPS = 1600, 1000, 30
OLD_HOLD, WIPE, NEW_HOLD = 1.8, 1.2, 2.4
SCREENS = [("search", "選歌與歌詞", "Songs and lyrics"),
           ("karaoke", "卡拉 OK", "Karaoke"),
           ("eq", "EQ 調整", "Equalizer"),
           ("settings", "其他設定", "Settings")]
TAGS = {"zh": ("舊版 2.0.0", "新版 2.2.0"), "en": ("Before · 2.0.0", "Now · 2.2.0")}


def tag(image, text, right, color):
    draw = ImageDraw.Draw(image)
    font = ImageFont.truetype("C:/Windows/Fonts/msjhbd.ttc", 34)
    width = draw.textlength(text, font=font) + 44
    x = W - width - 28 if right else 28
    draw.rounded_rectangle((x, H - 100, x + width, H - 36), radius=32, fill=color)
    draw.text((x + 22, H - 68), text, font=font, fill="white", anchor="lm")


def clock(t):
    return f"00:{int(t // 60):02d}:{t % 60:06.3f}"


def render(lang, old_dir, ffmpeg):
    name = f"whatsnew.{lang}"
    encoder = subprocess.Popen(
        [ffmpeg, "-y", "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24",
         "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-", "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p",
         "-c:v", "h264_nvenc", "-preset", "p7", "-cq", "30", "-b:v", "0", "-movflags", "+faststart", "-an",
         str(MEDIA / f"{name}.mp4")], stdin=subprocess.PIPE)
    now, chapters, cues = 0.0, [], ["WEBVTT\n"]
    for key, zh, en in SCREENS:
        title = zh if lang == "zh" else en
        old, new = (Image.open(folder / f"shot-{key}.{lang}.webp").convert("RGB").resize((W, H), Image.LANCZOS)
                    for folder in (old_dir, MEDIA))
        before, after = old.copy(), new.copy()
        tag(before, TAGS[lang][0], False, "#5b5f66")
        tag(after, TAGS[lang][1], True, "#7c5cff")
        chapters.append({"t": round(now, 2), "zh": zh, "en": en})
        length = OLD_HOLD + WIPE + NEW_HOLD
        cues.append(f"\n{clock(now)} --> {clock(now + length)}\n"
                    + (f"{title}:舊版往右掃成新版\n" if lang == "zh" else f"{title}: the old screen wipes into the new one\n"))
        for i in range(round(length * FPS)):
            p = min(1.0, max(0.0, (i / FPS - OLD_HOLD) / WIPE))
            p = p * p * (3 - 2 * p)
            edge = round(W * p)
            frame = before.copy()
            if edge:
                frame.paste(after.crop((0, 0, edge, H)), (0, 0))
            if 0 < edge < W:
                ImageDraw.Draw(frame).rectangle((edge - 3, 0, edge + 3, H), fill="#ffffff")
            encoder.stdin.write(frame.tobytes())
        if key == "karaoke":
            after.save(MEDIA / f"{name}.webp", quality=82)
        now += length
    encoder.stdin.close()
    if encoder.wait():
        raise SystemExit("ffmpeg 失敗")
    (MEDIA / f"{name}.vtt").write_text("".join(cues), encoding="utf-8")
    return {"id": "whatsnew", "width": W, "height": H, "duration": round(now, 2), "chapters": chapters}


if __name__ == "__main__":
    old_dir, ffmpeg = Path(sys.argv[1]), sys.argv[2]
    info = [render(lang, old_dir, ffmpeg) for lang in ("zh", "en")][0]
    path = SITE / "src" / "content" / "videos.json"
    videos = [v for v in json.loads(path.read_text(encoding="utf-8-sig")) if v["id"] != "whatsnew"] + [info]
    path.write_text(json.dumps(videos, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("完成", info["duration"], "秒")
