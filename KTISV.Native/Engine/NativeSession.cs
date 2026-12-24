using System.Text.Json;
using KTISV.Native.Audio;
using KTISV.Native.Dsp;

namespace KTISV.Native.Engine;

/// <summary>引擎不支援的指令(例如手機版的 YouTube 下載)。訊息直接顯示給使用者。</summary>
public sealed class UnsupportedCommandException(string message) : Exception(message);

/// <summary>
/// 手機版的指令分派,指令名稱與回傳欄位對齊桌面引擎的 session.py,
/// 前端的 ViewModel 因此不必知道背後是 Python 還是 C#。
/// 沒做的指令一律丟 <see cref="UnsupportedCommandException"/>,不要默默吞掉。
/// </summary>
public sealed class NativeSession : IDisposable
{
    public const string Version = "mobile-2.0.0";

    /// <summary>
    /// 「系統預設裝置」對前端用的編號。後端用 -1,但前端把負數當成「(不使用)」,
    /// 照原樣送出去的話「啟動音訊」會一直回「請至少選一個輸出裝置」。
    /// </summary>
    public const int DefaultDeviceIndex = 1_000_000;

    private const int WaveformBins = 1200;

    private readonly IAudioBackend _backend;
    private readonly IMediaDecoder? _decoder;
    private readonly Action<string, object?> _emit;
    private readonly string _settingsPath;
    private readonly Timer _timer;
    private CancellationTokenSource? _loadCancel;
    private int _selectedInput = -1, _selectedOutput = -1, _blockFrames = 256;
    private volatile bool _busy;    // 解碼執行緒寫、命令執行緒讀
    // 開關串流要排隊:engine_start 在執行緒池跑,set_devices 可能同時從 UI 執行緒進來。
    // 用非同步的號誌,等待時不卡住 UI 執行緒。
    private readonly SemaphoreSlim _audioGate = new(1, 1);
    private volatile bool _disposed;
    private (bool, double, double, bool) _lastPlayer;
    private int _ticks;

    public NativeSession(IAudioBackend backend, IMediaDecoder? decoder, string dataDirectory,
                         Action<string, object?> emit)
    {
        _backend = backend;
        _decoder = decoder;
        _emit = emit;
        Directory.CreateDirectory(dataDirectory);
        _settingsPath = Path.Combine(dataDirectory, "mobile-settings.json");
        Mixer = new NativeMixer(backend.SampleRate);
        _timer = new Timer(_ => Tick(), null, 40, 40);
    }

    public NativeMixer Mixer { get; }

    private void Tick()
    {
        try
        {
            _emit("meters", new
            {
                music_in = Mixer.MusicInMeter.Snapshot(), music_out = Mixer.MusicOutMeter.Snapshot(),
                mic_in = Mixer.MicInMeter.Snapshot(), mic_out = Mixer.MicOutMeter.Snapshot(),
                hp_out = Mixer.HeadphoneMeter.Snapshot(), vc_out = Mixer.VirtualMeter.Snapshot(),
            });
            var player = Mixer.Player;
            // 先取走「播完」旗標再讀狀態,送出去的狀態一定是播完之後的
            var finished = player.TakeFinished();
            var current = (player.Playing, player.Position, player.Duration, player.Loop);
            // 有變化才送:播放中每拍都變;暫停時按停止/跳轉也要讓介面跟上
            if (finished || !current.Equals(_lastPlayer)) _emit("player", player.State());
            _lastPlayer = current;
            if (finished) _emit("track_finished", player.State());
            // 1 Hz 的整體狀態:音訊執行緒自己掛掉(拔耳機、來電)時介面才知道
            if (++_ticks % 25 == 0) _emit("status", Status());
        }
        catch (Exception) { /* 計時器回呼不能讓例外逃出去 */ }
    }

    // ── 狀態 ────────────────────────────────────────────────────────
    private object EqState(ParametricEq eq) => new
    {
        enabled = eq.Enabled, gains = eq.Gains, auto_headroom = eq.AutoHeadroom,
        headroom_db = Math.Round(eq.HeadroomDb, 2),
        bands = eq.Bands.Select(b => new { freq = b.Freq, gain = b.Gain, q = b.Q }),
    };

