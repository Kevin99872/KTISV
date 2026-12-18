using KTISV.Native.Dsp;

namespace KTISV.Native.Engine;

/// <summary>與桌面引擎同名的八個增益與四個旗標。增益內部存線性值。</summary>
public sealed class MixerParams(int sampleRate)
{
    public static readonly string[] GainNames =
        ["music_fader", "mic_fader", "send_music_hp", "send_music_vc", "send_mic_vc",
         "send_mic_monitor", "master_hp", "master_vc"];

    public static readonly string[] FlagNames =
        ["monitor_self", "monitor_send", "mic_muted", "music_muted"];

    private readonly Dictionary<string, SmoothGain> _gains =
        GainNames.ToDictionary(n => n, n => new SmoothGain(1.0, 20, sampleRate));

    public Dictionary<string, bool> Flags { get; } = new()
    {
        ["monitor_self"] = true, ["monitor_send"] = true,
        ["mic_muted"] = false, ["music_muted"] = false,
    };

    public SmoothGain Gain(string name) => _gains[name];

    public bool TryGain(string name, out SmoothGain gain) => _gains.TryGetValue(name, out gain!);

    public Dictionary<string, object> Snapshot()
    {
        var d = new Dictionary<string, object>();
        foreach (var n in GainNames) d[n] = _gains[n].Target;
        foreach (var (k, v) in Flags) d[k] = v;
        return d;
    }
}
