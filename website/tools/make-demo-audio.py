"""網站試聽音檔產生器。

歌聲與伴奏全部由這支程式合成(原創旋律,不含任何錄音、取樣或麥克風輸入),
各功能的版本再用 KTISV 引擎本身的 DSP 處理,所以聽到的就是程式實際的效果。

    engine/.venv/Scripts/python website/tools/make-demo-audio.py
"""
import subprocess
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "engine"))

from ktisv_engine.dsp.echo import Echo  # noqa: E402
from ktisv_engine.dsp.eq import GraphicEQ  # noqa: E402
from ktisv_engine.dsp.pitch import PitchShifter  # noqa: E402
from ktisv_engine.dsp.separation import CenterSeparator, mode_from_flags  # noqa: E402
from ktisv_engine.media.ffmpeg import ffmpeg_path  # noqa: E402

SR = 44100
BEAT = 60 / 92
LOOP = int(round(BEAT * 16 * SR))
PAD = SR // 2                       # 循環段前後各多留半秒,MP3 的編碼延遲才吃不到接縫
OUT = ROOT / "website" / "public" / "audio"
rng = np.random.default_rng(7)

CHORDS = [[53, 57, 60, 64], [55, 59, 62, 65], [52, 55, 59, 62], [57, 60, 64, 67]]  # F G Em Am
BASS = [41, 43, 40, 45]
# (起拍, 拍長, 音高, 子音, 母音)
MELODY = [
    (0, 1.5, 69, "l", "a"), (1.5, .5, 67, "l", "a"), (2, 1, 69, "d", "i"), (3, 1, 72, "d", "a"),
    (4, 1.5, 71, "n", "o"), (5.5, .5, 69, "n", "a"), (6, 1.9, 67, "l", "u"),
    (8, 1, 67, "l", "a"), (9, .5, 69, "l", "i"), (9.5, .5, 67, "l", "a"), (10, 1, 64, "n", "e"), (11, 1, 67, "n", "a"),
    (12, 1.5, 69, "d", "a"), (13.5, .5, 71, "d", "i"), (14, 1.8, 72, "l", "a"),
]
# 共振峰:(頻率, 頻寬, 音量)
VOWELS = {
    "a": [(850, 110, 1.0), (1220, 130, .63), (2810, 170, .22), (3900, 250, .1)],
    "e": [(530, 90, 1.0), (1840, 140, .45), (2480, 180, .28), (3500, 250, .1)],
    "i": [(330, 80, 1.0), (2250, 150, .32), (3010, 200, .26), (3700, 250, .12)],
    "o": [(500, 90, 1.0), (900, 100, .55), (2830, 180, .1), (3500, 250, .05)],
    "u": [(360, 80, 1.0), (750, 90, .4), (2700, 180, .06), (3300, 250, .03)],
}
ONSET = {"l": (360, 1250, 2800, 3600), "n": (280, 1100, 2400, 3300), "d": (300, 1700, 2650, 3500)}

hz = lambda m: 440.0 * 2 ** ((m - 69) / 12)
t_of = lambda n: np.arange(n) / SR


def envelope(n, attack, release):
    env = np.ones(n)
    a, r = min(n, int(attack * SR)), min(n, int(release * SR))
    env[:a] = np.linspace(0, 1, a)
    env[n - r:] *= np.linspace(1, 0, r)
    return env


def add(track, at, mono, pan=0.0):
    """等功率定位後疊進立體聲軌。"""
    end = min(len(track), at + len(mono))
    angle = (pan + 1) * np.pi / 4
    track[at:end, 0] += mono[:end - at] * np.cos(angle)
    track[at:end, 1] += mono[:end - at] * np.sin(angle)


