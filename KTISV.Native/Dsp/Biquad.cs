namespace KTISV.Native.Dsp;

/// <summary>二階 IIR 濾波器係數(a0 已正規化為 1),公式出自 RBJ Audio EQ Cookbook。</summary>
public readonly record struct BiquadCoefficients(double B0, double B1, double B2, double A1, double A2)
{
    public static BiquadCoefficients Identity => new(1, 0, 0, 0, 0);

    private static BiquadCoefficients Normalize(double b0, double b1, double b2,
                                                double a0, double a1, double a2)
        => new(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

    public static BiquadCoefficients Peaking(double f0, double gainDb, double q, double sr)
    {
        var a = Math.Pow(10, gainDb / 40);
        var w0 = 2 * Math.PI * f0 / sr;
        var alpha = Math.Sin(w0) / (2 * q);
        var cos = Math.Cos(w0);
        return Normalize(1 + alpha * a, -2 * cos, 1 - alpha * a,
                         1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    public static BiquadCoefficients Shelf(double f0, double gainDb, double q, double sr, bool high)
    {
        var a = Math.Pow(10, gainDb / 40);
        var w0 = 2 * Math.PI * f0 / sr;
        var cos = Math.Cos(w0);
        var sin = Math.Sin(w0);
        // Q 大又增益深時根號內會變負 → NaN,整條濾波鏈就會被污染。夾住它。
        var radicand = (a + 1 / a) * (1 / q - 1) + 2;
        var alpha = sin / 2 * Math.Sqrt(Math.Max(radicand, 0.05));
        var t = 2 * Math.Sqrt(a) * alpha;

        if (high)
            return Normalize(
                a * ((a + 1) + (a - 1) * cos + t),
                -2 * a * ((a - 1) + (a + 1) * cos),
                a * ((a + 1) + (a - 1) * cos - t),
                (a + 1) - (a - 1) * cos + t,
                2 * ((a - 1) - (a + 1) * cos),
                (a + 1) - (a - 1) * cos - t);

        return Normalize(
            a * ((a + 1) - (a - 1) * cos + t),
            2 * a * ((a - 1) - (a + 1) * cos),
            a * ((a + 1) - (a - 1) * cos - t),
            (a + 1) + (a - 1) * cos + t,
            -2 * ((a - 1) + (a + 1) * cos),
            (a + 1) + (a - 1) * cos - t);
    }

    /// <summary>二階 Butterworth(Q = 1/√2)低通。</summary>
    public static BiquadCoefficients LowPass(double f0, double sr)
    {
        var w0 = 2 * Math.PI * f0 / sr;
        var alpha = Math.Sin(w0) / (2 * 0.70710678118654752);
        var cos = Math.Cos(w0);
        return Normalize((1 - cos) / 2, 1 - cos, (1 - cos) / 2,
                         1 + alpha, -2 * cos, 1 - alpha);
    }

    public static BiquadCoefficients HighPass(double f0, double sr)
    {
        var w0 = 2 * Math.PI * f0 / sr;
        var alpha = Math.Sin(w0) / (2 * 0.70710678118654752);
        var cos = Math.Cos(w0);
        return Normalize((1 + cos) / 2, -(1 + cos), (1 + cos) / 2,
                         1 + alpha, -2 * cos, 1 - alpha);
    }

    /// <summary>在頻率 f 的振幅響應(線性倍率)。</summary>
    public double Magnitude(double f, double sr)
    {
        var w = 2 * Math.PI * f / sr;
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
        var nr = B0 + B1 * c1 + B2 * c2;
        var ni = -(B1 * s1 + B2 * s2);
        var dr = 1 + A1 * c1 + A2 * c2;
        var di = -(A1 * s1 + A2 * s2);
        return Math.Sqrt((nr * nr + ni * ni) / (dr * dr + di * di));
    }
}

/// <summary>單聲道 transposed direct form II 濾波器,帶狀態。</summary>
public struct Biquad
{
    public BiquadCoefficients C;
    private double _z1, _z2;

    public Biquad(BiquadCoefficients c) { C = c; _z1 = _z2 = 0; }

    public double Process(double x)
    {
        var y = C.B0 * x + _z1;
        _z1 = C.B1 * x - C.A1 * y + _z2;
        _z2 = C.B2 * x - C.A2 * y;
        return y;
    }

    public void Reset() => _z1 = _z2 = 0;
}
