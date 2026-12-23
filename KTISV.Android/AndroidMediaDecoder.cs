using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Media;
using Android.Provider;
using KTISV.Native.Audio;

namespace KTISV.Android
{
    /// <summary>
    /// 用系統內建的 MediaExtractor + MediaCodec 解碼(mp3 / m4a / aac / flac / ogg / wav / opus,
    /// 以及影片檔的音軌),不需要帶 ffmpeg。整首解碼到記憶體,轉成引擎的取樣率與立體聲。
    /// 來源可以是檔案路徑,也可以是檔案選擇器給的 content:// URI。
    /// </summary>
    internal sealed class AndroidMediaDecoder(Context context) : IMediaDecoder
    {
        public Task<DecodedMedia> DecodeAsync(string source, int targetSampleRate,
                                              IProgress<double>? progress, CancellationToken cancellation)
            => Task.Run(() => Decode(source, targetSampleRate, progress, cancellation), cancellation);

        private DecodedMedia Decode(string source, int targetRate, IProgress<double>? progress,
                                    CancellationToken cancellation)
        {
            // Java 端的 MediaExtractor / MediaCodec 要呼叫 Release() 才會放掉原生資源;
            // C# 的 Dispose() 只釋放 JNI 參照。解碼器實例有限,漏掉幾次就開不出新的。
            using var extractor = new MediaExtractor();
            try
            {
                return Decode(extractor, source, targetRate, progress, cancellation);
            }
            finally
            {
                extractor.Release();
            }
        }

        private DecodedMedia Decode(MediaExtractor extractor, string source, int targetRate,
                                    IProgress<double>? progress, CancellationToken cancellation)
        {
            if (source.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                extractor.SetDataSource(context, global::Android.Net.Uri.Parse(source)!, null);
            else
                extractor.SetDataSource(source);

            var track = -1;
            MediaFormat? format = null;
            for (var i = 0; i < extractor.TrackCount; i++)
            {
                var f = extractor.GetTrackFormat(i);
                if (f.GetString(MediaFormat.KeyMime)?.StartsWith("audio/") == true)
                {
                    track = i; format = f; break;
                }
            }
            if (track < 0 || format is null) throw new InvalidOperationException("這個檔案裡沒有音訊軌。");

            extractor.SelectTrack(track);
            var mime = format.GetString(MediaFormat.KeyMime)!;
            var durationUs = format.ContainsKey(MediaFormat.KeyDuration) ? format.GetLong(MediaFormat.KeyDuration) : 0;

            using var codec = MediaCodec.CreateDecoderByType(mime)!;
            var pcm = new List<short>(1 << 20);
            var channels = format.GetInteger(MediaFormat.KeyChannelCount);
            var rate = format.GetInteger(MediaFormat.KeySampleRate);
            try
            {
                codec.Configure(format, null, null, MediaCodecConfigFlags.None);
                codec.Start();

                var info = new MediaCodec.BufferInfo();
                var inputDone = false;
                var outputDone = false;

                while (!outputDone)
                {
                    cancellation.ThrowIfCancellationRequested();

                    if (!inputDone)
                    {
                        var idx = codec.DequeueInputBuffer(10_000);
                        if (idx >= 0)
                        {
                            var buf = codec.GetInputBuffer(idx)!;
                            var size = extractor.ReadSampleData(buf, 0);
                            if (size < 0)
                            {
                                codec.QueueInputBuffer(idx, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                                inputDone = true;
                            }
                            else
                            {
                                codec.QueueInputBuffer(idx, 0, size, extractor.SampleTime, 0);
                                extractor.Advance();
                                if (durationUs > 0)
                                    progress?.Report(Math.Clamp(extractor.SampleTime / (double)durationUs, 0, 1) * 0.9);
                            }
                        }
                    }

                    var outIdx = codec.DequeueOutputBuffer(info, 10_000);
                    if (outIdx >= 0)
                    {
                        if (info.Size > 0)
                        {
                            var buf = codec.GetOutputBuffer(outIdx)!;
                            buf.Position(info.Offset);
                            buf.Limit(info.Offset + info.Size);
                            var shorts = new short[info.Size / 2];
                            buf.AsShortBuffer()!.Get(shorts);
                            pcm.AddRange(shorts);
                        }
                        codec.ReleaseOutputBuffer(outIdx, false);
                        if ((info.Flags & MediaCodecBufferFlags.EndOfStream) != 0) outputDone = true;
                    }
                    else if (outIdx == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        var changed = codec.OutputFormat;
                        channels = changed.GetInteger(MediaFormat.KeyChannelCount);
                        rate = changed.GetInteger(MediaFormat.KeySampleRate);
                    }
                }
                codec.Stop();
            }
            finally
            {
                codec.Release();
            }

            progress?.Report(0.95);
            var stereo = ToStereoFloat(pcm, channels, rate, targetRate);
            progress?.Report(1);
            return new DecodedMedia(TitleOf(source), stereo, targetRate);
        }

        /// <summary>16-bit 交錯 PCM → 立體聲 float,並用線性內插轉成目標取樣率。</summary>
        private static float[] ToStereoFloat(List<short> pcm, int channels, int rate, int targetRate)
        {
            channels = Math.Max(1, channels);
            var frames = pcm.Count / channels;
            var outFrames = rate == targetRate ? frames : (int)((long)frames * targetRate / rate);
            var result = new float[outFrames * 2];
            const float Scale = 1f / 32768f;

            float Sample(int frame, int ch) =>
                pcm[Math.Min(frame, frames - 1) * channels + Math.Min(ch, channels - 1)] * Scale;

            for (var i = 0; i < outFrames; i++)
            {
                var pos = rate == targetRate ? i : i * (double)rate / targetRate;
                var i0 = (int)pos;
                var t = (float)(pos - i0);
                for (var c = 0; c < 2; c++)
                {
                    var a = Sample(i0, c);
                    result[2 * i + c] = t == 0 ? a : a + (Sample(i0 + 1, c) - a) * t;
                }
            }
            return result;
        }

        private string TitleOf(string source)
        {
            if (source.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var cursor = context.ContentResolver!.Query(
                        global::Android.Net.Uri.Parse(source)!, [IOpenableColumns.DisplayName], null, null, null);
                    if (cursor is not null && cursor.MoveToFirst())
                        return Path.GetFileNameWithoutExtension(cursor.GetString(0) ?? "") is { Length: > 0 } n ? n : source;
                }
                catch (Exception) { /* 拿不到檔名就用網址 */ }
                return source;
            }
            return Path.GetFileNameWithoutExtension(source);
        }
    }
}
