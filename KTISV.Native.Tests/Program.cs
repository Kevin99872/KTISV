using System.Text.Json;
using KTISV.Native.Audio;
using KTISV.Native.Dsp;
using KTISV.Native.Engine;

const int Sr = 48000;
var failures = 0;
var total = 0;

void Check(string name, bool ok, string detail = "")
{
    total++;
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
}

// 穩態 RMS(丟掉前 0.5 秒的暫態)
double Rms(float[] x, int channel, int channels)
{
    double sum = 0; var n = 0;
    for (var i = Sr / 2; i < x.Length / channels; i++) { var v = x[i * channels + channel]; sum += v * v; n++; }
    return Math.Sqrt(sum / n);
}
double Db(double v) => 20 * Math.Log10(Math.Max(v, 1e-12));

float[] Sine(double f, int seconds, double left, double right)
{
    var x = new float[Sr * seconds * 2];
    for (var i = 0; i < Sr * seconds; i++)
    {
        var s = Math.Sin(2 * Math.PI * f * i / Sr);
        x[2 * i] = (float)(left * s); x[2 * i + 1] = (float)(right * s);
    }
    return x;
}

void Run(Action<Span<float>> process, float[] x, int block = 256)
{
    for (var i = 0; i < x.Length; i += block * 2)
        process(x.AsSpan(i, Math.Min(block * 2, x.Length - i)));
}

// ── EQ ──
{
    var eq = new ParametricEq(Sr) { AutoHeadroom = false };
    var x = Sine(1000, 3, 0.1, 0.1);
    var refRms = Rms(x, 0, 2);
    Run(eq.Process, x);
    Check("EQ 全平:不改變訊號", Math.Abs(Db(Rms(x, 0, 2) / refRms)) < 0.01);

    var gains = new double[10]; gains[5] = 6;       // 1 kHz +6 dB
    eq.SetGains(gains);
    x = Sine(1000, 3, 0.1, 0.1);
    Run(eq.Process, x);
    var gain = Db(Rms(x, 0, 2) / refRms);
    Check("EQ 1 kHz +6 dB 實測", Math.Abs(gain - 6) < 0.15, $"{gain:F2} dB");

    var response = eq.Response([1000.0])[0];
    Check("EQ 響應曲線與實測一致", Math.Abs(response - gain) < 0.15, $"{response:F2} dB");

    eq.Enabled = false;
    x = Sine(1000, 3, 0.1, 0.1);
    Run(eq.Process, x);
    Check("EQ 停用後收回平坦", Math.Abs(Db(Rms(x, 0, 2) / refRms)) < 0.05);

    var head = new ParametricEq(Sr);
    var g2 = new double[10]; g2[5] = 12;
    head.SetGains(g2);
    x = Sine(1000, 3, 0.1, 0.1);
    Run(head.Process, x);
    Check("EQ 自動防削波:峰值不因推高而變大", Math.Abs(Db(Rms(x, 0, 2) / refRms)) < 0.3,
          $"{Db(Rms(x, 0, 2) / refRms):F2} dB");

    var b = eq.Bands;
    Check("EQ 預設 10 段", b.Count == 10 && Math.Abs(b[0].Freq - 31.25) < 1e-9);
}

