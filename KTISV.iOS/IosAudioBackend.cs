using System;
using System.Collections.Generic;
using AVFoundation;
using Foundation;
using KTISV.Native.Audio;

namespace KTISV.iOS
{
    /// <summary>
    /// iOS 的即時音訊:AVAudioEngine。麥克風用 inputNode 的 tap 收進環形緩衝,
    /// 輸出用 AVAudioSourceNode 的 render 回呼把混好的音訊交給系統。
    /// 音訊工作階段設成 PlayAndRecord + 低延遲的 IO 緩衝,並指定 Default 模式,
    /// 避免 VoiceChat 模式的系統降噪把音樂當噪音削掉。
    /// 注意:這份沒有在實機驗證過。
    /// </summary>
    internal sealed class IosAudioBackend : IAudioBackend
    {
        private AVAudioEngine? _engine;
        private float[] _ring = new float[48000];
        private int _readPos, _writePos;
        private int _tapFrames;
        private readonly object _ringLock = new();

        public int SampleRate => (int)AVAudioSession.SharedInstance().SampleRate switch { 0 => 48000, var r => r };
        public bool IsRunning => _engine?.Running == true;
        public double LatencyMs => AVAudioSession.SharedInstance().IOBufferDuration * 1000
                                   + AVAudioSession.SharedInstance().InputLatency * 1000
                                   + AVAudioSession.SharedInstance().OutputLatency * 1000;

        public IReadOnlyList<AudioDeviceInfo> Inputs =>
            [new(-1, "預設麥克風", "iOS", 1, SampleRate, IsDefault: true)];

        public IReadOnlyList<AudioDeviceInfo> Outputs =>
            [new(-1, "預設輸出", "iOS", 2, SampleRate, IsDefault: true)];

        public void Start(int inputIndex, int outputIndex, int blockFrames, IAudioProcessor processor)
        {
            var session = AVAudioSession.SharedInstance();
            session.SetCategory(AVAudioSessionCategory.PlayAndRecord,
                                AVAudioSessionCategoryOptions.AllowBluetoothA2DP
                                | AVAudioSessionCategoryOptions.DefaultToSpeaker, out var error);
            if (error is not null) throw new InvalidOperationException(error.LocalizedDescription);
            session.SetMode(AVAudioSessionMode.Default, out _);
            session.SetPreferredIOBufferDuration(blockFrames / (double)SampleRate, out _);
            session.SetActive(true, out error);
            if (error is not null)
                throw new InvalidOperationException("無法啟用音訊工作階段:" + error.LocalizedDescription);

            _engine = new AVAudioEngine();
            var input = _engine.InputNode;
            var inputFormat = input.GetBusOutputFormat(0);

            input.InstallTapOnBus(0, (uint)blockFrames, inputFormat, (buffer, _) =>
            {
                // 只取第一個聲道
                unsafe
                {
                    var data = (float*)buffer.FloatChannelData;   // float**
                    var ch0 = ((float**)data)[0];
                    lock (_ringLock)
                    {
                        _tapFrames = (int)buffer.FrameLength;
                        for (var i = 0; i < _tapFrames; i++)
                        {
                            _ring[_writePos] = ch0[i];
                            _writePos = (_writePos + 1) % _ring.Length;
                        }
                    }
                }
            });

            var micScratch = new float[8192];
            var outScratch = new float[16384];
            var source = new AVAudioSourceNode(new AVAudioFormat((double)SampleRate, 2u),
                (ref bool silence, ref AudioToolbox.AudioTimeStamp ts, uint frames, AudioToolbox.AudioBuffers buffers) =>
                {
                    var n = (int)Math.Min(frames, 8192);
                    lock (_ringLock)
                    {
                        // 積壓超過「一個 tap 區塊 + 這次要的量」就丟掉舊的,不然延遲只增不減
                        var backlog = (_writePos - _readPos + _ring.Length) % _ring.Length;
                        var keep = _tapFrames + n;
                        if (backlog > keep) _readPos = (_readPos + backlog - keep) % _ring.Length;

                        for (var i = 0; i < n; i++)
                        {
                            micScratch[i] = _readPos == _writePos ? 0f : _ring[_readPos];
                            if (_readPos != _writePos) _readPos = (_readPos + 1) % _ring.Length;
                        }
                    }
                    processor.Process(micScratch.AsSpan(0, n), outScratch.AsSpan(0, n * 2));

                    unsafe
                    {
                        var left = (float*)buffers[0].Data;
                        var right = buffers.Count > 1 ? (float*)buffers[1].Data : null;
                        for (var i = 0; i < n; i++)
                        {
                            left[i] = outScratch[2 * i];
                            if (right is not null) right[i] = outScratch[2 * i + 1];
                        }
                    }
                    return 0;
                });

            _engine.AttachNode(source);
            _engine.Connect(source, _engine.MainMixerNode, null);
            _engine.Prepare();
            if (!_engine.StartAndReturnError(out error))
                throw new InvalidOperationException("無法啟動音訊引擎:" + error?.LocalizedDescription);
        }

        public void Stop()
        {
            if (_engine is null) return;
            _engine.InputNode.RemoveTapOnBus(0);
            _engine.Stop();
            _engine.Dispose();
            _engine = null;
            lock (_ringLock) { _readPos = _writePos = 0; }
        }

        public void Dispose() => Stop();
    }
}
