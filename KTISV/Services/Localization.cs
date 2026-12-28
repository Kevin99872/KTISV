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
    /// 各語言的表在 <c>Localization{語言}.cs</c>,鍵都一樣。表裡查不到時先退回英文,
    /// 再退回中文原文(簡體中文直接退回原文),缺翻譯不會變成空白或代號。
    /// </summary>
    public static partial class Localization
    {
        public const string TraditionalChinese = "zh-Hant";
        public const string SimplifiedChinese = "zh-Hans";
        public const string English = "en";
        public const string Japanese = "ja";
        public const string Korean = "ko";
        public const string Spanish = "es";

        private static string _current = TraditionalChinese;
        private static (string Code, string Name, Dictionary<string, string>? Table, string? Fonts)[]? _supported;
        private static string _previous = TraditionalChinese;

        /// <summary>語言變更時觸發,讓介面重新取字串。</summary>
        public static event Action? LanguageChanged;

        public static string Current
        {
            get => _current;
            set
            {
                var code = Normalize(value);
                if (_current == code) return;
                _previous = _current;
                _current = code;
                LanguageChanged?.Invoke();
            }
        }

        /// <summary>
        /// 支援的語言,順序就是語言選單的順序。繁體中文是原文,沒有表。
        /// 字型要指名:系統是照 Windows 的語言挑退回字型,在繁中系統上
        /// 簡體字會缺字、日文漢字會變成台灣字形。
        /// 第一次用到才建立:各語言的表在別的檔案,靜態欄位的初始化順序不保證表已經好了。
        /// </summary>
        private static (string Code, string Name, Dictionary<string, string>? Table, string? Fonts)[] Supported => _supported ??=
        [
            (TraditionalChinese, "繁體中文", null, null),
            (SimplifiedChinese, "简体中文", SimplifiedChineseTable, "Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC"),
            (English, "English", EnglishTable, null),
            (Japanese, "日本語", JapaneseTable, "Yu Gothic UI, Hiragino Sans, Noto Sans CJK JP"),
            (Korean, "한국어", KoreanTable, "Malgun Gothic, Apple SD Gothic Neo, Noto Sans CJK KR"),
            (Spanish, "Español", SpanishTable, null),
        ];

        /// <summary>語言選單顯示的名稱,各用自己的文字寫。</summary>
        public static IReadOnlyList<string> Names => Array.ConvertAll(Supported, x => x.Name);

        /// <summary>目前語言要優先使用的字型;沒有特別指定時為 null。</summary>
        public static string? Fonts => Supported[IndexOf(_current)].Fonts;

        private static string Normalize(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return TraditionalChinese;
            var parts = code.ToLowerInvariant().Split('-', '_');
            if (parts[0] == "zh")
                return Array.Exists(parts, x => x is "hans" or "cn" or "sg") ? SimplifiedChinese : TraditionalChinese;
            // 沒支援的語言用英文,比中文更多人看得懂
            return Array.Exists(Supported, x => x.Code == parts[0]) ? parts[0] : English;
        }

        /// <summary>第一次開啟時依系統語言挑的介面語言。</summary>
        public static string FromSystem() => Normalize(CultureInfo.CurrentUICulture.Name);

        public static int IndexOf(string? code)
        {
            var normalized = Normalize(code);
            return Array.FindIndex(Supported, x => x.Code == normalized);
        }

        public static string CodeAt(int index) => Supported[Math.Clamp(index, 0, Supported.Length - 1)].Code;

        /// <summary>取目前語言的字串。</summary>
        public static string T(string chinese)
        {
            if (Supported[IndexOf(_current)].Table is not { } table) return chinese;
            if (table.TryGetValue(chinese, out var value)) return value;
            return _current != SimplifiedChinese && EnglishTable.TryGetValue(chinese, out value) ? value : chinese;
        }

        /// <summary>帶參數的版本;格式字串用 <c>{0}</c>、<c>{1:0.#}</c> 這種寫法。</summary>
        public static string F(string chineseFormat, params object?[] args) =>
            string.Format(CultureInfo.CurrentCulture, T(chineseFormat), args);

        /// <summary>把幾個名稱連成一串,中文與日文用頓號、其他用逗號。</summary>
        public static string List(IEnumerable<string?> items) =>
            string.Join(_current is TraditionalChinese or SimplifiedChinese or Japanese ? "、" : ", ", items);

        /// <summary>觀看次數的縮寫,各語言的單位不同(萬 / 億、K / M、mil)。</summary>
        public static string Count(long value)
        {
            (double Size, string Suffix)[] units = _current switch
            {
                TraditionalChinese => [(1e8, " 億"), (1e4, " 萬")],
                SimplifiedChinese => [(1e8, " 亿"), (1e4, " 万")],
                Japanese => [(1e8, "億"), (1e4, "万")],
                Korean => [(1e8, "억"), (1e4, "만")],
                Spanish => [(1e6, " M"), (1e3, " mil")],
                _ => [(1e9, "B"), (1e6, "M"), (1e3, "K")],
            };
            foreach (var (size, suffix) in units)
                if (value >= size) return $"{value / size:0.#}{suffix}";
            return value.ToString(CultureInfo.CurrentCulture);
        }

        /// <summary>
        /// 翻譯引擎送來的訊息(進度階段、失敗原因)。
        ///
        /// 固定的句子直接查表;只有少數常見句型帶數字,用樣式對回格式字串。
        /// 其餘(例外訊息、yt-dlp 的錯誤)照原文顯示。
        /// </summary>
        public static string FromEngine(string? message)
        {
            if (string.IsNullOrEmpty(message) || _current == TraditionalChinese) return message ?? "";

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
        /// 引擎那邊用 f-string 組出來的句子 → 格式字串(即翻譯表的鍵)。
        /// 改了引擎的訊息,這裡與各語言的表要跟著改。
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
            // 畫面上的字是用切換前的語言寫的,先認回中文原文再翻
            if (Supported[IndexOf(_previous)].Table is { } table)
                foreach (var (chinese, value) in table)
                    if (value == text) return T(chinese);
            return T(text);
        }

        [GeneratedRegex(@"^測試 (獨佔|共享) / (\d+) 取樣$")]
        private static partial Regex TuneTrial();

        [GeneratedRegex(@"^只抓到 (\d+) 拍")]
        private static partial Regex FewBeats();
    }
}