// ── 分離 ──
{
    var sep = new CenterSeparator(Sr) { Mode = SeparationMode.RemoveVocals };
    var center = Sine(1000, 3, 0.5, 0.5);                // 置中人聲頻段
    var refC = Rms(center, 0, 2);
    Run(sep.Process, center);
    var cut = Db(Rms(center, 0, 2) / refC);
    Check("分離:置中 1 kHz 被壓低 ≥ 20 dB", cut < -20, $"{cut:F1} dB");

    sep = new CenterSeparator(Sr) { Mode = SeparationMode.RemoveVocals };
    var wide = Sine(1000, 3, 0.5, -0.5);                 // 左右反相 = 全是 side
    var refW = Rms(wide, 0, 2);
    Run(sep.Process, wide);
    Check("分離:側邊內容原封不動", Math.Abs(Db(Rms(wide, 0, 2) / refW)) < 0.1);

    sep = new CenterSeparator(Sr) { Mode = SeparationMode.RemoveVocals };
    var bass = Sine(60, 3, 0.5, 0.5);                    // 置中低頻(貝斯)要保住
    var refB = Rms(bass, 0, 2);
    Run(sep.Process, bass);
    Check("分離:置中低頻(貝斯)保留", Db(Rms(bass, 0, 2) / refB) > -1.5,
          $"{Db(Rms(bass, 0, 2) / refB):F2} dB");
}

// ── 回音 ──
{
    var echo = new Echo(Sr) { Enabled = true, DelayMs = 100, Feedback = 0.5, Mix = 1, Damping = 0 };
    var x = new float[Sr];
    x[0] = 1;
    echo.Process(x);
    var d = 100 * Sr / 1000;
    Check("回音:第一個反射落在 100 ms", Math.Abs(x[d] - 1) < 1e-4, $"{x[d]:F3}");
    Check("回音:第二個反射被回授縮成一半", Math.Abs(x[2 * d] - 0.5) < 1e-3, $"{x[2 * d]:F3}");
}

// ── SmoothGain ──
{
    var g = new SmoothGain(1.0, 20, Sr) { Target = 0 };
    var x = Enumerable.Repeat(1f, 2 * 256).ToArray();
    g.Apply(x, 2);
    Check("增益斜坡:第一個區塊還沒歸零", x[^1] > 0 && x[0] == 1f);
}

// ── Session ──
{
    var events = new List<string>();
    using var session = new NativeSession(new FakeBackend(), new FakeDecoder(),
        Path.Combine(Path.GetTempPath(), "ktisv-native-test-" + Guid.NewGuid()),
        (name, _) => { lock (events) events.Add(name); });

    JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);
    async Task<JsonElement> Call(string cmd, object? o = null) =>
        JsonSerializer.SerializeToElement(await session.HandleAsync(cmd, Args(o ?? new { })));

    var status = await Call("get_status");
    Check("get_status 帶有 params / music_eq / mic_eq",
          status.TryGetProperty("params", out _) && status.TryGetProperty("music_eq", out _)
          && status.TryGetProperty("mic_eq", out _));

    await Call("set_gains", new { db = new Dictionary<string, double> { ["music_fader"] = -6 } });
    var lin = (await Call("get_status")).GetProperty("params").GetProperty("music_fader").GetDouble();
    Check("set_gains:-6 dB → 線性 0.501", Math.Abs(lin - 0.501) < 0.002, $"{lin:F3}");

    var info = await Call("eq_info");
    Check("eq_info:兩組各 10 段",
          info.GetProperty("music").GetProperty("bands").GetArrayLength() == 10
          && info.GetProperty("mic").GetProperty("bands").GetArrayLength() == 10);

    var added = await Call("eq_add_band", new { target = "mic", freq = 3000.0, gain = 3.0, q = 1.41 });
    Check("eq_add_band:變 11 段", added.GetProperty("bands").GetArrayLength() == 11);

    var dev = await Call("get_devices");
    Check("get_devices:有輸入與輸出、沒有虛擬裝置",
          dev.GetProperty("inputs").GetArrayLength() == 1 && !dev.GetProperty("has_virtual_output").GetBoolean());

    var threw = false;
    try { await session.HandleAsync("search", Args(new { query = "x" })); }
    catch (UnsupportedCommandException) { threw = true; }
    Check("search:明確回報不支援,而不是默默吞掉", threw);

    await Call("load", new { source = "fake.mp3", autoplay = true });
    for (var i = 0; i < 100 && !events.Contains("loaded"); i++) await Task.Delay(20);
    Check("load:解碼完成後發出 loaded 事件", events.Contains("loaded"));
    Check("load:autoplay 後在播放", session.Mixer.Player.Playing);

    // 整條混音鏈:直接餵回呼,看音樂有沒有走到耳機
    var mic = new float[256];
    var outBuf = new float[512];
    for (var i = 0; i < 40; i++) session.Mixer.Process(mic, outBuf);
    Check("混音:音樂進得了耳機", outBuf.Any(v => Math.Abs(v) > 0.01));

    await Call("set_flag", new { name = "music_muted", value = true });
    for (var i = 0; i < 40; i++) session.Mixer.Process(mic, outBuf);
    Check("混音:音樂靜音後耳機無聲", outBuf.All(v => Math.Abs(v) < 1e-4));

    await Call("save_settings");
    var restored = await Call("restore_settings");
    Check("設定存檔 → 還原", restored.GetProperty("restored").GetBoolean());
}