def sing_note(midi, seconds, consonant, vowel, previous, scale):
    """加法合成:每個諧波的音量由當下的共振峰決定,子音到母音之間平滑移動。"""
    n = int(seconds * SR)
    t = t_of(n)
    glide = np.clip(t / .09, 0, 1)
    start = previous if previous is not None else midi - .6
    vibrato = .28 * np.sin(2 * np.pi * 5.6 * t) * np.clip((t - .25) / .3, 0, 1)
    drift = np.convolve(rng.standard_normal(n), np.ones(2000) / 2000, "same") * 3
    pitch = hz(start + (midi - start) * glide * glide * (3 - 2 * glide) + vibrato + drift * .06)
    phase = 2 * np.pi * np.cumsum(pitch) / SR
    morph = np.clip((t - .03) / .08, 0, 1)
    formants = [(ONSET[consonant][i] * scale + (f * scale - ONSET[consonant][i] * scale) * morph, bw, a)
                for i, (f, bw, a) in enumerate(VOWELS[vowel])]
    out = np.zeros(n)
    for k in range(1, int(7000 / hz(midi)) + 1):
        f = pitch * k
        gain = sum(a / (1 + ((f - centre) / bw) ** 2) for centre, bw, a in formants)
        out += np.sin(k * phase) * (gain + .015) / k ** .55
    breath = np.diff(rng.standard_normal(n + 1)) * .5
    out += np.convolve(breath, np.ones(6) / 6, "same") * (.035 + .25 * np.exp(-t * 45))
    if consonant == "d":
        out[: int(.012 * SR)] += rng.standard_normal(int(.012 * SR)) * .5
    swell = .82 + .18 * np.sin(np.pi * np.clip(t / seconds, 0, 1))
    nasal = np.where(t < .05, .45, 1.0) if consonant in "ln" else 1.0
    return out * envelope(n, .035, .09) * swell * nasal


def reverb(x, seconds=1.1, wet=.16):
    n = int(seconds * SR)
    tail = rng.standard_normal((n, x.shape[1])) * np.exp(-t_of(n) * 5.5)[:, None]
    tail[: int(.012 * SR)] = 0
    size = 1 << int(np.ceil(np.log2(len(x) + n)))
    out = np.fft.irfft(np.fft.rfft(x, size, axis=0) * np.fft.rfft(tail, size, axis=0), size, axis=0)[:len(x)]
    out *= np.abs(x).max() / (np.abs(out).max() + 1e-9)
    return x + out * wet


def singer(shift=0, scale=1.0, seed=1):
    global rng
    rng = np.random.default_rng(seed)
    mono = np.zeros(LOOP * 3)
    for turn in range(3):
        previous = None
        for beat, length, midi, consonant, vowel in MELODY:
            at = turn * LOOP + int(beat * BEAT * SR)
            note = sing_note(midi + shift, length * BEAT - .04, consonant, vowel, previous, scale)
            mono[at:at + len(note)] += note[: len(mono) - at]
            previous = midi + shift
    # 人聲擺正中央:這正是即時模式的中央消除認得的位置
    wet = reverb(mono[:, None], wet=.1)
    return np.repeat(wet, 2, axis=1)


def band():
    track = np.zeros((LOOP * 3, 2))
    for turn in range(3):
        base = turn * LOOP
        for bar, chord in enumerate(CHORDS):
            bar_at = base + int(bar * 4 * BEAT * SR)
            # 電鋼琴(FM):左右手分開定位
            for beat in (0, 1.5, 2.5):
                for i, note in enumerate(chord):
                    n = int(BEAT * 1.4 * SR)
                    t = t_of(n)
                    f = hz(note)
                    tone = np.sin(2 * np.pi * f * t + 1.6 * np.exp(-t * 6) * np.sin(2 * np.pi * f * t))
                    add(track, bar_at + int((beat * BEAT + i * .008) * SR),
                        tone * np.exp(-t * 2.4) * envelope(n, .004, .08) * .085, .85 if i % 2 else -.85)
            for step in range(8):
                note = chord[[0, 2, 1, 3, 2, 3, 1, 2][step]] + 12
                n = int(.5 * SR)
                t = t_of(n)
                pluck = sum(np.sin(2 * np.pi * hz(note) * k * t) * np.exp(-t * (7 + 3 * k)) / k for k in range(1, 7))
                add(track, bar_at + int(step * BEAT / 2 * SR), pluck * envelope(n, .002, .05) * .07, .7 if step % 2 else -.7)
            for beat in (0, 1.5, 2, 3.5):
                n = int(BEAT * .5 * SR)
                t = t_of(n)
                f = hz(BASS[bar])
                bass = sum(np.sin(2 * np.pi * f * k * t) / k ** 1.8 for k in range(1, 6))
                add(track, bar_at + int(beat * BEAT * SR), bass * np.exp(-t * 3) * envelope(n, .006, .05) * .2)
            for beat in (0, 2):
                n = int(.24 * SR)
                t = t_of(n)
                kick = np.sin(2 * np.pi * (48 * t + 85 / 30 * (1 - np.exp(-t * 30))))
                add(track, bar_at + int(beat * BEAT * SR), kick * np.exp(-t * 14) * .5)
            for beat in (1, 3):
                n = int(.18 * SR)
                t = t_of(n)
                noise = np.diff(rng.standard_normal(n + 1))
                snare = noise * np.exp(-t * 24) * .11 + np.sin(2 * np.pi * 185 * t) * np.exp(-t * 30) * .12
                add(track, bar_at + int(beat * BEAT * SR), snare, .12)
            for step in range(8):
                n = int(.05 * SR)
                t = t_of(n)
                hat = np.diff(np.diff(rng.standard_normal(n + 2)))
                add(track, bar_at + int(step * BEAT / 2 * SR), hat * np.exp(-t * 90) * (.035 if step % 2 else .022), .45)
    return reverb(track, seconds=.7, wet=.08)