    public object Status() => new
    {
        version = Version,
        running = _backend.IsRunning,
        ffmpeg = true,          // 解碼由平台提供,這個旗標只用來抑制桌面版的警告
        player = Mixer.Player.State(),
        busy = _busy,
        @params = Mixer.Params.Snapshot(),
        music_eq = EqState(Mixer.MusicEq),
        mic_eq = EqState(Mixer.MicEq),
        mic_echo = new
        {
            enabled = Mixer.MicEcho.Enabled, delay_ms = Mixer.MicEcho.DelayMs,
            feedback = Mixer.MicEcho.Feedback, mix = Mixer.MicEcho.Mix,
            damping = Mixer.MicEcho.Damping,
        },
        remove_vocals = Mixer.Separator.Mode is SeparationMode.RemoveVocals or SeparationMode.Silence,
        remove_instrumental = Mixer.Separator.Mode is SeparationMode.IsolateVocals or SeparationMode.Silence,
        separation_engine = "fast",
        xruns = 0, cpu = 0.0,
        latency_ms = _backend.LatencyMs,
        // 量不到就整個省略:介面會把「有 latency 但沒有數字」當成裝置沒選好
        latency = _backend.IsRunning && _backend.LatencyMs > 0
            ? new { monitor_ms = Math.Round(_backend.LatencyMs, 1) } : null,
        blocksize = _blockFrames,
        headphone_device = UiIndex(_selectedOutput),
        mic_device = UiIndex(_selectedInput),
        separator = SeparatorInfo(),
    };

    private object SeparatorInfo() => new
    {
        quality = "fast", strength = Mixer.Separator.Strength,
        low_cut = Mixer.Separator.LowCut, high_cut = Mixer.Separator.HighCut,
        latency_ms = 0.0,
    };

    private static int UiIndex(int backend) => backend < 0 ? DefaultDeviceIndex : backend;

    private static int BackendIndex(int ui) => ui == DefaultDeviceIndex ? -1 : ui;

