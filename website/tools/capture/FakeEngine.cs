using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KTISV.Native.Dsp;
using KTISV.Services;

namespace KTISV.Capture
{
    /// <summary>
    /// 假的音訊引擎。指令、事件與欄位名稱對齊 engine/ktisv_engine/session.py,
    /// 但不開音訊裝置、不連網路;時間由錄影器每一格推進(<see cref="Tick"/>)。
    /// EQ 曲線用 KTISV.Native 的 ParametricEq 真的算出來;延遲數字取自 README 的實測值。
    /// </summary>
    public sealed class FakeEngine(DemoData demo) : IEngineHost, IEngineChannel
    {
        // ── IEngineHost / IEngineChannel ────────────────────────────────
        public event Action<string>? DiagnosticReceived { add { } remove { } }
        public event Action<string, JsonElement>? EventReceived;
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public event Action<Exception>? DispatchError { add { } remove { } }
        public string EngineVersion => "2.2.1";
        public string Description => @"engine-bin\ktisv-engine.exe";
        public bool IsConnected => true;
        public Task<IEngineChannel> StartAsync(CancellationToken cancellation = default) =>
            Task.FromResult<IEngineChannel>(this);
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        // ── 狀態(腳本可以在啟動前直接改)───────────────────────────────
        public bool HasVirtualMic = true;
        public int? HeadphoneDevice, VirtualDevice, MicDevice;
        /// <summary>上次「儲存設定」存下的裝置;null = 全新安裝,由介面自己挑預設。</summary>
        public (int? Headphone, int? Virtual, int? Mic)? Saved = (DemoData.Headphones, DemoData.VirtualMic, DemoData.Microphone);
        public bool Running, Playing, Loop, RemoveVocals, RemoveInstrumental, Exclusive, MonitorSelf;
        public double Position, Duration;
        public int BlockSize = 128;
        public double Pitch, SyncMs;
        public double EchoDelay = 180, EchoFeedback = .35, EchoMix = .25, EchoDamping = .35;
        public bool EchoOn;
        public Song? Loaded;

        private double _strength = 1, _lowCut = 180, _highCut = 9000, _sharpness = 2;
        private string _quality = "quality", _separation = "realtime";
        private int _xruns;
        private readonly Dictionary<string, double> _gainsDb = new()
        {
            ["music_fader"] = 0, ["mic_fader"] = 0, ["send_music_hp"] = 0, ["send_music_vc"] = -2,
            ["send_mic_vc"] = 0, ["send_mic_monitor"] = -6, ["master_hp"] = -2, ["master_vc"] = -2,
        };
        public readonly ParametricEq MusicEq = new(48000), MicEq = new(48000) { AutoHeadroom = false };

        private double _time;
        private readonly List<(double At, Action Run)> _schedule = [];
        private void After(double seconds, Action run) => _schedule.Add((_time + seconds, run));

        private void Emit(string name, object data) =>
            EventReceived?.Invoke(name, JsonSerializer.SerializeToElement(data));

        // ── 每一格 ──────────────────────────────────────────────────────
        private int _frame;

        public void Tick(double dt)
        {
            _time += dt;
            foreach (var item in _schedule.Where(s => s.At <= _time).OrderBy(s => s.At).ToList())
            {
                _schedule.Remove(item);
                item.Run();
            }
            if (Running && Playing && Loaded is not null) Position = Math.Min(Duration, Position + dt);
            if (Running && Exclusive && BlockSize <= 64 && _frame % 9 == 0) _xruns += 1 + _frame % 2;
            if (Running) Emit("meters", Meters(dt));
            Emit("player", Player());
            if (_frame++ % 30 == 0) Emit("status", Status());
        }

        private readonly Dictionary<string, (double Rms, double Hold)> _meter = [];

        private object Meters(double dt)
        {
            double Wobble(double f, double p) => Math.Sin(_time * f * 2 * Math.PI + p);
            var active = Playing && Loaded is not null;
            var beat = Position * 1.8 % 1;
            var music = active
                ? -21 + 5.5 * Math.Exp(-beat * 5) + 1.6 * Wobble(.37, 0) + 1.2 * Wobble(2.3, 1) - (RemoveVocals ? 2.5 : 0)
                : -72;
            var line = (Position - DemoData.FirstLine) % DemoData.LineSeconds / DemoData.LineSeconds;
            var singing = active && Position > DemoData.FirstLine && line < .8;
            var mic = singing ? -23 + 4 * Math.Abs(Wobble(1.7, .4)) + 2 * Wobble(4.1, 2) : -57 + 1.5 * Wobble(.9, 0);

