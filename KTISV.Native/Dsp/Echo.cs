namespace KTISV.Native.Dsp;

/// <summary>卡拉 OK 式回音:延遲線 + 回授 + 高頻衰減(單聲道)。</summary>
public sealed class Echo
{
    private readonly int _sampleRate;
    private readonly float[] _line;
    private int _write;
    private double _lp;
    private volatile bool _clearPending;

    public Echo(int sampleRate)
    {
        _sampleRate = sampleRate;
        _line = new float[sampleRate * 2];      // 最長 2 秒
    }

    public bool Enabled { get; set; }
    public double DelayMs { get; set; } = 280;
    public double Feedback { get; set; } = 0.35;
    public double Mix { get; set; } = 0.25;
    public double Damping { get; set; } = 0.4;

    public void Process(Span<float> mono)
    {
        if (_clearPending)
        {
            _clearPending = false;
            Array.Clear(_line);
            _lp = 0;
        }
        if (!Enabled) return;
        var delay = Math.Clamp((int)(DelayMs * 1e-3 * _sampleRate), 1, _line.Length - 1);
        var fb = (float)Math.Clamp(Feedback, 0, 0.95);
        var mix = (float)Math.Clamp(Mix, 0, 1);
        var damp = Math.Clamp(Damping, 0, 0.99);

        for (var i = 0; i < mono.Length; i++)
        {
            var read = _write - delay;
            if (read < 0) read += _line.Length;
            var wet = _line[read];
            _lp += (1 - damp) * (wet - _lp);              // 高頻每重複一次就更暗
            _line[_write] = mono[i] + fb * (float)_lp;
            if (++_write == _line.Length) _write = 0;
            mono[i] += mix * wet;
        }
    }

    /// <summary>清掉殘響。實際清除在下一次 <see cref="Process"/> 開頭做,避免和音訊執行緒同時寫延遲線。</summary>
    public void Clear() => _clearPending = true;
}
