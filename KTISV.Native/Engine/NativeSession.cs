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
    public const string Version = "mobile-0.1.0";

    private readonly IAudioBackend _backend;
    private readonly IMediaDecoder? _decoder;
    private readonly Action<string, object?> _emit;
    private readonly string _settingsPath;
    private readonly Timer _timer;
    private CancellationTokenSource? _loadCancel;
    private int _selectedInput = -1, _selectedOutput = -1, _blockFrames = 256;
    private bool _busy;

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
            if (Mixer.Player.Playing) _emit("player", Mixer.Player.State());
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
    };

    private static double Num(JsonElement a, string name, double fallback = 0) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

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
                _selectedInput = (int)Num(a, "mic", Num(a, "input", _selectedInput));
                _selectedOutput = (int)Num(a, "headphone", Num(a, "output", _selectedOutput));
                RestartIfRunning();
                return Status();
            case "set_audio_options":
                // 欄位名稱要和桌面引擎一樣(blocksize),打錯字的話緩衝大小選了等於沒選
                _blockFrames = Math.Clamp((int)Num(a, "blocksize", _blockFrames), 64, 4096);
                RestartIfRunning();
                return Status();
            case "engine_start":
                if (!_backend.IsRunning)
                    _backend.Start(_selectedInput, _selectedOutput, _blockFrames, Mixer);
                return Status();
            case "engine_stop":
            case "engine_restart":
                _backend.Stop();
                if (cmd == "engine_restart") _backend.Start(_selectedInput, _selectedOutput, _blockFrames, Mixer);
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
                    one.Target = GainMath.DbToLin(Num(a, "db"));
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
                    Flag(a, "remove_vocals") ?? false, Flag(a, "remove_instrumental") ?? false);
                return Status();
            case "set_separator_params":
                if (a.TryGetProperty("low_cut", out _)) Mixer.Separator.LowCut = Num(a, "low_cut", 180);
                if (a.TryGetProperty("high_cut", out _)) Mixer.Separator.HighCut = Num(a, "high_cut", 9000);
                if (a.TryGetProperty("strength", out _)) Mixer.Separator.Strength = Num(a, "strength", 1);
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
                    var bands = eq.Bands.ToArray();
                    var i = (int)Num(a, "index", -1);
                    if (i < 0 || i >= bands.Length) throw new ArgumentException("頻段索引超出範圍");
                    bands[i] = bands[i] with
                    {
                        Freq = Num(a, "freq", bands[i].Freq), Q = Num(a, "q", bands[i].Q),
                    };
                    eq.SetBands(bands);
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
                    if (eq.Bands.Count <= 2 || i < 0 || i >= eq.Bands.Count)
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
            case "restore_settings": return RestoreSettings();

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

    /// <summary>裝置與緩衝大小要重開串流才生效(同桌面引擎)。</summary>
    private void RestartIfRunning()
    {
        if (!_backend.IsRunning) return;
        _backend.Stop();
        _backend.Start(_selectedInput, _selectedOutput, _blockFrames, Mixer);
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
        index = d.Index, name = d.Name, hostapi = d.HostApi, channels = d.Channels,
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
                var media = await _decoder.DecodeAsync(source, _backend.SampleRate, progress, token);
                Mixer.Player.Load(media);
                if (autoplay) Mixer.Player.Play();
                _busy = false;
                _emit("loaded", new
                {
                    media = new { title = media.Title, duration = media.DurationSeconds },
                    player = Mixer.Player.State(),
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
    private sealed record Saved(Dictionary<string, double> GainsDb, Dictionary<string, bool> Flags,
                                double[] MusicEq, double[] MicEq, bool MusicEqOn, bool MicEqOn,
                                bool RemoveVocals, bool RemoveInstrumental,
                                bool EchoOn, double EchoDelay, double EchoFeedback, double EchoMix,
                                double EchoDamping);

    private void SaveSettings()
    {
        var saved = new Saved(
            MixerParams.GainNames.ToDictionary(n => n, n => GainMath.LinToDb(Mixer.Params.Gain(n).Target)),
            new Dictionary<string, bool>(Mixer.Params.Flags),
            Mixer.MusicEq.Gains, Mixer.MicEq.Gains, Mixer.MusicEq.Enabled, Mixer.MicEq.Enabled,
            Mixer.Separator.Mode is SeparationMode.RemoveVocals or SeparationMode.Silence,
            Mixer.Separator.Mode is SeparationMode.IsolateVocals or SeparationMode.Silence,
            Mixer.MicEcho.Enabled, Mixer.MicEcho.DelayMs, Mixer.MicEcho.Feedback,
            Mixer.MicEcho.Mix, Mixer.MicEcho.Damping);
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(saved));
    }

    private object RestoreSettings()
    {
        if (!File.Exists(_settingsPath)) return new { restored = false };
        var errors = new List<string>();
        try
        {
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_settingsPath));
            if (s is null) return new { restored = false };
            foreach (var (k, v) in s.GainsDb)
                if (Mixer.Params.TryGain(k, out var g)) { g.Target = GainMath.DbToLin(v); }
            foreach (var (k, v) in s.Flags)
                if (Mixer.Params.Flags.ContainsKey(k)) Mixer.Params.Flags[k] = v;
            Mixer.MusicEq.SetGains(s.MusicEq); Mixer.MicEq.SetGains(s.MicEq);
            Mixer.MusicEq.Enabled = s.MusicEqOn; Mixer.MicEq.Enabled = s.MicEqOn;
            Mixer.Separator.Mode = CenterSeparator.FromFlags(s.RemoveVocals, s.RemoveInstrumental);
            var e = Mixer.MicEcho;
            e.Enabled = s.EchoOn; e.DelayMs = s.EchoDelay; e.Feedback = s.EchoFeedback;
            e.Mix = s.EchoMix; e.Damping = s.EchoDamping;
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        return new { restored = errors.Count == 0, errors };
    }

    public void Dispose()
    {
        _timer.Dispose();
        _loadCancel?.Cancel();
        _backend.Stop();
    }
}
