using KTISV.Native.Audio;
using KTISV.Native.Dsp;

namespace KTISV.Native.Engine;

/// <summary>
/// 手機版的混音核心。拓樸同桌面引擎,只是沒有虛擬麥克風那一路(vc_*),
/// 所以只有耳機輸出:
///   音樂 → 分離 → EQ → 推桿 → ×送耳機 ┐
///   麥克風 → EQ → 回音 → 推桿 → ×監聽 ┴→ 主音量 → 耳機
/// </summary>
public sealed class NativeMixer : IAudioProcessor
{
    // 一次配到平台可能給的最大區塊,音訊回呼裡就不必再配置
    private const int MaxFrames = 8192;
    private float[] _music = new float[MaxFrames * 2];
    private float[] _mic = new float[MaxFrames];
    private float[] _hold = new float[MaxFrames];
    private float[] _out = new float[MaxFrames * 2];

    public NativeMixer(int sampleRate)
    {
        SampleRate = sampleRate;
        Params = new MixerParams(sampleRate);
        MusicEq = new ParametricEq(sampleRate);
        MicEq = new ParametricEq(sampleRate);
        Separator = new CenterSeparator(sampleRate);
        MicEcho = new Echo(sampleRate);
        MusicInMeter = new LevelMeter(sampleRate);
        MusicOutMeter = new LevelMeter(sampleRate);
        MicInMeter = new LevelMeter(sampleRate);
        MicOutMeter = new LevelMeter(sampleRate);
        HeadphoneMeter = new LevelMeter(sampleRate);
        VirtualMeter = new LevelMeter(sampleRate);
    }

    public int SampleRate { get; }
    public MixerParams Params { get; }
    public ParametricEq MusicEq { get; }
    public ParametricEq MicEq { get; }
    public CenterSeparator Separator { get; }
    public Echo MicEcho { get; }
    public Player Player { get; } = new();

    public LevelMeter MusicInMeter { get; }
    public LevelMeter MusicOutMeter { get; }
    public LevelMeter MicInMeter { get; }
    public LevelMeter MicOutMeter { get; }
    public LevelMeter HeadphoneMeter { get; }
    public LevelMeter VirtualMeter { get; }

    public void Process(ReadOnlySpan<float> micMono, Span<float> outStereo)
    {
        var frames = outStereo.Length / 2;
        if (_music.Length < frames * 2) { _music = new float[frames * 2]; _out = new float[frames * 2]; }
        if (_mic.Length < frames) { _mic = new float[frames]; _hold = new float[frames]; }

        var music = _music.AsSpan(0, frames * 2);
        var mic = _mic.AsSpan(0, frames);
        var mix = _out.AsSpan(0, frames * 2);

        // ── 音樂 ──
        Player.Read(music);
        MusicInMeter.Process(music, 2);
        Separator.Process(music);
        MusicEq.Process(music);
        if (Params.Flags["music_muted"]) music.Clear();
        Params.Gain("music_fader").Apply(music, 2);
        MusicOutMeter.Process(music, 2);

        // ── 麥克風(單聲道處理,最後才展成雙聲道)──
        if (micMono.Length >= frames) micMono[..frames].CopyTo(mic); else mic.Clear();
        MicInMeter.Process(mic, 1);
        // EQ 吃交錯立體聲:把單聲道暫放在 mix 的前半,複製成 L=R
        for (var i = 0; i < frames; i++) { mix[2 * i] = mic[i]; mix[2 * i + 1] = mic[i]; }
        MicEq.Process(mix);
        for (var i = 0; i < frames; i++) mic[i] = mix[2 * i];
        MicEcho.Process(mic);
        if (Params.Flags["mic_muted"]) mic.Clear();
        Params.Gain("mic_fader").Apply(mic, 1);
        MicOutMeter.Process(mic, 1);

        // ── 耳機:音樂 × 送耳機 + 麥克風 × 監聽 ──
        Params.Gain("send_music_hp").Apply(music, 2);
        music.CopyTo(mix);

        if (Params.Flags["monitor_self"])
        {
            var hold = _hold.AsSpan(0, frames);
            mic.CopyTo(hold);
            Params.Gain("send_mic_monitor").Apply(hold, 1);
            for (var i = 0; i < frames; i++)
            {
                mix[2 * i] += hold[i];
                mix[2 * i + 1] += hold[i];
            }
        }

        Params.Gain("master_hp").Apply(mix, 2);
        for (var i = 0; i < mix.Length; i++)       // 硬限幅,保護耳朵
            mix[i] = Math.Clamp(mix[i], -1f, 1f);
        HeadphoneMeter.Process(mix, 2);
        mix.CopyTo(outStereo);
    }
}
