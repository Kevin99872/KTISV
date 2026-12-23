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

// ── 頻段重建 / 參數切換 ──
{
    var eq = new ParametricEq(Sr);
    var g = new double[10]; g[5] = 12;
    eq.SetGains(g);
    var x = Sine(1000, 1, 0.1, 0.1);
    Run(eq.Process, x);
    eq.SetBands([.. eq.Bands.Select(b => b with { Gain = 0 })]);   // 增益全零但防削波還在收回
    x = Sine(1000, 1, 0.1, 0.1);
    Run(eq.Process, x);
    Check("EQ 重建頻段後不會瞬間靜音", x.Take(512).Max(Math.Abs) > 0.02f, $"{x.Take(512).Max(Math.Abs):F3}");

    eq = new ParametricEq(Sr) { AutoHeadroom = false };
    eq.SetGains(g);
    x = Sine(1000, 2, 0.1, 0.1);
    var refRms = Rms(x, 0, 2);
    Run(eq.Process, x);
    var bands = eq.Bands.ToArray();
    bands[0] = bands[0] with { Freq = 40 };
    eq.SetBands(bands);
    x = Sine(1000, 1, 0.1, 0.1);
    eq.Process(x.AsSpan(0, 960));
    var first = 0.0;
    for (var i = 240; i < 480; i++) first = Math.Max(first, Math.Abs(x[2 * i]));
    Check("EQ 改頻率時其他段的增益不歸零重來", Db(first / (refRms * Math.Sqrt(2))) > 10,
          $"{Db(first / (refRms * Math.Sqrt(2))):F1} dB");

    eq.AutoHeadroom = true;
    Check("EQ 重新開啟防削波會立刻重算", eq.HeadroomDb > 10, $"{eq.HeadroomDb:F2} dB");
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
    echo.Clear();
    var silent = new float[Sr];
    echo.Process(silent);
    Check("回音:Clear 之後沒有殘響", silent.All(v => v == 0));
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

    var adjusted = JsonSerializer.SerializeToElement(
        await session.HandleAsync("eq_set_band", None(new { target = "mic", index = 3, gain = 4.0 })));
    Check("eq_set_band:gain 有生效", adjusted.GetProperty("gains")[3].GetDouble() == 4);

    var player = session.Mixer.Player;
    player.Load(new DecodedMedia("empty", [], 48000));
    player.Loop = true;
    player.Play();
    var read = Task.Run(() => player.Read(new float[64]));
    Check("播放器:空音檔開循環不會卡死", await Task.WhenAny(read, Task.Delay(1000)) == read);
}

// ── 播完通知 ──
{
    var finished = 0;
    var states = new System.Collections.Concurrent.ConcurrentQueue<string>();
    using var session = new NativeSession(new FakeBackend(), null, TempDir(), (name, data) =>
    {
        if (name == "track_finished") Interlocked.Increment(ref finished);
        if (name == "player") states.Enqueue(JsonSerializer.Serialize(data));
        if (name == "status") states.Enqueue("status");
    });
    var player = session.Mixer.Player;
    player.Load(new DecodedMedia("t", new float[2000], Sr));
    player.Play();
    player.Read(new float[4096]);
    await Until(() => finished > 0);
    await Task.Delay(120);
    Check("播完:送出一次 track_finished", finished == 1, $"{finished}");
    Check("播完:位置停在尾端、finished 為真", player.Finished && Math.Abs(player.Position - player.Duration) < 1e-9);
    player.Play();
    Check("播完再播放:從頭開始", player.Playing && player.Position == 0 && !player.Finished);

    player.Read(new float[4096]);
    player.Load(new DecodedMedia("next", new float[2000], Sr));    // 計時器看到之前就換歌
    player.TakeFinished();
    finished = 0;
    player.Loop = true;
    player.Play();
    player.Read(new float[4096]);
    await Task.Delay(120);
    Check("單曲循環:不送 track_finished", finished == 0 && player.Playing);

    player.Loop = false;
    player.Read(new float[4096]);
    player.Seek(0);
    Check("播完後立刻跳轉:作廢尚未送出的通知", !player.TakeFinished());

    player.Seek(0.01);
    await Task.Delay(120);
    states.Clear();
    player.Stop();
    await Until(() => states.Any(s => s != "status"));
    Check("暫停時按停止:仍推送新的位置", states.Any(s => s.Contains("\"position\":0,")));
    await Until(() => states.Contains("status"));
    Check("每秒推送 status", states.Contains("status"));
}