            var musicOut = music + _gainsDb["music_fader"];
            var micOut = mic + _gainsDb["mic_fader"] + (EchoOn ? EchoMix * 4 : 0);
            var hp = Sum(musicOut + _gainsDb["send_music_hp"], MonitorSelf ? micOut + _gainsDb["send_mic_monitor"] : -90)
                     + _gainsDb["master_hp"];
            var vc = VirtualDevice is null ? -72
                : Sum(musicOut + _gainsDb["send_music_vc"], micOut + _gainsDb["send_mic_vc"]) + _gainsDb["master_vc"];

            object Point(string key, double target)
            {
                var (rms, hold) = _meter.GetValueOrDefault(key, (-72, -72));
                rms += (target - rms) * (target > rms ? .55 : .22);
                var peak = rms + 6;
                hold = Math.Max(peak, hold - 9 * dt);
                _meter[key] = (rms, hold);
                return new { rms, peak, hold, clip = false };
            }

            return new
            {
                music_in = Point("music_in", music), music_out = Point("music_out", musicOut),
                mic_in = Point("mic_in", mic), mic_out = Point("mic_out", micOut),
                hp_out = Point("hp_out", hp), vc_out = Point("vc_out", vc),
            };
        }

        private static double Sum(double a, double b) =>
            Math.Max(-72, 10 * Math.Log10(Math.Pow(10, a / 10) + Math.Pow(10, b / 10)));

        private object Player() => new { playing = Playing && Running, position = Position, duration = Duration, loop = Loop };

        /// <summary>獨佔 128 = 13.2、獨佔 32 = 8.8、獨佔 480 = 31、共享 128 = 51.5 是文件裡的實測值,其餘內插。</summary>
        private double MonitorMs => (Exclusive, BlockSize) switch
        {
            (true, 32) => 8.8, (true, 64) => 10.3, (true, 128) => 13.2, (true, 240) => 19.4, (true, _) => 31,
            (false, 32) => 48.8, (false, 64) => 49.7, (false, 128) => 51.5, (false, 240) => 55.9, (false, _) => 64.5,
        };

        private object EqState(ParametricEq eq) => new { gains = eq.Gains, enabled = eq.Enabled, auto_headroom = eq.AutoHeadroom };

        private object Status()
        {
            var measured = HeadphoneDevice is not null && MicDevice is not null && Running;
            return new Dictionary<string, object?>
            {
                ["running"] = Running, ["ffmpeg"] = true, ["blocksize"] = BlockSize,
                ["player"] = Player(), ["xruns"] = _xruns,
                ["cpu"] = !Running ? 0 : (BlockSize <= 64 ? .21 : .09) + .012 * Math.Sin(_time) + (Pitch != 0 ? .07 : 0),
                ["latency"] = new { monitor_ms = measured ? MonitorMs : (double?)null },
                ["headphone_device"] = HeadphoneDevice, ["virtual_device"] = VirtualDevice, ["mic_device"] = MicDevice,
                ["exclusive_mode"] = Exclusive,
                ["exclusive_active"] = Exclusive && Running ? new[] { "麥克風", "耳機" } : [],
                ["exclusive_notes"] = Array.Empty<string>(), ["format_notes"] = Array.Empty<string>(),
                ["slow_roles"] = Array.Empty<string>(),
                ["vc_sync_ms"] = SyncMs, ["vc_sync_suggested_ms"] = measured ? MonitorMs : null,
                ["music_pitch"] = new { semitones = Pitch, latency_ms = Pitch == 0 ? 0 : 41.0 },
                ["mic_echo"] = new { enabled = EchoOn, delay_ms = EchoDelay, feedback = EchoFeedback, mix = EchoMix, damping = EchoDamping },
                ["mic_denoise"] = new { enabled = false, gate_enabled = true, hum_hz = 0, margin_db = 12, reduction_db = 18, floor_db = -62.0, threshold_db = -50.0 },
                ["params"] = Params(),
                ["music_eq"] = EqState(MusicEq), ["mic_eq"] = EqState(MicEq),
                ["separator"] = new { quality = _quality, strength = _strength, low_cut = _lowCut, high_cut = _highCut,
                                      latency_ms = _quality == "quality" ? 16.0 : 0.0 },
                ["separator_sharpness"] = _sharpness, ["separation_engine"] = _separation,
                ["demucs_shifts"] = 0, ["demucs_overlap"] = .25, ["custom_suppression"] = 0, ["custom_refine"] = "auto",
                ["remove_vocals"] = RemoveVocals, ["remove_instrumental"] = RemoveInstrumental,
            };
        }

