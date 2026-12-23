using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AVFoundation;
using Foundation;
using KTISV.Native.Audio;

namespace KTISV.iOS
{
    /// <summary>
    /// 用 AVAudioFile 讀、AVAudioConverter 轉成引擎的取樣率與立體聲 float,
    /// 系統內建的格式都能解(mp3 / m4a / aac / flac / wav / caf)。
    /// 檔案選擇器給的是 security-scoped URL,存取前要 StartAccessingSecurityScopedResource。
    /// 注意:這份沒有在實機驗證過。
    /// </summary>
    internal sealed class IosMediaDecoder : IMediaDecoder
    {
        public Task<DecodedMedia> DecodeAsync(string source, int targetSampleRate,
                                              IProgress<double>? progress, CancellationToken cancellation)
            => Task.Run(() => Decode(source, targetSampleRate, progress, cancellation), cancellation);

        private static DecodedMedia Decode(string source, int targetRate, IProgress<double>? progress,
                                           CancellationToken cancellation)
        {
            var url = source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                ? NSUrl.FromString(source)! : NSUrl.FromFilename(source);
            var scoped = url.StartAccessingSecurityScopedResource();
            try
            {
                using var file = new AVAudioFile(url, out var error);
                if (error is not null) throw new InvalidOperationException(error.LocalizedDescription);

                using var target = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, targetRate, 2, false);
                using var converter = new AVAudioConverter(file.ProcessingFormat, target);

                var total = (long)(file.Length * targetRate / file.ProcessingFormat.SampleRate);
                var result = new float[total * 2 + 4096];
                var written = 0L;
                const uint Chunk = 8192;
                using var input = new AVAudioPcmBuffer(file.ProcessingFormat, Chunk);
                using var output = new AVAudioPcmBuffer(target, (uint)(Chunk * targetRate / file.ProcessingFormat.SampleRate) + 64);

                while (file.FramePosition < file.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    file.ReadIntoBuffer(input, out error);
                    if (error is not null || input.FrameLength == 0) break;

                    var supplied = false;
                    converter.ConvertToBuffer(output, out error, (uint _, out AVAudioConverterInputStatus status) =>
                    {
                        if (supplied) { status = AVAudioConverterInputStatus.NoDataNow; return null!; }
                        supplied = true;
                        status = AVAudioConverterInputStatus.HaveData;
                        return input;
                    });
                    if (error is not null) throw new InvalidOperationException(error.LocalizedDescription);

                    unsafe
                    {
                        var ch = (float**)output.FloatChannelData;
                        var n = (int)output.FrameLength;
                        for (var i = 0; i < n && (written + i) * 2 + 1 < result.Length; i++)
                        {
                            result[(written + i) * 2] = ch[0][i];
                            result[(written + i) * 2 + 1] = ch[1][i];
                        }
                        written += n;
                    }
                    progress?.Report(file.FramePosition / (double)file.Length);
                }

                Array.Resize(ref result, (int)(written * 2));
                return new DecodedMedia(Path.GetFileNameWithoutExtension(url.Path ?? source), result, targetRate);
            }
            finally
            {
                if (scoped) url.StopAccessingSecurityScopedResource();
            }
        }
    }
}