// ── 設定存檔:頻段、防削波、分離器、裝置 ──
{
    var dir = TempDir();
    var backend = new PhoneBackend();
    using (var a = new NativeSession(backend, null, dir, (_, _) => { }))
    {
        await Send(a, "eq_set_band", new { target = "music", index = 2, freq = 150.0, q = 3.0, gain = 5.0 });
        await Send(a, "eq_set_band", new { target = "music", index = 0, q = 1.41 });
        await Send(a, "eq_add_band", new { target = "mic", freq = 3000.0, gain = -4.0, q = 2.0 });
        await Send(a, "eq_set_headroom", new { target = "mic", enabled = false });
        await Send(a, "set_separator_params", new { strength = 0.6, low_cut = 250.0, high_cut = 7000.0 });
        await Send(a, "set_devices", new { mic = 7, headphone = NativeSession.DefaultDeviceIndex, @virtual = -1 });
        await Send(a, "save_settings");
    }
    backend.MicId = 12;     // 重新插拔後編號變了
    using var b = new NativeSession(backend, null, dir, (_, _) => { });
    var result = await Send(b, "restore_settings");
    var band = b.Mixer.MusicEq.Bands[2];
    Check("還原:頻段的頻率、Q、增益", band is { Freq: 150, Q: 3, Gain: 5 }, $"{band}");
    Check("還原:末端頻段自訂的 Q 不被改成 shelf 預設", b.Mixer.MusicEq.Bands[0].Q == 1.41);
    Check("還原:新增的頻段與防削波開關",
          b.Mixer.MicEq.Bands.Count == 11 && !b.Mixer.MicEq.AutoHeadroom && b.Mixer.MusicEq.AutoHeadroom);
    var sep = b.Mixer.Separator;
    Check("還原:分離器參數", sep is { Strength: 0.6, LowCut: 250, HighCut: 7000 });
    var status = await Send(b, "get_status");
    Check("還原:依名稱找回麥克風", status.GetProperty("mic_device").GetInt32() == 12);
    Check("get_status 帶有 separator 供介面回填",
          status.GetProperty("separator").GetProperty("low_cut").GetDouble() == 250);
    Check("restore_settings 回報成功且沒有錯誤",
          result.GetProperty("restored").GetBoolean() && result.GetProperty("errors").GetArrayLength() == 0);

    // 舊版設定檔:只有增益,沒有任何新欄位
    File.WriteAllText(Path.Combine(dir, "mobile-settings.json"), """
        {"GainsDb":{"music_fader":-6},"Flags":{"mic_muted":true},"MusicEq":[0,0,0,0,0,4,0,0,0,0],
         "MicEq":[1,0,0,0,0,0,0,0,0,0],"MusicEqOn":true,"MicEqOn":false,"RemoveVocals":true,
         "RemoveInstrumental":false,"EchoOn":true,"EchoDelay":200,"EchoFeedback":0.3,"EchoMix":0.2,"EchoDamping":0.4}
        """);
    using var old = new NativeSession(new FakeBackend(), null, dir, (_, _) => { });
    result = await Send(old, "restore_settings");
    Check("舊設定檔:讀得進來",
          result.GetProperty("restored").GetBoolean() && result.GetProperty("errors").GetArrayLength() == 0
          && old.Mixer.MusicEq.Gains[5] == 4 && !old.Mixer.MicEq.Enabled && old.Mixer.Params.Flags["mic_muted"]
          && old.Mixer.MicEq.AutoHeadroom && old.Mixer.Separator.LowCut == 180);

    File.WriteAllText(Path.Combine(dir, "mobile-settings.json"), "{壞掉");
    result = await Send(old, "restore_settings");
    Check("損毀的設定檔:回報錯誤而不是丟例外",
          !result.GetProperty("restored").GetBoolean() && result.GetProperty("errors").GetArrayLength() == 1);
}