        private Dictionary<string, object> Params()
        {
            var result = _gainsDb.ToDictionary(g => g.Key, g => (object)Math.Pow(10, g.Value / 20));
            result["monitor_self"] = MonitorSelf;
            result["monitor_send"] = false;
            result["mic_muted"] = false;
            result["music_muted"] = false;
            return result;
        }

        // ── 載入 ────────────────────────────────────────────────────────
        /// <summary>下載與解碼的進度縮成約三秒,階段名稱與比例照 session.py。</summary>
        private void StartLoad(string source)
        {
            var song = demo.Songs.FirstOrDefault(s => s.Url == source) ?? demo.Pasted;
            void Stage(double at, string stage, double value) =>
                After(at, () => Emit("progress", new { stage, value, busy = true }));

            Stage(0, "解析網址", .02);
            for (var i = 0; i <= 24; i++) Stage(.45 + i * .06, "下載中", .02 + .38 * i / 24);
            Stage(2.0, "解碼音訊", .45);
            Stage(2.5, "準備即時分離", .9);
            After(2.9, () => FinishLoad(song, 0));
            After(2.95, () => Emit("lyrics_status", new { state = "searching", title = song.Title }));
            After(3.7, EmitLyrics);
        }

        public void FinishLoad(Song song, double position)
        {
            Loaded = song;
            Duration = song.Seconds;
            Position = position;
            Playing = Running;
            Emit("loaded", new { media = new { title = song.Title, duration = song.Seconds }, player = Player(), waveform = new { mix = Peaks(song) } });
            Emit("progress", new { stage = "就緒", value = 1.0, busy = false });
        }

        public void EmitLyrics() => Emit("lyrics", new
        {
            source = "youtube-manual", language = demo.LyricLanguage, synced = true,
            lines = demo.Lyrics, available = demo.LyricLanguages,
        });

        public void EmitSearch(string query) => Emit("search_results", new
        {
            query,
            results = demo.Songs.Select(s => new { url = s.Url, title = s.Title, duration = s.Seconds,
                duration_text = s.DurationText, uploader = s.Uploader, video_id = "", views = s.Views }),
        });

        private static int[] Peaks(Song song)
        {
            var random = new Random(song.Title.Length * 7 + (int)song.Seconds);
            var peaks = new int[1200];
            double[] sections = [.28, .5, .55, .85, .5, .58, .9, .38, .92, .95, .4];
            for (var i = 0; i < peaks.Length; i++)
            {
                var at = i / (double)peaks.Length * sections.Length;
                var level = sections[Math.Min((int)at, sections.Length - 1)];
                var edge = Math.Min(1, .35 + Math.Min(i, peaks.Length - i) / 40.0);
                var pulse = .8 + .2 * Math.Abs(Math.Sin(i * .41));
                peaks[i] = (int)(255 * Math.Min(1, level * edge * pulse * (.72 + .28 * random.NextDouble())));
            }
            return peaks;
        }

        private void StartTuning()
        {
            var allow = Exclusive;
            var mode = allow ? "獨佔" : "共享";
            After(0, () => { BlockSize = 64; Emit("tune_progress", new { stage = $"測試 {mode} / 64 取樣", value = 0.0 }); });
            After(2.4, () => { BlockSize = 128; Emit("tune_progress", new { stage = $"測試 {mode} / 128 取樣", value = allow ? .125 : .25 }); });
            After(4.8, () =>
            {
                Emit("tune_progress", new { stage = "完成", value = 1.0 });
                Emit("tune_done", new { best = new { exclusive = Exclusive, blocksize = 128, monitor_ms = MonitorMs, xruns = 0, ok = true },
                                        target_ms = 30.0, met_target = MonitorMs <= 30, applied = true });
            });
        }

        // ── 指令 ────────────────────────────────────────────────────────
        public void Post(string command, object? args = null) => Handle(command, args);

        public Task<JsonElement> CallAsync(string command, object? args = null, CancellationToken cancellation = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(Handle(command, args)));

        private object? Handle(string command, object? args)
        {
            var a = JsonSerializer.SerializeToElement(args ?? new { });
            double Num(string name, double fallback) =>
                a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
            bool Flag(string name, bool fallback) =>
                a.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
            string Text(string name) => a.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
            int? Index(string name) => Num(name, -1) is >= 0 and var v ? (int)v : null;
            ParametricEq Eq() => Text("target") == "mic" ? MicEq : MusicEq;
            object Bands(ParametricEq eq) => new { bands = eq.Bands.Select(b => new { freq = b.Freq, gain = b.Gain, q = b.Q }) };

