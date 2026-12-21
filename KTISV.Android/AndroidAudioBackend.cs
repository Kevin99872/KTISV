using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.Content;
using Android.Media;
using Android.OS;
using KTISV.Native.Audio;
using AudioDeviceInfo = KTISV.Native.Audio.AudioDeviceInfo;
using PlatformDevice = Android.Media.AudioDeviceInfo;

namespace KTISV.Android
{
    /// <summary>
    /// Android 的即時音訊:AudioRecord(單聲道麥克風)+ AudioTrack(立體聲、低延遲模式),
    /// 在同一條高優先權執行緒裡「讀一塊麥克風 → 混音 → 寫一塊輸出」。
    /// 全雙工的延遲取決於裝置;有 FEATURE_AUDIO_PRO / 低延遲的機型約 20–40 ms,
    /// 一般機型可能到 80 ms 以上。要更低得改用 Oboe(原生),這是之後的事。
    /// </summary>
    internal sealed class AndroidAudioBackend : IAudioBackend
    {
        private readonly AudioManager? _audio =
            (AudioManager?)global::Android.App.Application.Context.GetSystemService(Context.AudioService);

        private Thread? _thread;
        private volatile bool _running;
        private double _latencyMs;

        public AndroidAudioBackend()
        {
            var rate = _audio?.GetProperty(AudioManager.PropertyOutputSampleRate);
            SampleRate = int.TryParse(rate, out var r) && r > 0 ? r : 48000;
        }

        public int SampleRate { get; }
        public bool IsRunning => _running;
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
            // 第一項 -1 = 系統預設
            list.Insert(0, new AudioDeviceInfo(-1, target == GetDevicesTargets.Inputs ? "預設麥克風" : "預設輸出",
                                               "Android", target == GetDevicesTargets.Inputs ? 1 : 2,
                                               SampleRate, IsDefault: true));
            return list;
        }

        private PlatformDevice? Find(int id, GetDevicesTargets target)
            => _audio?.GetDevices(target)?.FirstOrDefault(d => d.Id == id);

        public void Start(int inputIndex, int outputIndex, int blockFrames, IAudioProcessor processor)
        {
            if (_running) return;
            blockFrames = Math.Max(blockFrames, 128);

            var inMin = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.PcmFloat);
            var outMin = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Stereo, Encoding.PcmFloat);

            var record = new AudioRecord.Builder()!
                .SetAudioSource(AudioSource.Mic)!   // Mic 而非 VoiceCommunication:後者會開系統降噪/回音消除,把音樂當噪音削掉
                .SetAudioFormat(new AudioFormat.Builder()!
                    .SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!
                    .SetChannelMask((ChannelOut)(int)ChannelIn.Mono)!.Build()!)!
                .SetBufferSizeInBytes(Math.Max(inMin, blockFrames * 4 * 2))!
                .Build()!;
            if (record.State != State.Initialized)
            {
                record.Release();
                throw new InvalidOperationException("無法開啟麥克風。請確認已授予錄音權限。");
            }

            var builder = new AudioTrack.Builder()!
                .SetAudioAttributes(new AudioAttributes.Builder()!
                    .SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!)!
                .SetAudioFormat(new AudioFormat.Builder()!
                    .SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!
                    .SetChannelMask(ChannelOut.Stereo)!.Build()!)!
                .SetBufferSizeInBytes(Math.Max(outMin, blockFrames * 8 * 2))!
                .SetTransferMode(AudioTrackMode.Stream)!;
            // 低延遲模式是 Android 8.0 才有的 API;7.x 上呼叫會直接閃退
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                builder.SetPerformanceMode(AudioTrackPerformanceMode.LowLatency);

            AudioTrack track;
            try
            {
                track = builder.Build()!;
            }
            catch
            {
                record.Release();   // 輸出開不起來時不能讓麥克風一直被佔著
                throw;
            }

            if (inputIndex >= 0 && Find(inputIndex, GetDevicesTargets.Inputs) is { } inDev)
                record.SetPreferredDevice(inDev);
            if (outputIndex >= 0 && Find(outputIndex, GetDevicesTargets.Outputs) is { } outDev)
                track.SetPreferredDevice(outDev);

            _running = true;
            _thread = new Thread(() => Loop(record, track, blockFrames, processor))
            {
                IsBackground = true,
                Name = "KTISV-audio",
            };
            _thread.Start();
        }

        private void Loop(AudioRecord record, AudioTrack track, int frames, IAudioProcessor processor)
        {
            try
            {
                Process.SetThreadPriority(global::Android.OS.ThreadPriority.UrgentAudio);
                var mic = new float[frames];
                var output = new float[frames * 2];
                record.StartRecording();
                track.Play();

                while (_running)
                {
                    var got = 0;
                    while (got < frames && _running)
                    {
                        var n = record.Read(mic, got, frames - got, 0 /* READ_BLOCKING */);
                        if (n < 0) throw new InvalidOperationException($"AudioRecord 讀取失敗 ({n})");
                        got += n;
                    }
                    processor.Process(mic, output);
                    track.Write(output, 0, output.Length, WriteMode.Blocking);

                    // AudioTrack 已寫入但還沒播出的量 ≈ 輸出端延遲
                    _latencyMs = (track.BufferSizeInFrames + frames) * 1000.0 / SampleRate;
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("KTISV", $"音訊執行緒中止: {ex}");
            }
            finally
            {
                _running = false;
                try { record.Stop(); } catch { }
                try { track.Stop(); } catch { }
                record.Release();
                track.Release();
            }
        }

        public void Stop()
        {
            _running = false;
            _thread?.Join(1000);
            _thread = null;
        }

        public void Dispose() => Stop();
    }
}
