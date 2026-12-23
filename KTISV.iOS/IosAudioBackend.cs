using System;
using System.Collections.Generic;
using System.Threading;
using AVFoundation;
using Foundation;
using KTISV.Native.Audio;
using KTISV.Native.Engine;
using KTISV.Views;
using UIKit;
using L = KTISV.Services.Localization;

namespace KTISV.iOS
{
    /// <summary>
    /// iOS 的即時音訊:AVAudioEngine。麥克風用 inputNode 的 tap 收進環形緩衝,
    /// 輸出用 AVAudioSourceNode 的 render 回呼把混好的音訊交給系統。
    /// 音訊工作階段設成 PlayAndRecord + 低延遲的 IO 緩衝,並指定 Default 模式,
    /// 避免 VoiceChat 模式的系統降噪把音樂當噪音削掉。
    ///
    /// 來電等中斷、耳機拔掉時「暫停」:停引擎、不呼叫混音器(歌停在原地),介面上仍是執行中。
    /// 換裝置時整組節點重建,因為麥克風格式可能跟著變。
    /// 注意:這份只在 Windows 上做過編譯檢查,沒有在模擬器或實機驗證過。
    /// </summary>
    internal sealed class IosAudioBackend : IAudioBackend
    {
        private const int MaxFrames = 8192;

        private const string PausedNotice = "音訊已暫停(通話或其他 App 正在使用聲音)。";
        private const string UnpluggedNotice = "耳機已拔除,音訊已暫停以免喇叭回授。";
        private const string BrokenNotice = "音訊裝置中斷。請按「停止音訊」後重新啟動。";
        private const string DeniedNotice = "麥克風權限被拒絕。請到「設定」開啟 KTISV 的麥克風權限。";

        /// <summary>一組引擎節點。重建時整組換掉,舊的回呼看到 Dead 就只輸出靜音。</summary>
        private sealed class Graph
        {
            public readonly AVAudioEngine Engine = new();
            public AVAudioSourceNode? Source;
            public readonly object RenderGate = new();
            public bool Dead;       // 只在 RenderGate 裡讀寫
            public bool Tapped;

            public readonly float[] Ring = new float[48000];
            public readonly object RingGate = new();
            public int ReadPos, WritePos, TapFrames;
        }

        private readonly object _gate = new();
        private readonly List<NSObject> _observers = [];
        private Graph? _graph;
        private IAudioProcessor? _processor;
        private int _blockFrames = 256;
        private bool _running;          // 使用者要它跑(暫停中也算)
        private bool _suspended;
        private Timer? _resumeWatch;

        // 只在建立時讀一次:混音引擎用建構當下的取樣率,解碼器與輸出節點必須和它一致,
        // 否則啟用工作階段或換裝置後取樣率一變,播放速度與音高就跟著跑掉。
        public int SampleRate { get; } =
            (int)AVAudioSession.SharedInstance().SampleRate switch { 0 => 48000, var r => r };
        public bool IsRunning => _running;
        public double LatencyMs => AVAudioSession.SharedInstance().IOBufferDuration * 1000
                                   + AVAudioSession.SharedInstance().InputLatency * 1000
                                   + AVAudioSession.SharedInstance().OutputLatency * 1000;

        // 編號用 0 而不是 -1:介面把負數當成「沒選裝置」,會拒絕啟動音訊
        public IReadOnlyList<AudioDeviceInfo> Inputs =>
            [new(0, "預設麥克風", "iOS", 1, SampleRate, IsDefault: true)];

        public IReadOnlyList<AudioDeviceInfo> Outputs =>
            [new(0, "預設輸出", "iOS", 2, SampleRate, IsDefault: true)];