    private static double Num(JsonElement a, string name, double fallback = 0) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    private static double? Optional(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static bool? Flag(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static string Str(JsonElement a, string name, string fallback = "") =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private ParametricEq Eq(JsonElement a) => Str(a, "target") switch
    {
        "music" => Mixer.MusicEq,
        "mic" => Mixer.MicEq,
        var t => throw new ArgumentException($"未知的 EQ 目標: {t}"),
    };

    private object EqLayout() => new
    {
        bands = Mixer.MusicEq.Bands.Select(b => b.Freq),
        music = EqState(Mixer.MusicEq), mic = EqState(Mixer.MicEq),
    };

    private static EqBand[] ReadBandSpecs(JsonElement a)
    {
        if (!a.TryGetProperty("bands", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("缺少 bands");
        return [.. arr.EnumerateArray().Select(b => new EqBand(
            Num(b, "freq", 1000), Num(b, "gain"), Num(b, "q", ParametricEq.DefaultQ)))];
    }

    // ── 指令 ────────────────────────────────────────────────────────
    public async Task<object?> HandleAsync(string cmd, JsonElement a)
    {
        switch (cmd)
        {
            case "ping": return new { pong = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), version = Version };
            case "hello": return new { version = Version };
            case "get_status": return Status();
            case "shutdown": Dispose(); return new { ok = true };

            case "get_devices": return GetDevices();
            case "set_devices":
                _selectedInput = BackendIndex((int)Num(a, "mic", Num(a, "input", UiIndex(_selectedInput))));
                _selectedOutput = BackendIndex((int)Num(a, "headphone", Num(a, "output", UiIndex(_selectedOutput))));
                await WithAudioAsync(RestartIfRunning);
                return Status();
            case "set_audio_options":
                // 欄位名稱要和桌面引擎一樣(blocksize),打錯字的話緩衝大小選了等於沒選
                _blockFrames = Math.Clamp((int)Num(a, "blocksize", _blockFrames), 64, 4096);
                await WithAudioAsync(RestartIfRunning);
                return Status();
            case "engine_start":
                await WithAudioAsync(() => { if (!_backend.IsRunning) StartAudio(); });
                return Status();
            case "engine_stop":
                await WithAudioAsync(_backend.Stop);
                return Status();
            case "engine_restart":
                await WithAudioAsync(() => { _backend.Stop(); StartAudio(); });
                return Status();

            case "set_gains":
                if (a.TryGetProperty("db", out var db) && db.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in db.EnumerateObject())
                        if (Mixer.Params.TryGain(p.Name, out var g) && p.Value.ValueKind == JsonValueKind.Number)
                            g.Target = GainMath.DbToLin(p.Value.GetDouble());
                }
                return new { ok = true };
            case "set_gain":
                if (Mixer.Params.TryGain(Str(a, "name"), out var one))
                    one.Target = a.TryGetProperty("db", out _)
                        ? GainMath.DbToLin(Num(a, "db")) : Math.Max(0, Num(a, "value", one.Target));
                return new { ok = true };
            case "set_flag":
                {
                    var name = Str(a, "name");
                    if (!Mixer.Params.Flags.ContainsKey(name)) throw new ArgumentException($"未知的旗標: {name}");
                    Mixer.Params.Flags[name] = Flag(a, "value") ?? false;
                    return new { ok = true };
                }

            case "set_separation":
                Mixer.Separator.Mode = CenterSeparator.FromFlags(
                    Flag(a, "remove_vocals") ?? RemoveVocals,
                    Flag(a, "remove_instrumental") ?? RemoveInstrumental);
                return Status();
            // 手機只有時域 mid/side 這一種;選它是合法的,其他的要講清楚
            case "set_separation_engine":
                if (Str(a, "mode", "realtime") != "realtime")
                    throw new UnsupportedCommandException("手機版只支援即時中央消除,不支援 Demucs 與自訓模型。");
                return new { mode = "realtime", reload_required = false };
            case "set_separator_quality":
                if (Str(a, "quality") != "fast")
                    throw new UnsupportedCommandException("手機版只支援「低延遲」分離演算法。");
                return SeparatorInfo();
            case "demucs_probe":
                return new { available = false, reason = "手機版不支援 Demucs" };
            case "list_custom_models":
                return new { available = false, reason = "手機版不支援自訓模型", dir = "",
                             models = Array.Empty<object>(), selected = "" };
            case "set_separator_params":
                if (a.TryGetProperty("low_cut", out _)) Mixer.Separator.LowCut = Num(a, "low_cut", 180);
                if (a.TryGetProperty("high_cut", out _)) Mixer.Separator.HighCut = Num(a, "high_cut", 9000);
                if (a.TryGetProperty("strength", out _)) Mixer.Separator.Strength = Math.Clamp(Num(a, "strength", 1), 0, 1);
                return Status();

            case "set_mic_echo":
                {
                    var e = Mixer.MicEcho;
                    if (Flag(a, "enabled") is { } on) e.Enabled = on;
                    if (a.TryGetProperty("delay_ms", out _)) e.DelayMs = Num(a, "delay_ms", e.DelayMs);
                    if (a.TryGetProperty("feedback", out _)) e.Feedback = Num(a, "feedback", e.Feedback);
                    if (a.TryGetProperty("mix", out _)) e.Mix = Num(a, "mix", e.Mix);
                    if (a.TryGetProperty("damping", out _)) e.Damping = Num(a, "damping", e.Damping);
                    if (!e.Enabled) e.Clear();
                    return Status();
                }

            case "eq_info": return EqLayout();
            case "eq_set_all":
                {
                    var gains = a.TryGetProperty("gains", out var g) && g.ValueKind == JsonValueKind.Array
                        ? g.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [];
                    Eq(a).SetGains(gains);
                    return new { target = Str(a, "target"), gains = Eq(a).Gains };
                }
            case "eq_set_bands": Eq(a).SetBands(ReadBandSpecs(a)); return EqState(Eq(a));
            case "eq_enable": Eq(a).Enabled = Flag(a, "enabled") ?? true; return new { enabled = Eq(a).Enabled };
            case "eq_set_headroom": Eq(a).AutoHeadroom = Flag(a, "enabled") ?? true; return EqState(Eq(a));
            case "eq_reset": Eq(a).Reset(); return EqState(Eq(a));
            case "eq_set_band":
                {
                    var eq = Eq(a);
                    var i = (int)Num(a, "index", -1);
                    if (i < 0 || i >= eq.Bands.Count) throw new ArgumentException("頻段索引超出範圍");
                    eq.SetBand(i, Optional(a, "freq"), Optional(a, "q"), Optional(a, "gain"));
                    return EqState(eq);
                }
            case "eq_add_band":
                {
                    var eq = Eq(a);
                    if (eq.Bands.Count >= ParametricEq.MaxBands) throw new InvalidOperationException("頻段數已達上限");
                    eq.SetBands([.. eq.Bands, new EqBand(Num(a, "freq", 1000), Num(a, "gain"),
                                                         Num(a, "q", ParametricEq.DefaultQ))]);
                    return EqState(eq);
                }
            case "eq_remove_band":
                {
                    var eq = Eq(a);
                    var i = (int)Num(a, "index", -1);
                    if (eq.Bands.Count <= 1 || i < 0 || i >= eq.Bands.Count)
                        throw new InvalidOperationException("無法刪除這個頻段");
                    eq.SetBands([.. eq.Bands.Where((_, j) => j != i)]);
                    return EqState(eq);
                }
            case "eq_response":
                {
                    var n = Math.Clamp((int)Num(a, "points", 96), 8, 1024);
                    var freqs = Enumerable.Range(0, n).Select(i => 20 * Math.Pow(1000, i / (n - 1.0))).ToArray();
                    return new { freqs = freqs.Select(f => Math.Round(f, 2)),
                                 db = Eq(a).Response(freqs).Select(v => Math.Round(v, 3)),
                                 headroom_db = Math.Round(Eq(a).HeadroomDb, 2) };
                }

            case "transport":
                {
                    var p = Mixer.Player;
                    switch (Str(a, "action", "toggle"))
                    {
                        case "play": p.Play(); break;
                        case "pause": p.Pause(); break;
                        case "stop": p.Stop(); break;
                        case "toggle": p.Toggle(); break;
                        case var x: throw new ArgumentException($"未知的傳輸動作: {x}");
                    }
                    return p.State();
                }
            case "seek": Mixer.Player.Seek(Num(a, "position")); return Mixer.Player.State();
            case "set_loop": Mixer.Player.Loop = Flag(a, "value") ?? false; return Mixer.Player.State();

            case "load": return Load(a);
            case "cancel_load": _loadCancel?.Cancel(); return new { cancelled = true };

            case "save_settings": SaveSettings(); return new { saved = true };
            case "restore_settings":
                {
                    var result = RestoreSettings();
                    await WithAudioAsync(RestartIfRunning);
                    return result;
                }

            case "virtual_device":
                throw new UnsupportedCommandException("手機系統不允許建立虛擬麥克風,無法把混音送進其他 App。");
            case "search":
            case "get_lyrics":
                throw new UnsupportedCommandException("手機版暫不支援 YouTube 搜尋與歌詞,請選擇本機音訊檔。");
            case "set_music_pitch":
                throw new UnsupportedCommandException("手機版暫不支援升降 key。");
            default:
                throw new UnsupportedCommandException($"手機版不支援的指令: {cmd}");
        }
    }

    private async Task WithAudioAsync(Action action)
    {
        await _audioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_disposed) action();
        }
        catch (Exception ex)
        {
            // set_devices 是用 Post 送的,例外沒人接;寫進日誌使用者才看得到
            _emit("log", new { message = ex.Message });
            throw;
        }
        finally { _audioGate.Release(); }
    }

