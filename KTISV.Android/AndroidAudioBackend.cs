using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using KTISV.Native.Audio;
using KTISV.Native.Engine;
using KTISV.Views;
using L = KTISV.Services.Localization;
using AudioDeviceInfo = KTISV.Native.Audio.AudioDeviceInfo;
using PlatformDevice = Android.Media.AudioDeviceInfo;

namespace KTISV.Android
{
    /// <summary>
    /// Android 的即時音訊:AudioRecord(單聲道麥克風)+ AudioTrack(立體聲、低延遲模式),
    /// 在同一條高優先權執行緒裡「讀一塊麥克風 → 混音 → 寫一塊輸出」。
    /// 全雙工的延遲取決於裝置;有 FEATURE_AUDIO_PRO / 低延遲的機型約 20–40 ms,
    /// 一般機型可能到 80 ms 以上。要更低得改用 Oboe(原生),這是之後的事。
    ///
    /// 串流期間掛一個前景服務(<see cref="AudioForegroundService"/>),切到背景麥克風才不會被靜音;
    /// 來電、其他 App 搶走音訊焦點、耳機拔掉時「暫停」:放開麥克風、不呼叫混音器(歌停在原地),
    /// 介面上仍是執行中,恢復後從同一個位置接著唱。
    /// </summary>
    internal sealed class AndroidAudioBackend : IAudioBackend
    {
        private enum Suspend
        {
            None,
            Transient,      // 來電、導航語音:系統會通知何時還回來
            UntilUser,      // 別的播放器接手、耳機拔掉:等使用者回來按
        }

        /// <summary>一次啟動到停止。每次各有自己的旗標,舊執行緒不會因為新的一次啟動而復活。</summary>
        private sealed class Session
        {
            public volatile bool Running = true;
            public readonly object Gate = new();    // 保護 Record / Track 的換手與釋放
            public AudioRecord? Record;
            public AudioTrack? Track;
            public Thread? Thread;
        }

        private const string PausedNotice = "音訊已暫停(通話或其他 App 正在使用聲音)。";
        private const string UnpluggedNotice = "耳機已拔除,音訊已暫停以免喇叭回授。";
        private const string BrokenNotice = "音訊裝置中斷。請按「停止音訊」後重新啟動。";
        private const string PermissionNotice = "沒有麥克風權限,無法唱歌。請允許 KTISV 使用麥克風。";

        /// <summary>給 Activity 與前景服務用:它們由系統建立,拿不到建構子參數。</summary>
        public static AndroidAudioBackend? Active { get; private set; }

        private readonly Context _context = global::Android.App.Application.Context;
        private readonly AudioManager? _audio;
        private readonly object _gate = new();
        private readonly FocusListener _focusListener;
        private readonly NoisyReceiver _noisyReceiver;
        private AudioFocusRequestClass? _focusRequest;
        private bool _noisyRegistered;

        private Session? _session;
        private Thread? _stale;             // Stop() 等逾時、還沒結束的舊執行緒
        private IAudioProcessor? _processor;
        private volatile Suspend _suspend;
        private volatile float _duck = 1f;
        private double _latencyMs;

        public AndroidAudioBackend()
        {
            _audio = (AudioManager?)_context.GetSystemService(Context.AudioService);
            var rate = _audio?.GetProperty(AudioManager.PropertyOutputSampleRate);
            SampleRate = int.TryParse(rate, out var r) && r > 0 ? r : 48000;
            _focusListener = new FocusListener(OnFocusChange);
            _noisyReceiver = new NoisyReceiver(OnBecomingNoisy);
            Active = this;
        }

        public int SampleRate { get; }
        public bool IsRunning => _session?.Running == true;
        public double LatencyMs => _latencyMs;

        public IReadOnlyList<AudioDeviceInfo> Inputs => Enumerate(GetDevicesTargets.Inputs);
        public IReadOnlyList<AudioDeviceInfo> Outputs => Enumerate(GetDevicesTargets.Outputs);

