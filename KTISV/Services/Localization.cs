using System;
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

            return T(message);
        }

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