        public void Start(int inputIndex, int outputIndex, int blockFrames, IAudioProcessor processor)
        {
            EnsurePermission();
            lock (_gate)
            {
                StopLocked();
                _processor = processor;
                _blockFrames = blockFrames;

                var session = AVAudioSession.SharedInstance();
                session.SetCategory(AVAudioSessionCategory.PlayAndRecord,
                                    AVAudioSessionCategoryOptions.AllowBluetoothA2DP
                                    | AVAudioSessionCategoryOptions.DefaultToSpeaker, out var error);
                if (error is not null) throw new InvalidOperationException(error.LocalizedDescription);
                session.SetMode(AVAudioSessionMode.Default, out _);
                session.SetPreferredIOBufferDuration(blockFrames / (double)SampleRate, out _);
                session.SetActive(true, out error);
                if (error is not null)
                    throw new InvalidOperationException(L.F("無法啟用音訊工作階段:{0}", error.LocalizedDescription));

                try
                {
                    Build();
                }
                catch
                {
                    Deactivate();
                    throw;
                }
                _running = true;
                Observe();
                MobileNotices.Clear();
            }
        }

        public void Stop()
        {
            lock (_gate) StopLocked();
        }

        private void StopLocked()
        {
            foreach (var observer in _observers) observer.Dispose();   // Dispose 即取消訂閱
            _observers.Clear();
            _resumeWatch?.Dispose();
            _resumeWatch = null;
            var wasRunning = _running;
            _running = _suspended = false;
            TearDown();
            if (wasRunning)
            {
                Deactivate();
                MobileNotices.Clear();
            }
        }

        public void Dispose() => Stop();

        /// <summary>讓其他 App 被打斷的音樂可以接回去。</summary>
        private static void Deactivate()
            => AVAudioSession.SharedInstance().SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);

        // ── 麥克風權限 ──────────────────────────────────────────────────

        /// <summary>
        /// 被拒絕時 iOS 不會報錯,只會一直給靜音,所以開串流前要自己查。
        /// 還沒問過就在這裡問並等回答(只在非主執行緒上等,主執行緒等會跟系統對話框互卡)。
        /// </summary>
        private static void EnsurePermission()
        {
            var session = AVAudioSession.SharedInstance();
#pragma warning disable CA1422 // 部署目標是 iOS 15,iOS 17 的 AVAudioApplication 在舊機上沒有
            if (session.RecordPermission == AVAudioSessionRecordPermission.Undetermined)
            {
                var answered = new ManualResetEventSlim();
                session.RequestRecordPermission(_ => answered.Set());
                if (!NSThread.IsMain) answered.Wait(TimeSpan.FromSeconds(60));
            }
            if (session.RecordPermission == AVAudioSessionRecordPermission.Granted)
            {
                MobileNotices.Clear(DeniedNotice);
                return;
            }
#pragma warning restore CA1422
            MobileNotices.Show(new MobileNotice(DeniedNotice, "開啟系統設定", OpenSettings));
            throw new InvalidOperationException(L.T(DeniedNotice));
        }

        private static void OpenSettings()
            => UIApplication.SharedApplication.OpenUrl(new NSUrl(UIApplication.OpenSettingsUrlString),
                                                       new UIApplicationOpenUrlOptions(), null);

        // ── 節點 ────────────────────────────────────────────────────────

        /// <summary>呼叫前工作階段要已啟用。失敗時不留下任何節點。</summary>
        private void Build()
        {
            var graph = new Graph();
            _graph = graph;
            try
            {
                var input = graph.Engine.InputNode;
                var inputFormat = input.GetBusOutputFormat(0);
                // 沒有麥克風時格式是 0 Hz,硬裝 tap 會直接讓 App 閃退
                if (inputFormat.SampleRate <= 0 || inputFormat.ChannelCount == 0)
                    throw new InvalidOperationException(L.T("無法開啟麥克風。可能有其他 App 正在使用它。"));

                InstallTap(graph, input, inputFormat);
                graph.Source = CreateSource(graph, _processor!);
                graph.Engine.AttachNode(graph.Source);
                graph.Engine.Connect(graph.Source, graph.Engine.MainMixerNode, null);
                graph.Engine.Prepare();
                if (!graph.Engine.StartAndReturnError(out var error))
                    throw new InvalidOperationException(L.F("無法啟動音訊引擎:{0}", error?.LocalizedDescription));
            }
            catch
            {
                TearDown();
                throw;
            }
        }