        private IReadOnlyList<AudioDeviceInfo> Enumerate(GetDevicesTargets target)
        {
            if (_audio is null) return [];
            var list = _audio.GetDevices(target)!
                .Select(d => new AudioDeviceInfo(
                    d.Id, $"{d.ProductNameFormatted} ({d.Type})", "Android",
                    d.GetChannelCounts()?.DefaultIfEmpty(target == GetDevicesTargets.Inputs ? 1 : 2).Max() ?? 1,
                    SampleRate))
                .ToList();
            // 第一項 = 系統預設。編號用 0(真實裝置的 Id 從 1 起):介面把負數當成「沒選裝置」,
            // 用 -1 的話「啟動音訊」會一直回「請至少選一個輸出裝置」。
            list.Insert(0, new AudioDeviceInfo(0, target == GetDevicesTargets.Inputs ? "預設麥克風" : "預設輸出",
                                               "Android", target == GetDevicesTargets.Inputs ? 1 : 2,
                                               SampleRate, IsDefault: true));
            return list;
        }

        private PlatformDevice? Find(int id, GetDevicesTargets target)
            => _audio?.GetDevices(target)?.FirstOrDefault(d => d.Id == id);

        public void Start(int inputIndex, int outputIndex, int blockFrames, IAudioProcessor processor)
        {
            lock (_gate)
            {
                if (IsRunning) return;
                StopLocked();   // 上一次若是自己掛掉的,收掉殘留

                // 舊執行緒還在跑就不能開新的:兩條同時呼叫混音器,狀態會互相踩
                if (_stale is { IsAlive: true } && !_stale.Join(2000))
                    throw new InvalidOperationException(L.T("上一次的音訊還沒有停止,請稍後再試。"));
                _stale = null;

                if (_context.CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != Permission.Granted)
                {
                    MainActivity.ShowPermissionNotice();
                    throw new InvalidOperationException(L.T(PermissionNotice));
                }

                blockFrames = Math.Max(blockFrames, 128);
                if (!RequestFocus())
                    throw new InvalidOperationException(L.T("目前無法取得音訊(可能正在通話中),請稍後再試。"));

                var session = new Session();
                try
                {
                    Open(session, inputIndex, outputIndex, blockFrames);
                }
                catch
                {
                    AbandonFocus();
                    throw;
                }

                _processor = processor;
                _suspend = Suspend.None;
                _duck = 1f;
                _session = session;
                session.Thread = new Thread(() => Loop(session, inputIndex, outputIndex, blockFrames, processor))
                {
                    IsBackground = true,
                    Name = "KTISV-audio",
                };
                session.Thread.Start();

                if (!_noisyRegistered)
                {
                    _context.RegisterReceiver(_noisyReceiver, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
                    _noisyRegistered = true;
                }
                AudioForegroundService.Start(_context);
                MobileNotices.Clear();
            }
        }

        /// <summary>建立並啟動錄放串流,放進 <paramref name="session"/>。失敗時不留下任何佔用。</summary>
        private void Open(Session session, int inputIndex, int outputIndex, int blockFrames)
        {
            var inMin = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.PcmFloat);
            var outMin = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Stereo, Encoding.PcmFloat);
            var micError = L.T("無法開啟麥克風。可能有其他 App 正在使用它。");

            AudioRecord record;
            try
            {
                record = new AudioRecord.Builder()!
                    .SetAudioSource(AudioSource.Mic)!   // Mic 而非 VoiceCommunication:後者會開系統降噪/回音消除,把音樂當噪音削掉
                    .SetAudioFormat(new AudioFormat.Builder()!
                        .SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!
                        .SetChannelMask((ChannelOut)(int)ChannelIn.Mono)!.Build()!)!
                    .SetBufferSizeInBytes(Math.Max(inMin, blockFrames * 4 * 2))!
                    .Build()!;
            }
            catch (Java.Lang.Exception ex)
            {
                throw new InvalidOperationException(micError, ex);
            }

            AudioTrack? track = null;
            try
            {
                if (record.State != State.Initialized) throw new InvalidOperationException(micError);

                var builder = new AudioTrack.Builder()!
                    .SetAudioAttributes(PlaybackAttributes())!
                    .SetAudioFormat(new AudioFormat.Builder()!
                        .SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!
                        .SetChannelMask(ChannelOut.Stereo)!.Build()!)!
                    .SetBufferSizeInBytes(Math.Max(outMin, blockFrames * 8 * 2))!
                    .SetTransferMode(AudioTrackMode.Stream)!;
                // 低延遲模式是 Android 8.0 才有的 API;7.x 上呼叫會直接閃退
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                    builder.SetPerformanceMode(AudioTrackPerformanceMode.LowLatency);
                track = builder.Build()!;

                if (inputIndex > 0 && Find(inputIndex, GetDevicesTargets.Inputs) is { } inDev)
                    record.SetPreferredDevice(inDev);
                if (outputIndex > 0 && Find(outputIndex, GetDevicesTargets.Outputs) is { } outDev)
                    track.SetPreferredDevice(outDev);

                record.StartRecording();
                if (record.RecordingState != RecordState.Recording) throw new InvalidOperationException(micError);
                track.Play();
            }
            catch
            {
                // 輸出開不起來時不能讓麥克風一直被佔著
                record.Release();
                track?.Release();
                throw;
            }

