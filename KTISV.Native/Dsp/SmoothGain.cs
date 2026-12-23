namespace KTISV.Native.Dsp;

public static class GainMath
{
    public const double MinDb = -60.0;

    public static double DbToLin(double db) => db <= MinDb ? 0.0 : Math.Pow(10, db / 20);

    public static double LinToDb(double lin) => lin <= 1e-9 ? -120.0 : 20 * Math.Log10(lin);
}

/// <summary>以固定斜率漸進到目標值的增益,避免推桿造成的拉鍊雜訊。</summary>
public sealed class SmoothGain
{
    private readonly double _rampFrames;
    private double _current;

    public SmoothGain(double value = 1.0, double rampMs = 20.0, int sampleRate = 48000)
    {
        _current = Target = value;
        _rampFrames = Math.Max(1.0, rampMs * 1e-3 * sampleRate);
    }

    public double Target { get; set; }
    public double Current => _current;

    /// <summary>把增益乘到 <paramref name="buffer"/>(交錯,<paramref name="channels"/> 聲道)。</summary>
    public void Apply(Span<float> buffer, int channels)
    {
        var frames = buffer.Length / channels;
        var start = _current;
        var target = Target;        // 只讀一次:中途被改掉會讓增益直接跳到新值
        if (start == target)
        {
            if (start == 1.0) return;
            var g = (float)start;
            for (var i = 0; i < buffer.Length; i++) buffer[i] *= g;
            return;
        }

        var maxStep = frames / _rampFrames;
        var delta = target - start;
        var end = Math.Abs(delta) <= maxStep ? target : start + Math.CopySign(maxStep, delta);
        _current = end;
        for (var n = 0; n < frames; n++)
        {
            var g = (float)(start + (end - start) * n / frames);
            for (var c = 0; c < channels; c++) buffer[n * channels + c] *= g;
        }
    }
}