        private void InstallTap(Graph g, AVAudioInputNode input, AVAudioFormat format)
        {
            // 硬體取樣率和引擎不同(藍牙、換裝置後)就要重取樣,不然歌聲會變調、延遲越積越多
            var resampler = (int)format.SampleRate == SampleRate ? null : new MicResampler(format.SampleRate, SampleRate);
            var converted = Array.Empty<float>();

            input.InstallTapOnBus(0, (uint)_blockFrames, format, (buffer, _) =>
            {
                unsafe
                {
                    // 只取第一個聲道
                    var ch0 = ((float**)buffer.FloatChannelData)[0];
                    ReadOnlySpan<float> mic = new(ch0, (int)buffer.FrameLength);
                    if (resampler is not null)
                    {
                        // tap 不在即時執行緒上,偶爾配置一次無妨
                        var need = resampler.MaxOutput(mic.Length);
                        if (converted.Length < need) converted = new float[need];
                        mic = converted.AsSpan(0, resampler.Process(mic, converted));
                    }
                    lock (g.RingGate)
                    {
                        g.TapFrames = mic.Length;
                        foreach (var sample in mic)
                        {
                            g.Ring[g.WritePos] = sample;
                            g.WritePos = (g.WritePos + 1) % g.Ring.Length;
                        }
                    }
                }
            });
            g.Tapped = true;
        }

        private AVAudioSourceNode CreateSource(Graph g, IAudioProcessor processor)
        {
            var micScratch = new float[MaxFrames];
            var outScratch = new float[MaxFrames * 2];
            return new AVAudioSourceNode(new AVAudioFormat((double)SampleRate, 2u),
                (ref bool silence, ref AudioToolbox.AudioTimeStamp ts, uint frames, AudioToolbox.AudioBuffers buffers) =>
                {
                    unsafe
                    {
                        var left = (float*)buffers[0].Data;
                        var right = buffers.Count > 1 ? (float*)buffers[1].Data : null;
                        var total = (int)frames;

                        lock (g.RenderGate)
                        {
                            // 系統一次要的量超過暫存區就分批,整段都要填到
                            for (var done = 0; done < total;)
                            {
                                var n = Math.Min(total - done, MaxFrames);
                                if (g.Dead) outScratch.AsSpan(0, n * 2).Clear();
                                else
                                {
                                    ReadMic(g, micScratch.AsSpan(0, n));
                                    processor.Process(micScratch.AsSpan(0, n), outScratch.AsSpan(0, n * 2));
                                }
                                for (var i = 0; i < n; i++)
                                {
                                    left[done + i] = outScratch[2 * i];
                                    if (right is not null) right[done + i] = outScratch[2 * i + 1];
                                }
                                done += n;
                            }
                        }
                    }
                    return 0;
                });
        }

