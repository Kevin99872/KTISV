namespace KTISV.Native.Dsp;

/// <summary>電平表:峰值瞬間跟上、緩慢釋放;RMS 單極平滑;全部以 dBFS 回報。</summary>
public sealed class LevelMeter(int sampleRate)
{
    public const double FloorDb = -72.0;

    private double _rmsSq, _holdTimer;
    private int _clipped;       // 音訊執行緒設、計時器執行緒取走,要原子操作

    public double PeakDb { get; private set; } = FloorDb;
    public double RmsDb { get; private set; } = FloorDb;
    public double HoldDb { get; private set; } = FloorDb;
    public bool Clipped => Volatile.Read(ref _clipped) != 0;

    private static double ToDb(double lin) => lin <= 1e-9 ? FloorDb : Math.Max(FloorDb, 20 * Math.Log10(lin));

    public void Process(ReadOnlySpan<float> block, int channels)
    {
        if (block.Length == 0) return;
        var dt = block.Length / channels / (double)sampleRate;

        double peak = 0, sum = 0;
        foreach (var v in block)
        {
            var a = Math.Abs(v);
            if (a > peak) peak = a;
            sum += (double)v * v;
        }
        if (peak >= 0.999) Volatile.Write(ref _clipped, 1);

        var peakDb = ToDb(peak);
        PeakDb = peakDb >= PeakDb ? peakDb : Math.Max(FloorDb, PeakDb - 26.0 * dt);

        var alpha = 1 - Math.Exp(-dt / 0.3);
        _rmsSq += alpha * (sum / block.Length - _rmsSq);
        RmsDb = ToDb(Math.Sqrt(Math.Max(_rmsSq, 0)));

        _holdTimer -= dt;
        if (PeakDb >= HoldDb || _holdTimer <= 0)
        {
            HoldDb = PeakDb;
            _holdTimer = 1.2;
        }
    }

    /// <summary>取走目前的讀數並清掉削波旗標(與桌面引擎的 snapshot 一致)。</summary>
    public object Snapshot()
    {
        var clip = Interlocked.Exchange(ref _clipped, 0) != 0;
        return new { rms = Math.Round(RmsDb, 1), peak = Math.Round(PeakDb, 1),
                     hold = Math.Round(HoldDb, 1), clip };
    }
}