{
    var backend = new FakeBackend();
    var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
    using var session = new NativeSession(backend, new ProgressDecoder(),
        Directory.CreateTempSubdirectory("ktisv-test").FullName,
        (name, _) => { if (name is "progress" or "loaded") events.Enqueue(name); });
    JsonElement None(object o) => JsonSerializer.SerializeToElement(o);

    await session.HandleAsync("engine_start", None(new { }));
    await session.HandleAsync("set_audio_options", None(new { blocksize = 512 }));
    Check("緩衝大小:執行中變更會重開串流並生效", backend.Block == 512, $"{backend.Block}");

    await session.HandleAsync("load", None(new { source = "x.wav", autoplay = false }));
    for (var i = 0; i < 200 && !events.Contains("loaded"); i++) await Task.Delay(10);
    await Task.Delay(50);
    Check("load:loaded 之後不會再冒出忙碌中的進度", events.LastOrDefault() == "loaded",
          string.Join(",", events.TakeLast(3)));

    var player = session.Mixer.Player;
    player.Load(new DecodedMedia("empty", [], 48000));
    player.Loop = true;
    player.Play();
    var read = Task.Run(() => player.Read(new float[64]));
    Check("播放器:空音檔開循環不會卡死", await Task.WhenAny(read, Task.Delay(1000)) == read);
}

Console.WriteLine($"\n{total - failures}/{total} 通過");
return failures == 0 ? 0 : 1;

sealed class FakeBackend : IAudioBackend
{
    public int SampleRate => 48000;
    public bool IsRunning { get; private set; }
    public IReadOnlyList<AudioDeviceInfo> Inputs { get; } = [new(0, "Mic", "Fake", 1, 48000, IsDefault: true)];
    public IReadOnlyList<AudioDeviceInfo> Outputs { get; } = [new(0, "Speaker", "Fake", 2, 48000, IsDefault: true)];
    public double LatencyMs => 0;
    public int Block { get; private set; }
    public void Start(int i, int o, int block, IAudioProcessor p) { IsRunning = true; Block = block; }
    public void Stop() => IsRunning = false;
    public void Dispose() { }
}

sealed class ProgressDecoder : IMediaDecoder
{
    public Task<DecodedMedia> DecodeAsync(string source, int sr, IProgress<double>? progress, CancellationToken ct)
    {
        for (var i = 1; i <= 100; i++) progress?.Report(i / 100.0);
        return Task.FromResult(new DecodedMedia("p", new float[sr * 2], sr));
    }
}

sealed class FakeDecoder : IMediaDecoder
{
    public Task<DecodedMedia> DecodeAsync(string source, int sr, IProgress<double>? progress, CancellationToken ct)
    {
        var x = new float[sr * 2 * 2];                   // 2 秒 440 Hz,雙聲道
        for (var i = 0; i < sr * 2; i++)
            x[2 * i] = x[2 * i + 1] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / sr));
        return Task.FromResult(new DecodedMedia("test", x, sr));
    }
}