        private static void ReadMic(Graph g, Span<float> destination)
        {
            lock (g.RingGate)
            {
                // 積壓超過「一個 tap 區塊 + 這次要的量」就丟掉舊的,不然延遲只增不減
                var backlog = (g.WritePos - g.ReadPos + g.Ring.Length) % g.Ring.Length;
                var keep = g.TapFrames + destination.Length;
                if (backlog > keep) g.ReadPos = (g.ReadPos + backlog - keep) % g.Ring.Length;

                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = g.ReadPos == g.WritePos ? 0f : g.Ring[g.ReadPos];
                    if (g.ReadPos != g.WritePos) g.ReadPos = (g.ReadPos + 1) % g.Ring.Length;
                }
            }
        }

        private void TearDown()
        {
            var graph = _graph;
            if (graph is null) return;
            _graph = null;
            // 拿到鎖 = 正在跑的 render 回呼結束了;之後的回呼只會看到 Dead,不會再碰混音器
            lock (graph.RenderGate) graph.Dead = true;
            if (graph.Tapped) graph.Engine.InputNode.RemoveTapOnBus(0);
            graph.Engine.Stop();
            graph.Engine.Dispose();
            graph.Source?.Dispose();
        }

        // ── 中斷與裝置切換 ──────────────────────────────────────────────

        private void Observe()
        {
            _observers.Add(AVAudioSession.Notifications.ObserveInterruption((_, e) =>
            {
                if (e.InterruptionType == AVAudioSessionInterruptionType.Began)
                    Pause(PausedNotice);
                else if (e.Option == AVAudioSessionInterruptionOptions.ShouldResume)
                    Resume();
            }));

            _observers.Add(AVAudioSession.Notifications.ObserveRouteChange((_, e) =>
            {
                switch (e.Reason)
                {
                    case AVAudioSessionRouteChangeReason.OldDeviceUnavailable:
                        (_processor as NativeMixer)?.Player.Pause();
                        Pause(UnpluggedNotice);
                        break;
                    case AVAudioSessionRouteChangeReason.NewDeviceAvailable:
                        Rebuild();
                        break;
                }
            }));

            // 硬體格式改變時引擎會自己停下來;媒體服務重啟後舊物件全部失效
            _observers.Add(AVAudioEngine.Notifications.ObserveConfigurationChange((_, _) =>
            {
                bool stopped;
                lock (_gate) stopped = _graph is { Engine.Running: false };
                if (stopped) Rebuild();
            }));
            _observers.Add(AVAudioSession.Notifications.ObserveMediaServicesWereReset((_, _) => Rebuild()));

            // 系統沒發「中斷結束」的情況(對方 App 一直沒放手)靠回到前景恢復;
            // 耳機拔掉的那種不自動恢復,否則喇叭一回到畫面就開始嘯叫
            _observers.Add(UIApplication.Notifications.ObserveDidBecomeActive((_, _) =>
            {
                if (MobileNotices.Current?.Message == PausedNotice) Resume();
            }));
        }

        private void Pause(string notice)
        {
            lock (_gate)
            {
                if (!_running) return;
                _suspended = true;
                TearDown();
                MobileNotices.Show(new MobileNotice(notice, "繼續", () => Resume()));
                // 暫停後使用者按了播放 = 要拿回聲音。只看「沒在播 → 播」的變化:
                // 來電中斷時播放器本來就還是播放狀態,看到就搶的話會一直打斷對方
                var wasPlaying = (_processor as NativeMixer)?.Player.Playing == true;
                _resumeWatch?.Dispose();
                _resumeWatch = new Timer(_ =>
                {
                    var playing = (_processor as NativeMixer)?.Player.Playing == true;
                    if (playing && !wasPlaying) Resume(byPlayButton: true);
                    wasPlaying = playing;
                }, null, 200, 200);
            }
        }

        private void Resume(bool byPlayButton = false)
        {
            lock (_gate)
            {
                if (!_running || !_suspended) return;
                AVAudioSession.SharedInstance().SetActive(true, out var error);
                if (error is null)
                {
                    try
                    {
                        Build();
                        _suspended = false;
                        _resumeWatch?.Dispose();
                        _resumeWatch = null;
                        MobileNotices.Clear();
                        return;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"KTISV: 音訊恢復失敗: {ex.Message}");
                    }
                }
                // 還在通話中:按播放進來的要把播放收回去,按鈕狀態才不會假裝在播
                if (byPlayButton) (_processor as NativeMixer)?.Player.Pause();
            }
        }

        private void Rebuild()
        {
            lock (_gate)
            {
                if (!_running || _suspended) return;
                TearDown();
                try
                {
                    AVAudioSession.SharedInstance().SetActive(true, out _);
                    Build();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"KTISV: 音訊重建失敗: {ex.Message}");
                    MobileNotices.Show(new MobileNotice(BrokenNotice));
                }
            }
        }
    }
}
