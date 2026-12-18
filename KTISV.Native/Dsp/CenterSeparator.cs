namespace KTISV.Native.Dsp;

public enum SeparationMode { Off, RemoveVocals, IsolateVocals, Silence }

/// <summary>
/// 零延遲的中央聲道分離(mid/side)。人聲通常在 mid 的中段頻帶,
/// 所以只移除 low_cut~high_cut 之間的 mid,保住置中的貝斯與大鼓。
/// 與桌面引擎 dsp/separation.py 的演算法一致。
/// </summary>
public sealed class CenterSeparator
{
    private readonly int _sampleRate;
    private Biquad _low, _high;
    private double _lowCut = 180, _highCut = 9000;

    public CenterSeparator(int sampleRate)
    {
        _sampleRate = sampleRate;
        Rebuild();
    }

    public SeparationMode Mode { get; set; } = SeparationMode.Off;
    public double Strength { get; set; } = 1.0;

    public double LowCut
    {
        get => _lowCut;
        set { _lowCut = Math.Clamp(value, 20, 600); Rebuild(); }
    }

    public double HighCut
    {
        get => _highCut;
        set { _highCut = Math.Clamp(value, 2000, _sampleRate * 0.45); Rebuild(); }
    }

    private void Rebuild()
    {
        _low = new Biquad(BiquadCoefficients.LowPass(_lowCut, _sampleRate));
        _high = new Biquad(BiquadCoefficients.HighPass(_highCut, _sampleRate));
    }

    public static SeparationMode FromFlags(bool removeVocals, bool removeInstrumental) =>
        (removeVocals, removeInstrumental) switch
        {
            (true, true) => SeparationMode.Silence,
            (true, false) => SeparationMode.RemoveVocals,
            (false, true) => SeparationMode.IsolateVocals,
            _ => SeparationMode.Off,
        };

    public void Process(Span<float> stereo)
    {
        if (Mode == SeparationMode.Off || Strength <= 0) return;
        if (Mode == SeparationMode.Silence) { stereo.Clear(); return; }

        var s = Strength;
        for (var n = 0; n < stereo.Length / 2; n++)
        {
            double l = stereo[2 * n], r = stereo[2 * n + 1];
            var mid = 0.5 * (l + r);
            var side = 0.5 * (l - r);
            var midLow = _low.Process(mid);
            var midHigh = _high.Process(mid);
            var band = mid - midLow - midHigh;

            double wetL, wetR;
            if (Mode == SeparationMode.RemoveVocals)
            {
                var keep = midLow + midHigh;
                wetL = side + keep;
                wetR = -side + keep;
            }
            else
            {
                wetL = wetR = band;
            }
            stereo[2 * n] = (float)((1 - s) * l + s * wetL);
            stereo[2 * n + 1] = (float)((1 - s) * r + s * wetR);
        }
    }
}
