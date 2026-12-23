namespace KTISV.Native.Dsp;

public sealed record EqBand(double Freq, double Gain, double Q);

/// <summary>
/// 參數式等化器(交錯立體聲)。最低段 low-shelf、最高段 high-shelf、其餘 peaking。
/// 增益以區塊為單位指數逼近目標值(平滑掉拉鍊雜訊);停用等於把目標增益歸零,
/// 歸零之後才旁通。
/// </summary>
public sealed class ParametricEq
{
    public const double GainLimitDb = 15.0;
    public const int MaxBands = 24;
    public const double MinFreq = 20.0, MinQ = 0.1, MaxQ = 18.0, DefaultQ = 1.41, ShelfQ = 0.7;

    public static readonly double[] DefaultFreqs =
        [31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    private sealed class Band
    {
        public double Freq, Q, TargetGain, CurrentGain;
        public Biquad Left, Right;
    }

    private readonly int _sampleRate;
    private readonly List<Band> _bands = [];
    private readonly Lock _lock = new();
    private double _headroomTarget, _headroomCurrent;
    private bool _enabled = true;
    private bool _autoHeadroom = true;
    private bool _stale = true;     // 頻段結構換過,係數要重算(新的 Biquad 係數是全零 = 靜音)

    public ParametricEq(int sampleRate)
    {
        _sampleRate = sampleRate;
        foreach (var f in DefaultFreqs) _bands.Add(new Band { Freq = f, Q = DefaultQ });
        SetShelfQs();
    }

    public bool AutoHeadroom
    {
        get => _autoHeadroom;
        set { lock (_lock) { _autoHeadroom = value; UpdateHeadroom(); } }
    }

    public bool Enabled
    {
        get => _enabled;
        set { lock (_lock) _enabled = value; }
    }

    public IReadOnlyList<EqBand> Bands
    {
        get { lock (_lock) return [.. _bands.Select(b => new EqBand(b.Freq, b.TargetGain, b.Q))]; }
    }

    public double[] Gains
    {
        get { lock (_lock) return [.. _bands.Select(b => b.TargetGain)]; }
    }

    public double HeadroomDb { get { lock (_lock) return _headroomTarget; } }

    public void SetGains(IReadOnlyList<double> gains)
    {
        lock (_lock)
        {
            for (var i = 0; i < _bands.Count && i < gains.Count; i++)
                _bands[i].TargetGain = Math.Clamp(gains[i], -GainLimitDb, GainLimitDb);
            UpdateHeadroom();
        }
    }

    public void SetBands(IReadOnlyList<EqBand> bands)
    {
        lock (_lock)
        {
            var old = _bands.ToArray();
            _bands.Clear();
            foreach (var b in bands.Take(MaxBands).OrderBy(b => b.Freq))
            {
                _bands.Add(new Band
                {
                    Freq = Math.Clamp(b.Freq, MinFreq, _sampleRate * 0.45),
                    Q = Math.Clamp(b.Q, MinQ, MaxQ),
                    TargetGain = Math.Clamp(b.Gain, -GainLimitDb, GainLimitDb),
                });
            }
            // 不在這裡套 shelf Q:傳進來的是明確的值(設定檔、使用者改過的),
            // 改寫它會和桌面引擎不一致(set_bands 給 dict 時照單全收)
            CarryState(old);
            _stale = true;
            UpdateHeadroom();
        }
    }

    /// <summary>
    /// 就地改一段,沒給的欄位不動。刻意不重新排序(同桌面引擎 set_band):
    /// 前端用索引認頻段,拖頻率越過鄰段時一排序,後續的調整就打到別段。
    /// </summary>
    public void SetBand(int index, double? freq = null, double? q = null, double? gain = null)
    {
        lock (_lock)
        {
            if (index < 0 || index >= _bands.Count) return;
            var b = _bands[index];
            if (freq is { } f) b.Freq = Math.Clamp(f, MinFreq, _sampleRate * 0.45);
            if (q is { } width) b.Q = Math.Clamp(width, MinQ, MaxQ);
            if (gain is { } g) b.TargetGain = Math.Clamp(g, -GainLimitDb, GainLimitDb);
            _stale = true;
            UpdateHeadroom();
        }
    }

    /// <summary>
    /// 沿用舊頻段的濾波器狀態與目前增益,否則每次改頻率/Q 或增刪頻段都會爆音。
    /// 先比對頻率與 Q 相同的;段數沒變時,剩下的照索引對應(正在拖的那一段)。
    /// </summary>
    private void CarryState(Band[] old)
    {
        var used = new bool[old.Length];
        var matched = new bool[_bands.Count];
        void Carry(int to, int from)
        {
            used[from] = matched[to] = true;
            _bands[to].CurrentGain = old[from].CurrentGain;
            _bands[to].Left = old[from].Left;
            _bands[to].Right = old[from].Right;
        }

        for (var i = 0; i < _bands.Count; i++)
            for (var j = 0; j < old.Length; j++)
                if (!used[j] && old[j].Freq == _bands[i].Freq && old[j].Q == _bands[i].Q) { Carry(i, j); break; }

        if (old.Length != _bands.Count) return;
        for (var i = 0; i < _bands.Count; i++)
            if (!matched[i] && !used[i]) Carry(i, i);
    }

    public void Reset()
    {
        lock (_lock)
        {
            foreach (var b in _bands) b.TargetGain = 0;
            UpdateHeadroom();
        }
    }

    private void SetShelfQs()
    {
        // 預設 Q 的兩端換成 shelf 斜率
        if (_bands.Count > 1)
        {
            if (_bands[0].Q == DefaultQ) _bands[0].Q = ShelfQ;
            if (_bands[^1].Q == DefaultQ) _bands[^1].Q = ShelfQ;
        }
    }

    private BiquadCoefficients Coefficients(int index, double gainDb)
    {
        var b = _bands[index];
        if (_bands.Count > 1 && index == 0)
            return BiquadCoefficients.Shelf(b.Freq, gainDb, b.Q, _sampleRate, high: false);
        if (_bands.Count > 1 && index == _bands.Count - 1)
            return BiquadCoefficients.Shelf(b.Freq, gainDb, b.Q, _sampleRate, high: true);
        return BiquadCoefficients.Peaking(b.Freq, gainDb, b.Q, _sampleRate);
    }

    private void UpdateHeadroom()
    {
        if (!AutoHeadroom) { _headroomTarget = 0; return; }
        // 係數每段只算一次;逐頻率點重算會讓音訊執行緒在鎖上等很久
        Span<BiquadCoefficients> c = stackalloc BiquadCoefficients[MaxBands];
        TargetCoefficients(c);
        double peak = 0;
        for (var i = 0; i < 160; i++)
        {
            var f = 20 * Math.Pow(1000, i / 159.0);
            peak = Math.Max(peak, ResponseDb(c[.._bands.Count], f));
        }
        _headroomTarget = Math.Max(0, peak);
    }

    private void TargetCoefficients(Span<BiquadCoefficients> c)
    {
        for (var i = 0; i < _bands.Count; i++) c[i] = Coefficients(i, _bands[i].TargetGain);
    }

    private double ResponseDb(ReadOnlySpan<BiquadCoefficients> c, double f)
    {
        double mag = 1;
        foreach (var k in c) mag *= k.Magnitude(f, _sampleRate);
        return 20 * Math.Log10(Math.Max(mag, 1e-9));
    }

    /// <summary>目標響應曲線(dB),給 UI 畫圖。</summary>
    public double[] Response(IReadOnlyList<double> freqs)
    {
        Span<BiquadCoefficients> c = stackalloc BiquadCoefficients[MaxBands];
        int count;
        double headroom;
        lock (_lock)
        {
            if (!_enabled) return new double[freqs.Count];
            TargetCoefficients(c);
            count = _bands.Count;
            headroom = _headroomTarget;
        }
        // 只在鎖裡取快照,逐點計算放到鎖外,不擋音訊回呼
        var db = new double[freqs.Count];
        for (var i = 0; i < freqs.Count; i++) db[i] = ResponseDb(c[..count], freqs[i]) - headroom;
        return db;
    }

    /// <summary>就地處理交錯立體聲。</summary>
    public void Process(Span<float> stereo)
    {
        lock (_lock)
        {
            var frames = stereo.Length / 2;
            // 區塊級平滑:約 25 ms 時間常數
            var k = 1 - Math.Exp(-frames / (0.025 * _sampleRate));
            var dirty = false;
            var idle = true;
            for (var i = 0; i < _bands.Count; i++)
            {
                var b = _bands[i];
                var target = _enabled ? b.TargetGain : 0;
                var next = b.CurrentGain + (target - b.CurrentGain) * k;
                if (Math.Abs(target - next) < 0.005) next = target;
                if (next != b.CurrentGain) { b.CurrentGain = next; dirty = true; }
                if (b.CurrentGain != 0) idle = false;
            }
            var headTarget = _enabled && AutoHeadroom ? _headroomTarget : 0;
            _headroomCurrent += (headTarget - _headroomCurrent) * k;
            if (Math.Abs(headTarget - _headroomCurrent) < 0.005) _headroomCurrent = headTarget;
            if (_headroomCurrent != 0) idle = false;

            if (idle) return;     // 全平 → 旁通

            if (dirty || _stale)
            {
                _stale = false;
                for (var i = 0; i < _bands.Count; i++)
                {
                    var c = Coefficients(i, _bands[i].CurrentGain);
                    _bands[i].Left.C = c;
                    _bands[i].Right.C = c;
                }
            }

            var makeup = Math.Pow(10, -_headroomCurrent / 20);
            for (var n = 0; n < frames; n++)
            {
                double l = stereo[2 * n], r = stereo[2 * n + 1];
                for (var i = 0; i < _bands.Count; i++)
                {
                    l = _bands[i].Left.Process(l);
                    r = _bands[i].Right.Process(r);
                }
                stereo[2 * n] = (float)(l * makeup);
                stereo[2 * n + 1] = (float)(r * makeup);
            }
        }
    }
}
