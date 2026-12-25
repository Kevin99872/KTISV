using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KTISV.Services
{
    /// <summary>
    /// 介面字串的本地化。
    ///
    /// 用**中文原文當鍵**:程式碼與 XAML 裡讀到的就是畫面上的字,不必另外對照代號;
    /// 英文表查不到時回傳原文,缺翻譯只會顯示中文,不會變成空白或代號。
    /// 英文表在 <c>LocalizationEnglish.cs</c>。
    /// </summary>
    public static partial class Localization
    {
        public const string TraditionalChinese = "zh-Hant";
        public const string English = "en";

        private static string _current = TraditionalChinese;

        /// <summary>語言變更時觸發,讓介面重新取字串。</summary>
        public static event Action? LanguageChanged;

        public static string Current
        {
            get => _current;
            set
            {
                var code = Normalize(value);
                if (_current == code) return;
                _current = code;
                LanguageChanged?.Invoke();
            }
        }

        public static bool IsEnglish => _current == English;

        private static string Normalize(string? code) =>
            string.IsNullOrWhiteSpace(code) ? TraditionalChinese
            : code.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? English
            : TraditionalChinese;

        public static int IndexOf(string? code) => Normalize(code) == English ? 1 : 0;

        /// <summary>取目前語言的字串。</summary>
        public static string T(string chinese) =>
            IsEnglish && EnglishTable.TryGetValue(chinese, out var value) ? value : chinese;

        /// <summary>帶參數的版本;格式字串用 <c>{0}</c>、<c>{1:0.#}</c> 這種寫法。</summary>
        public static string F(string chineseFormat, params object?[] args) =>
            string.Format(CultureInfo.CurrentCulture, T(chineseFormat), args);

        /// <summary>把幾個名稱連成一串,中文用頓號、英文用逗號。</summary>
        public static string List(IEnumerable<string?> items) => string.Join(IsEnglish ? ", " : "、", items);

        /// <summary>
        /// 翻譯引擎送來的訊息(進度階段、失敗原因)。
        ///
        /// 固定的句子直接查表;只有少數常見句型帶數字,用樣式對回格式字串。
        /// 其餘(例外訊息、yt-dlp 的錯誤)照原文顯示。
        /// </summary>
        public static string FromEngine(string? message)
        {
            if (string.IsNullOrEmpty(message) || !IsEnglish) return message ?? "";

            var trial = TuneTrial().Match(message);
            if (trial.Success)
                return F("測試 {0} / {1} 取樣", T(trial.Groups[1].Value), trial.Groups[2].Value);

            var beats = FewBeats().Match(message);
            if (beats.Success)
                return F("只抓到 {0} 拍 —— 請大聲一點,每一拍都要念出來", beats.Groups[1].Value);

            foreach (var (pattern, format) in EnginePatterns)
            {
                var match = pattern.Match(message);
                if (!match.Success) continue;
                // 抓到的部分可能本身也是引擎句子(例如巢狀的原因),一併翻譯
                var args = new object[match.Groups.Count - 1];
                for (var i = 0; i < args.Length; i++) args[i] = FromEngine(match.Groups[i + 1].Value);
                return F(format, args);
            }

            return T(message);
        }

        /// <summary>
        /// 引擎那邊用 f-string 組出來的句子 → 格式字串(即英文表的鍵)。
        /// 改了引擎的訊息,這裡與英文表要跟著改。
        /// </summary>
        private static readonly (Regex Pattern, string Format)[] EnginePatterns = Array.ConvertAll(
            new (string, string)[]
            {
                (@"^(.+) 裡沒有 \.onnx 模型$", "{0} 裡沒有 .onnx 模型"),
                (@"^找不到 (torch|demucs)$", "找不到 {0}"),
                (@"^內建的 Demucs 無法載入\((.+)\)。可另外建一個", "內建的 Demucs 無法載入({0})。可另外建一個裝了 demucs 的環境,在設定填入其 python.exe 路徑,或設定 KTISV_DEMUCS_PYTHON。"),
                (@"^沒有可用的 Demucs 環境。內建的無法載入:(.+)$", "沒有可用的 Demucs 環境。內建的無法載入:{0}"),
                (@"^Demucs 執行失敗:(.+)$", "Demucs 執行失敗:{0}"),
                (@"^缺少 Python 套件 (.+)$", "缺少 Python 套件 {0}"),
                (@"^沒有可用的自訓模型。把訓練匯出的 \.onnx 放進 (.+) 就會出現在選單裡。$", "沒有可用的自訓模型。把訓練匯出的 .onnx 放進 {0} 就會出現在選單裡。"),
                (@"^找不到模型:(.+)$", "找不到模型:{0}"),
                (@"^找不到檔案: (.+)$", "找不到檔案: {0}"),
                (@"^無法載入模型:(.+)$", "無法載入模型:{0}"),
                (@"^推論失敗:(.+)$", "推論失敗:{0}"),
                (@"^ffmpeg 解碼失敗: (.+)$", "ffmpeg 解碼失敗: {0}"),
                (@"^下載失敗: (.+)$", "下載失敗: {0}"),
                (@"^搜尋失敗: (.+)$", "搜尋失敗:{0}"),
                (@"^開啟音訊裝置失敗: (.+)$", "開啟音訊裝置失敗: {0}"),
                (@"^(.+):端點為 (\d+) Hz,引擎為 (\d+) Hz,已由 WASAPI 自動轉換。$", "{0}:端點為 {1} Hz,引擎為 {2} Hz,已由 WASAPI 自動轉換。"),
                (@"^(.+):無法使用獨佔模式,已退回共享模式\((.+)\)$", "{0}:無法使用獨佔模式,已退回共享模式({1})"),
                (@"^建立虛擬喇叭失敗:(.+)$", "建立虛擬喇叭失敗:{0}"),
                (@"^建立虛擬麥克風失敗:(.+)$", "建立虛擬麥克風失敗:{0}"),
                (@"^無法接上虛擬麥克風。剛裝好元件的話,請先重新開機。詳細訊息: (.+)$", "無法接上虛擬麥克風。剛裝好元件的話,請先重新開機。詳細訊息: {0}"),
                (@"^無法接上虛擬麥克風:(.+)$", "無法接上虛擬麥克風:{0}"),
                (@"^手機版不支援的指令: (.+)$", "手機版不支援的指令: {0}"),
            },
            entry => (new Regex(entry.Item1, RegexOptions.Singleline), entry.Item2));

        /// <summary>
        /// 把已經存起來的固定字串換成目前語言(例如停在畫面上的狀態列文字)。
        /// 帶參數的句子認不回來,等下一次更新時自然換掉。
        /// </summary>
        public static string Retranslate(string text)
        {
            if (EnglishTable.TryGetValue(text, out var english))
                return IsEnglish ? english : text;
            if (!IsEnglish)
            {
                foreach (var (chinese, value) in EnglishTable)
                    if (value == text) return chinese;
            }
            return text;
        }

        [GeneratedRegex(@"^測試 (獨佔|共享) / (\d+) 取樣$")]
        private static partial Regex TuneTrial();

        [GeneratedRegex(@"^只抓到 (\d+) 拍")]
        private static partial Regex FewBeats();
    }
}