            lock (session.Gate)
            {
                session.Record = record;
                session.Track = track;
            }
        }

        private static void Close(Session session)
        {
            lock (session.Gate)
            {
                try { session.Record?.Stop(); } catch { }
                try { session.Track?.Stop(); } catch { }
                session.Record?.Release();
                session.Track?.Release();
                session.Record = null;
                session.Track = null;
            }
        }

        private void Loop(Session s, int inputIndex, int outputIndex, int frames, IAudioProcessor processor)
        {
            var mic = new float[frames];
            var output = new float[frames * 2];
            var paused = false;
            var failures = 0;
            try
            {
                Process.SetThreadPriority(global::Android.OS.ThreadPriority.UrgentAudio);
                while (s.Running)
                {
                    try
                    {
                        if (s.Record is null) Open(s, inputIndex, outputIndex, frames);
                        var record = s.Record!;
                        var track = s.Track!;

                        if (_suspend != Suspend.None)
                        {
                            if (!paused)
                            {
                                record.Stop();      // 通話要用麥克風,一定要放開
                                track.Pause();
                                track.Flush();
                                paused = true;
                            }
                            // 暫停後使用者又按了播放 = 要拿回聲音
                            if (_suspend == Suspend.UntilUser && processor is NativeMixer { Player.Playing: true })
                                Resume();
                            Thread.Sleep(50);
                            continue;
                        }
                        if (paused)
                        {
                            record.StartRecording();
                            if (record.RecordingState != RecordState.Recording)
                                throw new InvalidOperationException("麥克風無法重新啟動");
                            track.Play();
                            paused = false;
                        }

                        var got = 0;
                        while (got < frames && s.Running && _suspend == Suspend.None)
                        {
                            var n = record.Read(mic, got, frames - got, 0 /* READ_BLOCKING */);
                            if (n <= 0)
                            {
                                if (!s.Running) break;    // Stop() 為了喚醒這裡而停了錄音
                                throw new InvalidOperationException($"AudioRecord 讀取失敗 ({n})");
                            }
                            got += n;
                        }
                        if (got < frames) continue;

                        processor.Process(mic, output);
                        var duck = _duck;
                        if (duck < 1f)
                            for (var i = 0; i < output.Length; i++) output[i] *= duck;

                        var written = track.Write(output, 0, output.Length, WriteMode.Blocking);
                        if (written < 0 && s.Running)
                            throw new InvalidOperationException($"AudioTrack 寫入失敗 ({written})");

                        // AudioTrack 已寫入但還沒播出的量 ≈ 輸出端延遲
                        _latencyMs = (track.BufferSizeInFrames + frames) * 1000.0 / SampleRate;
                        failures = 0;
                    }
                    catch (Exception ex) when (s.Running)
                    {
                        // 換裝置、音訊服務重啟都會讓串流失效(ERROR_DEAD_OBJECT):重建幾次再放棄
                        global::Android.Util.Log.Warn("KTISV", $"音訊串流失效,重建中: {ex.Message}");
                        Close(s);
                        paused = false;
                        if (++failures > 5) throw;
                        Thread.Sleep(200 * failures);
                    }
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("KTISV", $"音訊執行緒中止: {ex}");
                if (s.Running) MobileNotices.Show(new MobileNotice(BrokenNotice));
            }
            finally
            {
                var crashed = s.Running;
                s.Running = false;
                Close(s);
                if (crashed) AudioForegroundService.Stop(_context);
            }
        }

        public void Stop()
        {
            lock (_gate) StopLocked();
        }

        private void StopLocked()
        {
            var session = _session;
            if (session is null) return;
            _session = null;
            session.Running = false;

            // 阻塞中的 Read / Write 要靠停掉串流才會醒;釋放一律留給音訊執行緒自己做
            lock (session.Gate)
            {
                try { session.Record?.Stop(); } catch { }
                try { session.Track?.Pause(); } catch { }
            }
            if (session.Thread is { } thread && !thread.Join(1000)) _stale = thread;

            if (_noisyRegistered)
            {
                _context.UnregisterReceiver(_noisyReceiver);
                _noisyRegistered = false;
            }
            AbandonFocus();
            AudioForegroundService.Stop(_context);
            _suspend = Suspend.None;
            MobileNotices.Clear();
        }

        public void Dispose()
        {
            Stop();
            if (Active == this) Active = null;
        }

        // ── 音訊焦點 ────────────────────────────────────────────────────

        private static AudioAttributes PlaybackAttributes() => new AudioAttributes.Builder()!
            .SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!;

        private bool RequestFocus()
        {
            if (_audio is null) return true;
            AudioFocusRequest result;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                _focusRequest ??= new AudioFocusRequestClass.Builder(AudioFocus.Gain)
                    .SetAudioAttributes(PlaybackAttributes())!
                    .SetOnAudioFocusChangeListener(_focusListener)!
                    .Build()!;
                result = _audio.RequestAudioFocus(_focusRequest);
            }
            else
            {
#pragma warning disable CA1422 // 舊版本只有這個多載
                result = _audio.RequestAudioFocus(_focusListener, global::Android.Media.Stream.Music, AudioFocus.Gain);
#pragma warning restore CA1422
            }
            return result == AudioFocusRequest.Granted;
        }

