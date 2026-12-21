using KTISV.Native.Audio;

namespace KTISV.Native.Engine;

/// <summary>記憶體內的播放器:整首解碼完放著,回呼裡直接讀。</summary>
public sealed class Player
{
    private readonly Lock _lock = new();
    private DecodedMedia? _media;
    private long _position;           // frame
    private volatile bool _playing;

    public bool Loop { get; set; }
    public bool Playing => _playing;
    public DecodedMedia? Media { get { lock (_lock) return _media; } }

    public double Duration => Media?.DurationSeconds ?? 0;

    public double Position
    {
        get { lock (_lock) return _media is null ? 0 : _position / (double)_media.SampleRate; }
    }

    public void Load(DecodedMedia media)
    {
        lock (_lock) { _media = media; _position = 0; _playing = false; }
    }

    public void Play() { lock (_lock) if (_media is not null) _playing = true; }
    public void Pause() => _playing = false;

    public void Stop()
    {
        lock (_lock) { _playing = false; _position = 0; }
    }

    public void Toggle() { if (_playing) Pause(); else Play(); }

    public void Seek(double seconds)
    {
        lock (_lock)
        {
            if (_media is null) return;
            var frames = _media.Stereo.Length / 2;
            _position = Math.Clamp((long)(seconds * _media.SampleRate), 0, Math.Max(0, frames - 1));
        }
    }

    /// <summary>填滿 <paramref name="stereo"/>;沒在播就填零。回傳是否有真實音訊。</summary>
    public bool Read(Span<float> stereo)
    {
        if (!_playing) { stereo.Clear(); return false; }
        lock (_lock)
        {
            if (_media is null) { stereo.Clear(); return false; }
            var data = _media.Stereo;
            var total = data.Length / 2;
            // 空的音檔:開著循環時下面的迴圈永遠填不滿,會卡死音訊執行緒
            if (total == 0) { _playing = false; stereo.Clear(); return false; }
            var need = stereo.Length / 2;
            var written = 0;
            while (written < need)
            {
                var n = (int)Math.Min(need - written, total - _position);
                data.AsSpan((int)(_position * 2), n * 2).CopyTo(stereo.Slice(written * 2, n * 2));
                written += n;
                _position += n;
                if (_position >= total)
                {
                    _position = 0;
                    if (!Loop) { _playing = false; break; }
                }
            }
            if (written < need) stereo[(written * 2)..].Clear();
            return true;
        }
    }

    public object State() => new { playing = _playing, position = Math.Round(Position, 3),
                                   duration = Math.Round(Duration, 3), loop = Loop };
}