            switch (command)
            {
                case "get_devices": return demo.Devices(HasVirtualMic);
                case "get_status": return Status();
                case "restore_settings":
                    if (Saved is { } saved) (HeadphoneDevice, VirtualDevice, MicDevice) = saved;
                    return new { restored = Saved is not null, errors = Array.Empty<string>() };
                case "set_devices":
                    (HeadphoneDevice, VirtualDevice, MicDevice) = (Index("headphone"), Index("virtual"), Index("mic"));
                    return Status();
                case "set_audio_options":
                    Exclusive = Flag("exclusive_mode", Exclusive);
                    BlockSize = (int)Num("blocksize", BlockSize);
                    After(.25, () => Emit("status", Status()));
                    return Status();
                case "engine_start": Running = true; After(.3, () => Emit("status", Status())); return Status();
                case "engine_stop": Running = false; return Status();
                case "library":
                    return new
                    {
                        results = new[] { demo.Songs[0], demo.Songs[3], demo.Songs[4] }.Select(s => new { url = s.Url, title = s.Title,
                            duration = s.Seconds, duration_text = s.DurationText, uploader = s.Uploader, thumbnail = "" }),
                    };
                case "prefetch": return null;
                case "search":
                    var query = Text("query");
                    After(1.1, () => EmitSearch(query));
                    return new { started = true };
                case "load": StartLoad(Text("source")); return new { started = true };
                case "transport": Playing = Text("action") == "toggle" && !Playing; return Player();
                case "seek": Position = Num("position", Position); return Player();
                case "set_loop": Loop = Flag("value", Loop); return null;
                case "set_separation":
                    (RemoveVocals, RemoveInstrumental) = (Flag("remove_vocals", false), Flag("remove_instrumental", false));
                    return null;
                case "set_separation_engine": _separation = Text("mode"); return null;
                case "set_separator_quality": _quality = Text("quality"); return null;
                case "set_separator_params":
                    (_strength, _lowCut, _highCut, _sharpness) = (Num("strength", _strength), Num("low_cut", _lowCut),
                        Num("high_cut", _highCut), Num("sharpness", _sharpness));
                    return null;
                case "set_music_pitch": Pitch = Num("semitones", 0); After(.15, () => Emit("status", Status())); return null;
                case "set_vc_sync": SyncMs = Num("ms", 0); return null;
                case "set_mic_echo":
                    EchoOn = Flag("enabled", EchoOn);
                    (EchoDelay, EchoFeedback, EchoMix, EchoDamping) = (Num("delay_ms", EchoDelay), Num("feedback", EchoFeedback),
                        Num("mix", EchoMix), Num("damping", EchoDamping));
                    return null;
                case "set_gains":
                    foreach (var gain in a.GetProperty("db").EnumerateObject()) _gainsDb[gain.Name] = gain.Value.GetDouble();
                    return null;
                case "set_flag": if (Text("name") == "monitor_self") MonitorSelf = Flag("value", MonitorSelf); return null;
                case "eq_info": return new { music = Bands(MusicEq), mic = Bands(MicEq) };
                case "eq_set_all": Eq().SetGains([.. a.GetProperty("gains").EnumerateArray().Select(v => v.GetDouble())]); return null;
                case "eq_enable": Eq().Enabled = Flag("enabled", true); return null;
                case "eq_set_headroom": Eq().AutoHeadroom = Flag("enabled", true); return null;
                case "eq_set_band": Eq().SetBand((int)Num("index", -1), Num("freq", 1000), Num("q", 1.41)); return null;
                case "eq_add_band":
                    Eq().SetBands([.. Eq().Bands, new EqBand(Num("freq", 2000), 0, ParametricEq.DefaultQ)]);
                    return Bands(Eq());
                case "eq_response":
                    var points = (int)Num("points", 160);
                    var freqs = Enumerable.Range(0, points).Select(i => 20 * Math.Pow(1000, i / (points - 1.0))).ToArray();
                    return new { db = Eq().Response(freqs), headroom_db = Eq().HeadroomDb };
                case "tune_latency": StartTuning(); return new { started = true };
                case "save_settings": return new { saved = true };
                case "list_custom_models":
                    return new { available = true, dir = "models", selected = "ktisv-roformer.onnx", suppression = 0.0, refine = "auto",
                                 models = new[] { new { name = "ktisv-roformer", path = "ktisv-roformer.onnx", bytes = 172.5 * 1048576 } } };
                case "melband_status":
                    return new { available = false, reason = "", checkpoint = "", models_dir = "models", backend = "", device = "" };
                // 其餘的設定指令(下載選項、電平表開關…)對畫面沒有影響
                case var other when other.StartsWith("set_", StringComparison.Ordinal): return null;
                default:
                    Console.Error.WriteLine($"MISSING {command}");
                    throw new NotSupportedException($"示範引擎沒有這個指令: {command}");
            }
        }
    }
}