        private void AbandonFocus()
        {
            if (_audio is null) return;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                if (_focusRequest is not null) _audio.AbandonAudioFocusRequest(_focusRequest);
            }
            else
            {
#pragma warning disable CA1422
                _audio.AbandonAudioFocus(_focusListener);
#pragma warning restore CA1422
            }
        }

        private void OnFocusChange(AudioFocus change)
        {
            if (!IsRunning) return;
            switch (change)
            {
                case AudioFocus.Gain:
                    _duck = 1f;
                    if (_suspend == Suspend.Transient)
                    {
                        _suspend = Suspend.None;
                        MobileNotices.Clear(PausedNotice);
                    }
                    break;
                case AudioFocus.LossTransientCanDuck:
                    // Android 8 起系統自己會壓低音量,再壓一次會太小聲
                    if (!OperatingSystem.IsAndroidVersionAtLeast(26)) _duck = 0.2f;
                    break;
                case AudioFocus.LossTransient:
                    if (_suspend == Suspend.None) Pause(Suspend.Transient, PausedNotice);
                    break;
                case AudioFocus.Loss:
                    (_processor as NativeMixer)?.Player.Pause();
                    Pause(Suspend.UntilUser, PausedNotice);
                    break;
            }
        }

        private void OnBecomingNoisy()
        {
            if (!IsRunning) return;
            (_processor as NativeMixer)?.Player.Pause();
            Pause(Suspend.UntilUser, UnpluggedNotice);
        }

        private void Pause(Suspend kind, string notice)
        {
            _suspend = kind;
            MobileNotices.Show(new MobileNotice(notice, "繼續", Resume));
        }

        /// <summary>使用者要拿回聲音(按了提示上的「繼續」、按播放,或回到 App)。</summary>
        public void Resume()
        {
            if (!IsRunning || _suspend == Suspend.None) return;
            if (!RequestFocus())
            {
                // 還在通話中。使用者按播放進來的那條路要把播放收回去,免得每 50 ms 重要一次焦點;
                // 來電中只是切回畫面則不能動播放器,掛斷後歌要自己接著唱
                if (_suspend == Suspend.UntilUser) (_processor as NativeMixer)?.Player.Pause();
                return;
            }
            _duck = 1f;
            _suspend = Suspend.None;
            MobileNotices.Clear();
        }

        /// <summary>
        /// 回到前景。系統沒有把焦點還回來的情況(對方永久佔用後結束)靠這裡恢復;
        /// 耳機拔掉的那種不自動恢復,否則喇叭一回到畫面就開始嘯叫。
        /// </summary>
        public void OnForeground()
        {
            if (MobileNotices.Current?.Message == PausedNotice) Resume();
        }

        private sealed class FocusListener(Action<AudioFocus> changed)
            : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
        {
            public void OnAudioFocusChange(AudioFocus focusChange) => changed(focusChange);
        }

        private sealed class NoisyReceiver(Action noisy) : BroadcastReceiver
        {
            public override void OnReceive(Context? context, Intent? intent)
            {
                if (intent?.Action == AudioManager.ActionAudioBecomingNoisy) noisy();
            }
        }
    }
}