def run(processor, x, block=512):
    x = x.astype(np.float32)
    return np.concatenate([np.array(processor.process(x[i:i + block])) for i in range(0, len(x), block)])


def loop_cut(x):
    """取中間那一輪(前後有上一輪的尾音,接得起來),再各留半秒。"""
    return x[LOOP - PAD: 2 * LOOP + PAD]


def save(name, x, gain):
    pcm = (np.clip(x * gain, -.98, .98) * 32767).astype("<i2").tobytes()
    subprocess.run([ffmpeg_path(), "-y", "-loglevel", "error", "-f", "s16le", "-ar", str(SR), "-ac", "2",
                    "-i", "-", "-b:a", "128k", str(OUT / f"{name}.mp3")], input=pcm, check=True)


def removed(x):
    sep = CenterSeparator(SR)
    sep.mode = mode_from_flags(True, False)
    return run(sep, x)


def keyed(x, semitones):
    shifter = PitchShifter(SR, 2)
    shifter.semitones = semitones
    return run(shifter, x)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    music = band()
    original = singer(seed=1)
    you = singer(shift=-12, scale=.86, seed=2)
    original *= .30 / np.abs(original).max() * 1.5
    you *= .30 / np.abs(you).max() * 1.5
    song = music + original
    gain = .89 / np.abs(song).max()

    for name, stem in (("band", music), ("singer", original), ("you", you)):
        save(name, loop_cut(stem), gain)

    clip = lambda x: loop_cut(x)[PAD:-PAD]
    karaoke = removed(song)
    echo = Echo(SR, 2)
    echo.enabled, echo.delay_ms, echo.feedback, echo.mix = True, 260, .42, .4
    telephone = GraphicEQ(SR, 2, bands=[{"freq": f, "gain": g, "q": 1.0} for f, g in
                                        ((60, -24), (170, -18), (350, -4), (1000, 8), (2500, 8), (6000, -12), (12000, -24))])
    for name, audio in (
        ("song-original", song), ("song-no-vocals", karaoke),
        ("song-key-down", keyed(karaoke, -3)), ("song-key-up", keyed(karaoke, 3)),
        ("voice-dry", you), ("voice-echo", run(echo, you)), ("voice-telephone", run(telephone, you)),
    ):
        save(name, clip(audio), gain)

    mid = lambda x: float(np.sqrt(np.mean(x ** 2)))
    print(f"原唱 RMS {mid(original):.3f} → 消除後殘留 {mid(removed(original)):.3f};"
          f"伴奏 {mid(music):.3f} → {mid(removed(music)):.3f}")
    for p in sorted(OUT.glob("*.mp3")):
        print(p.name, p.stat().st_size // 1024, "KB")


if __name__ == "__main__":
    main()
