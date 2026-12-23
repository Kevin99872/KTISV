using System;

namespace KTISV.iOS
{
    /// <summary>
    /// 麥克風取樣率(藍牙、換裝置後可能是 16 k / 44.1 k)→ 引擎取樣率的線性內插重取樣。
    /// 音訊是一塊一塊來的,小數位置與上一塊的最後一個取樣要跨塊保留,否則每塊接縫處都會喀一聲。
    /// 這個檔案不依賴 iOS API。
    /// </summary>
    internal sealed class MicResampler(double sourceRate, double targetRate)
    {
        private readonly double _step = sourceRate / targetRate;
        private double _position;       // 相對於目前這塊開頭的來源位置;(-1, 0) 代表落在上一塊末尾與這塊開頭之間
        private float _previous;

        /// <summary>每個輸入區塊最多會產生幾個輸出取樣。</summary>
        public int MaxOutput(int inputCount) => (int)Math.Ceiling(inputCount / _step) + 1;

        /// <summary>回傳寫進 <paramref name="output"/> 的取樣數。</summary>
        public int Process(ReadOnlySpan<float> input, Span<float> output)
        {
            if (input.IsEmpty) return 0;
            var written = 0;
            // 需要 floor(position) + 1 落在這塊裡才能內插
            while (_position < input.Length - 1 && written < output.Length)
            {
                var index = (int)Math.Floor(_position);
                var t = (float)(_position - index);
                var a = index < 0 ? _previous : input[index];
                output[written++] = a + (input[index + 1] - a) * t;
                _position += _step;
            }
            _position -= input.Length;
            _previous = input[^1];
            return written;
        }
    }
}