    private void StartAudio()
    {
        _backend.Start(_selectedInput, _selectedOutput, _blockFrames, Mixer);
        // 混音器(EQ、延遲線、解碼)的取樣率在建立時就定死,不一致會變速變調
        if (_backend.SampleRate == Mixer.SampleRate) return;
        var actual = _backend.SampleRate;
        _backend.Stop();
        throw new InvalidOperationException(
            $"音訊裝置的取樣率變成 {actual} Hz(原本 {Mixer.SampleRate} Hz),請重新啟動 App。");
    }

    /// <summary>裝置與緩衝大小要重開串流才生效(同桌面引擎)。</summary>
    private void RestartIfRunning()
    {
        if (!_backend.IsRunning) return;
        _backend.Stop();
        StartAudio();
    }

    private object GetDevices() => new
    {
        inputs = _backend.Inputs.Select(Device),
        outputs = _backend.Outputs.Select(Device),
        has_virtual_output = false, has_virtual_input = false,
        virtual_families = Array.Empty<string>(),
        suggested_virtual = (int?)null,
    };

    private static object Device(AudioDeviceInfo d) => new
    {
        index = UiIndex(d.Index), name = d.Name, hostapi = d.HostApi, channels = d.Channels,
        samplerate = d.SampleRate, @virtual = d.IsVirtual, @default = d.IsDefault,
    };

    private object Load(JsonElement a)
    {
        if (_decoder is null) throw new UnsupportedCommandException("這個平台沒有提供音訊解碼器。");
        if (_busy) throw new InvalidOperationException("目前正在處理另一個音源,請先取消。");
        var source = Str(a, "source").Trim();
        if (source.Length == 0) throw new ArgumentException("請提供本機音訊檔路徑。");
        if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            throw new UnsupportedCommandException("手機版暫不支援 YouTube 網址,請選擇本機音訊檔。");

