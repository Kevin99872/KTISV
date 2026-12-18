namespace KTISV.Native.Audio;

public sealed record AudioDeviceInfo(int Index, string Name, string HostApi, int Channels,
                                     int SampleRate, bool IsVirtual = false, bool IsDefault = false);

/// <summary>音訊回呼:拿到一段麥克風(單聲道),填滿同樣長度的立體聲(交錯)輸出。</summary>
public interface IAudioProcessor
{
    void Process(ReadOnlySpan<float> micMono, Span<float> outStereo);
}

/// <summary>各平台的即時音訊 I/O(Android: AAudio/Oboe 或 AudioRecord+AudioTrack;iOS: AVAudioEngine)。</summary>
public interface IAudioBackend : IDisposable
{
    int SampleRate { get; }
    bool IsRunning { get; }

    IReadOnlyList<AudioDeviceInfo> Inputs { get; }
    IReadOnlyList<AudioDeviceInfo> Outputs { get; }

    /// <summary>開始串流。沒有麥克風權限等失敗要丟出帶說明的例外。</summary>
    void Start(int inputIndex, int outputIndex, int blockFrames, IAudioProcessor processor);

    void Stop();

    /// <summary>量到的來回延遲(毫秒),量不到回傳 0。</summary>
    double LatencyMs { get; }
}

/// <summary>解碼後的整首歌:交錯立體聲 float,取樣率已轉成引擎的取樣率。</summary>
public sealed record DecodedMedia(string Title, float[] Stereo, int SampleRate)
{
    public double DurationSeconds => Stereo.Length / 2.0 / SampleRate;
}

/// <summary>各平台的檔案解碼(Android: MediaExtractor+MediaCodec;iOS: AVAudioFile / ExtAudioFile)。</summary>
public interface IMediaDecoder
{
    Task<DecodedMedia> DecodeAsync(string source, int targetSampleRate,
                                   IProgress<double>? progress, CancellationToken cancellation);
}