// ── 指令缺口 ──
{
    var dir = TempDir();
    var events = new System.Collections.Concurrent.ConcurrentQueue<(string Name, string Data)>();
    var backend = new PhoneBackend();
    using var session = new NativeSession(backend, new FakeDecoder(), dir,
        (name, data) => { if (name == "loaded") events.Enqueue((name, JsonSerializer.Serialize(data))); });

    var devices = await Send(session, "get_devices");
    Check("get_devices:系統預設裝置的編號不是負數(介面才啟動得了音訊)",
          devices.GetProperty("outputs")[0].GetProperty("index").GetInt32() == NativeSession.DefaultDeviceIndex);
    await Send(session, "set_devices", new { headphone = NativeSession.DefaultDeviceIndex, mic = 7 });
    await Send(session, "engine_start");
    Check("set_devices:預設裝置換回後端的 -1", backend.Output == -1 && backend.Input == 7,
          $"{backend.Input}/{backend.Output}");
    var status = await Send(session, "get_status");
    Check("get_status:執行中帶有延遲與緩衝大小",
          status.GetProperty("latency").GetProperty("monitor_ms").GetDouble() == 20
          && status.GetProperty("blocksize").GetInt32() == 256);

    await Send(session, "load", new { source = "a.mp3", autoplay = false });
    await Until(() => !events.IsEmpty);
    events.TryPeek(out var loaded);
    var wave = JsonDocument.Parse(loaded.Data).RootElement.GetProperty("waveform");
    Check("loaded:帶有 1200 格的波形(數字陣列)",
          wave.GetProperty("mix").GetArrayLength() == 1200
          && wave.GetProperty("mix").EnumerateArray().Max(v => v.GetInt32()) == 255);

    var before = session.Mixer.MicEq.Bands;
    await Send(session, "eq_set_band", new { target = "mic", index = 2, freq = 5000.0 });
    Check("eq_set_band:頻率越過鄰段時不重排索引",
          session.Mixer.MicEq.Bands[2].Freq == 5000 && session.Mixer.MicEq.Bands[3].Freq == before[3].Freq);

    await Send(session, "set_separation", new { remove_vocals = true });
    await Send(session, "set_separation", new { remove_instrumental = true });
    Check("set_separation:沒帶的欄位維持原值", session.Mixer.Separator.Mode == SeparationMode.Silence);

    Check("list_custom_models / demucs_probe:回報不可用",
          !(await Send(session, "list_custom_models")).GetProperty("available").GetBoolean()
          && !(await Send(session, "demucs_probe")).GetProperty("available").GetBoolean());
    await Send(session, "set_separation_engine", new { mode = "realtime" });
    await Send(session, "set_separator_quality", new { quality = "fast" });
    var refused = 0;
    foreach (var (cmd, payload) in new (string, object)[]
             { ("set_separation_engine", new { mode = "demucs" }), ("set_separator_quality", new { quality = "quality" }) })
        try { await Send(session, cmd, payload); }
        catch (UnsupportedCommandException) { refused++; }
    Check("分離引擎:只接受即時/低延遲,其他明確拒絕", refused == 2);
}

// ── 開關串流的互斥與取樣率 ──
{
    var backend = new SlowBackend();
    var logs = 0;
    using var session = new NativeSession(backend, null, TempDir(),
        (name, _) => { if (name == "log") Interlocked.Increment(ref logs); });
    var calls = new List<Task>();
    for (var i = 0; i < 6; i++)
    {
        calls.Add(Task.Run(() => Send(session, "engine_start")));
        calls.Add(Task.Run(() => Send(session, "set_devices", new { mic = 0 })));
        calls.Add(Task.Run(() => Send(session, "engine_restart")));
    }
    await Task.WhenAll(calls);
    Check("開關串流:併發指令不會重疊進入後端", backend.MaxInside == 1, $"{backend.MaxInside}");

    await Send(session, "engine_stop");
    backend.Rate = 44100;
    var threw = false;
    try { await Send(session, "engine_start"); }
    catch (InvalidOperationException) { threw = true; }
    Check("取樣率與混音器不一致:停下並回報,不變速播放", threw && !backend.IsRunning && logs == 1);
}

Console.WriteLine($"\n{total - failures}/{total} 通過");
return failures == 0 ? 0 : 1;

static string TempDir() => Directory.CreateTempSubdirectory("ktisv-test").FullName;

static async Task<JsonElement> Send(NativeSession session, string cmd, object? payload = null) =>
    JsonSerializer.SerializeToElement(
        await session.HandleAsync(cmd, JsonSerializer.SerializeToElement(payload ?? new { })));

static async Task Until(Func<bool> done)
{
    for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
}

sealed class PhoneBackend : IAudioBackend
{
    public int MicId = 7;
    public int Input, Output;
    public int SampleRate => 48000;
    public bool IsRunning { get; private set; }
    public IReadOnlyList<AudioDeviceInfo> Inputs =>
        [new(-1, "預設麥克風", "Fake", 1, 48000, IsDefault: true), new(MicId, "USB Mic", "Fake", 1, 48000)];
    public IReadOnlyList<AudioDeviceInfo> Outputs { get; } = [new(-1, "預設輸出", "Fake", 2, 48000, IsDefault: true)];
    public double LatencyMs => 20;
    public void Start(int i, int o, int block, IAudioProcessor p) { IsRunning = true; Input = i; Output = o; }
    public void Stop() => IsRunning = false;
    public void Dispose() { }
}

sealed class SlowBackend : IAudioBackend
{
    private int _inside;
    public int MaxInside;
    public int Rate = 48000;
    public int SampleRate => Rate;
    public bool IsRunning { get; private set; }
    public IReadOnlyList<AudioDeviceInfo> Inputs => [];
    public IReadOnlyList<AudioDeviceInfo> Outputs => [];
    public double LatencyMs => 0;
    private void Enter()
    {
        var n = Interlocked.Increment(ref _inside);
        MaxInside = Math.Max(MaxInside, n);
        Thread.Sleep(5);
        Interlocked.Decrement(ref _inside);
    }
    public void Start(int i, int o, int block, IAudioProcessor p) { Enter(); IsRunning = true; }
    public void Stop() { Enter(); IsRunning = false; }
    public void Dispose() { }
}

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
