using System;

namespace KTISV.Views
{
    /// <summary>
    /// 平台層要使用者知道的一件事。字串是中文原文(在地化鍵),顯示時才翻譯。
    /// <paramref name="ActionText"/> 與 <paramref name="Action"/> 同時給才會出現按鈕。
    /// </summary>
    public sealed record MobileNotice(string Message, string? ActionText = null, Action? Action = null);

    /// <summary>
    /// 平台層(Android / iOS 專案)往手機主畫面送提示的管道:權限被拒、被來電中斷等。
    /// 共用程式碼看不到平台專案,所以反過來由平台專案寫進這裡。可以從任何執行緒呼叫。
    /// </summary>
    public static class MobileNotices
    {
        public static MobileNotice? Current { get; private set; }

        public static event Action? Changed;

        public static void Show(MobileNotice notice)
        {
            Current = notice;
            Changed?.Invoke();
        }

        /// <summary>收掉提示。給了 <paramref name="message"/> 時,只有目前顯示的是它才收。</summary>
        public static void Clear(string? message = null)
        {
            if (Current is null || (message is not null && Current.Message != message)) return;
            Current = null;
            Changed?.Invoke();
        }
    }
}