        var autoplay = Flag(a, "autoplay") ?? true;
        _loadCancel?.Dispose();         // 上一次載入已結束(_busy 為 false)
        _loadCancel = new CancellationTokenSource();
        var token = _loadCancel.Token;
        _busy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                // 不能用 Progress<T>:沒有 SynchronizationContext 時它把回呼丟到執行緒池,
                // busy=true 可能比 loaded 晚到,介面就一直停在忙碌中
                var progress = new InlineProgress(v =>
                    _emit("progress", new { stage = "解碼中", value = v, busy = true }));
                var media = await _decoder.DecodeAsync(source, Mixer.SampleRate, progress, token);
                // 解碼器可能來不及理會取消;取消或 Dispose 之後不能再開始播放
                token.ThrowIfCancellationRequested();
                if (media.SampleRate != Mixer.SampleRate)
                    throw new InvalidOperationException(
                        $"解碼結果的取樣率 {media.SampleRate} Hz 與引擎的 {Mixer.SampleRate} Hz 不同。");
                var waveform = Waveform(media.Stereo);
                token.ThrowIfCancellationRequested();
                Mixer.Player.Load(media);
                if (autoplay) Mixer.Player.Play();
                _busy = false;
                _emit("loaded", new
                {
                    media = new { title = media.Title, duration = media.DurationSeconds },
                    player = Mixer.Player.State(),
                    waveform,
                    engine = "realtime",
                });
            }
            catch (OperationCanceledException) { _busy = false; _emit("load_cancelled", null); }
            catch (Exception ex) { _busy = false; _emit("load_failed", new { error = ex.Message }); }
        });
        return new { started = true };
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    // ── 設定存檔 ────────────────────────────────────────────────────
    // 後面帶預設值的欄位是後來加的:舊設定檔沒有它們,讀進來是 null 就不套用
    private sealed record Saved(Dictionary<string, double>? GainsDb, Dictionary<string, bool>? Flags,
                                double[]? MusicEq, double[]? MicEq, bool MusicEqOn, bool MicEqOn,
                                bool RemoveVocals, bool RemoveInstrumental,
                                bool EchoOn, double EchoDelay, double EchoFeedback, double EchoMix,
                                double EchoDamping,
                                EqBand[]? MusicBands = null, EqBand[]? MicBands = null,
                                bool? MusicHeadroom = null, bool? MicHeadroom = null,
                                double? Strength = null, double? LowCut = null, double? HighCut = null,
                                string? MicName = null, string? HeadphoneName = null);

    private bool RemoveVocals =>
        Mixer.Separator.Mode is SeparationMode.RemoveVocals or SeparationMode.Silence;
    private bool RemoveInstrumental =>
        Mixer.Separator.Mode is SeparationMode.IsolateVocals or SeparationMode.Silence;

    private void SaveSettings()
    {
        var saved = new Saved(
            MixerParams.GainNames.ToDictionary(n => n, n => GainMath.LinToDb(Mixer.Params.Gain(n).Target)),
            new Dictionary<string, bool>(Mixer.Params.Flags),
            Mixer.MusicEq.Gains, Mixer.MicEq.Gains, Mixer.MusicEq.Enabled, Mixer.MicEq.Enabled,
            RemoveVocals, RemoveInstrumental,
            Mixer.MicEcho.Enabled, Mixer.MicEcho.DelayMs, Mixer.MicEcho.Feedback,
            Mixer.MicEcho.Mix, Mixer.MicEcho.Damping,
            [.. Mixer.MusicEq.Bands], [.. Mixer.MicEq.Bands],
            Mixer.MusicEq.AutoHeadroom, Mixer.MicEq.AutoHeadroom,
            Mixer.Separator.Strength, Mixer.Separator.LowCut, Mixer.Separator.HighCut,
            DeviceName(_backend.Inputs, _selectedInput), DeviceName(_backend.Outputs, _selectedOutput));
        // 先寫暫存檔再換名:寫到一半 App 被系統殺掉時,舊設定還在
        var temp = _settingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved));
        File.Move(temp, _settingsPath, overwrite: true);
    }

    // 裝置編號插拔後會變,所以存名稱;"" = 系統預設
    private static string? DeviceName(IReadOnlyList<AudioDeviceInfo> devices, int index) =>
        index < 0 ? "" : devices.FirstOrDefault(d => d.Index == index)?.Name;

    private static int DeviceByName(IReadOnlyList<AudioDeviceInfo> devices, string? name, int current) =>
        name is null ? current
        : name.Length == 0 ? -1
        : devices.FirstOrDefault(d => d.Name == name)?.Index ?? current;

    private object RestoreSettings()
    {
        var errors = new List<string>();
        Saved? s = null;
        if (!File.Exists(_settingsPath)) return new { restored = false, errors };
        try { s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_settingsPath)); }
        catch (Exception ex) { errors.Add($"讀不到設定檔: {ex.Message}"); }
        if (s is null) return new { restored = false, errors };

        // 逐段套用、各自容錯(同桌面引擎):一段壞掉不該讓其他設定跟著回不來
        void Section(string name, Action apply)
        {
            try { apply(); }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }

        Section("裝置", () =>
        {
            _selectedInput = DeviceByName(_backend.Inputs, s.MicName, _selectedInput);
            _selectedOutput = DeviceByName(_backend.Outputs, s.HeadphoneName, _selectedOutput);
        });
        Section("推桿與開關", () =>
        {
            foreach (var (k, v) in s.GainsDb ?? [])
                if (Mixer.Params.TryGain(k, out var g)) g.Target = GainMath.DbToLin(v);
            foreach (var (k, v) in s.Flags ?? [])
                if (k != "monitor_send" && Mixer.Params.Flags.ContainsKey(k)) Mixer.Params.Flags[k] = v;
        });
        void Eq(ParametricEq eq, EqBand[]? bands, double[]? gains, bool on, bool? headroom)
        {
            if (bands is { Length: > 0 }) eq.SetBands(bands);
            else if (gains is not null) eq.SetGains(gains);     // 舊版只存增益
            eq.Enabled = on;
            if (headroom is { } h) eq.AutoHeadroom = h;
        }
        Section("音樂 EQ", () => Eq(Mixer.MusicEq, s.MusicBands, s.MusicEq, s.MusicEqOn, s.MusicHeadroom));
        Section("麥克風 EQ", () => Eq(Mixer.MicEq, s.MicBands, s.MicEq, s.MicEqOn, s.MicHeadroom));
        Section("分離", () =>
        {
            if (s.Strength is { } strength) Mixer.Separator.Strength = Math.Clamp(strength, 0, 1);
            if (s.LowCut is { } low) Mixer.Separator.LowCut = low;
            if (s.HighCut is { } high) Mixer.Separator.HighCut = high;
            Mixer.Separator.Mode = CenterSeparator.FromFlags(s.RemoveVocals, s.RemoveInstrumental);
        });
        Section("效果", () =>
        {
            var e = Mixer.MicEcho;
            e.Enabled = s.EchoOn; e.DelayMs = s.EchoDelay; e.Feedback = s.EchoFeedback;
            e.Mix = s.EchoMix; e.Damping = s.EchoDamping;
            if (!e.Enabled) e.Clear();
        });
        return new { restored = true, errors };
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        _loadCancel?.Cancel();
        // 等進行中的開關串流做完再停;後端卡住時也不能讓關閉跟著卡死
        var locked = _audioGate.Wait(TimeSpan.FromSeconds(2));
        try { _backend.Stop(); }
        finally { if (locked) _audioGate.Release(); }
    }

    /// <summary>給前端畫音軌的包絡:每格取 RMS,以最大的一格為 255(同桌面引擎)。</summary>
    private static object Waveform(float[] stereo)
    {
        var frames = stereo.Length / 2;
        var bins = Math.Min(WaveformBins, frames);
        var rms = new double[bins];
        var peak = 1e-9;
        for (var b = 0; b < bins; b++)
        {
            int start = (int)((long)frames * b / bins), end = (int)((long)frames * (b + 1) / bins);
            double sum = 0;
            for (var i = start * 2; i < end * 2; i++) sum += (double)stereo[i] * stereo[i];
            rms[b] = Math.Sqrt(sum / ((end - start) * 2));
            peak = Math.Max(peak, rms[b]);
        }
        // int 而不是 byte:byte[] 會被序列化成 base64,前端讀的是數字陣列
        return new { bins, mix = rms.Select(v => (int)Math.Round(v / peak * 255)).ToArray() };
    }
}
