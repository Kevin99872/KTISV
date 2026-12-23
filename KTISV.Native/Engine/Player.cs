using KTISV.Native.Audio;

namespace KTISV.Native.Engine;

/// <summary>記憶體內的播放器:整首解碼完放著,回呼裡直接讀。</summary>
public sealed class Player
{
    private readonly Lock _lock = new();
    private DecodedMedia? _media;
    private long _position;           // frame
    private volatile bool _playing;
    private volatile bool _finished;  // 播到尾端停住了
    private int _finishedPending;     // 還沒通知出去的「播完」,只取一次

    public bool Loop { get; set; }
    public bool Playing => _playing;
    public bool Finished => _finished;

    /// <summary>自上次呼叫以來有沒有「播完」。之後若又載入、跳轉、停止或重播,就不算數了。</summary>
    public bool TakeFinished() => Interlocked.Exchange(ref _finishedPending, 0) != 0;

    private void ClearFinished()    // 呼叫端要拿著 _lock
    {
        _finished = false;
        Interlocked.Exchange(ref _finishedPending, 0);
    }
    public DecodedMedia? Media { get { lock (_lock) return _media; } }

    public double Duration => Media?.DurationSeconds ?? 0;

    public double Position
    {
        get { lock (_lock) return _media is null ? 0 : _position / (double)_media.SampleRate; }
    }

    public void Load(DecodedMedia media)
    {
        lock (_lock) { _media = media; _position = 0; _playing = false; ClearFinished(); }
    }

    public void Play()
    {
        lock (_lock)
        {
            if (_media is null) return;
            if (_finished) _position = 0;       // 播完再按播放 = 從頭
            ClearFinished();
            _playing = true;
        }
    }
    public void Pause() => _playing = false;

    public void Stop()
    {
        lock (_lock) { _playing = false; _position = 0; ClearFinished(); }
    }

    public void Toggle() { if (_playing) Pause(); else Play(); }

    public void Seek(double seconds)
    {
        lock (_lock)
        {
            if (_media is null) return;
            var frames = _media.Stereo.Length / 2;
            _position = Math.Clamp((long)(seconds * _media.SampleRate), 0, Math.Max(0, frames - 1));
            ClearFinished();
        }
    }

    /// <summary>填滿 <paramref name="stereo"/>;沒在播就填零。回傳是否有真實音訊。</summary>
    public bool Read(Span<float> stereo)
    {
        if (!_playing) { stereo.Clear(); return false; }
        lock (_lock)
        {
            // 拿到鎖之前可能剛好被 Stop/Load,不能再往前推位置
            if (!_playing || _media is null) { stereo.Clear(); return false; }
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
                    if (Loop) { _position = 0; continue; }
                    // 位置停在尾端(同桌面引擎),介面的進度條不會跳回開頭
                    _playing = false;
                    _finished = true;
                    Interlocked.Exchange(ref _finishedPending, 1);
                    break;
                }
            }
            if (written < need) stereo[(written * 2)..].Clear();
            return true;
        }
    }

    public object State() => new { loaded = Media is not null, finished = _finished,
                                   playing = _playing, position = Math.Round(Position, 3),
                                   duration = Math.Round(Duration, 3), loop = Loop };
}
