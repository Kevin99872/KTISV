using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KTISV.Services
{
    /// <summary>
    /// 前端與「引擎」之間的通道。桌面版背後是 TCP + Python 行程(<see cref="EngineClient"/>),
    /// 手機版背後是行程內的 C# 引擎;ViewModel 只認這個介面,不知道差別。
    /// </summary>
    public interface IEngineChannel : IAsyncDisposable
    {
        bool IsConnected { get; }

        /// <summary>引擎推送的事件:(事件名稱, 資料)。在背景執行緒上觸發。</summary>
        event Action<string, JsonElement>? EventReceived;

        /// <summary>連線中斷(引擎當掉或關閉)。</summary>
        event Action<Exception?>? Disconnected;

        /// <summary>某一則訊息處理失敗,但連線仍然存活。</summary>
        event Action<Exception>? DispatchError;

        Task<JsonElement> CallAsync(string command, object? args = null,
                                    CancellationToken cancellation = default);

        /// <summary>送出指令但不等回應 —— 給推桿這種高頻更新用。順序要與呼叫順序一致。</summary>
        void Post(string command, object? args = null);
    }

    /// <summary>
    /// 啟動並持有某種引擎。桌面是 <see cref="DesktopEngineHost"/>(Python 子行程),
    /// 手機由各平台專案提供行程內的實作。
    /// </summary>
    public interface IEngineHost : IDisposable
    {
        /// <summary>引擎自己印出的診斷訊息。</summary>
        event Action<string>? DiagnosticReceived;

        string EngineVersion { get; }

        /// <summary>給日誌看的描述,例如 Python 路徑或「內建 C# 引擎」。</summary>
        string Description { get; }

        /// <summary>啟動引擎並回傳已連好的通道。</summary>
        Task<IEngineChannel> StartAsync(CancellationToken cancellation = default);
    }

    /// <summary>目前這個平台能做什麼 —— UI 與流程依此隱藏做不到的功能。</summary>
    public interface IPlatformCapabilities
    {
        /// <summary>能不能把混音灌進虛擬麥克風給別的 App(Discord / OBS)用。</summary>
        bool SupportsVirtualMicrophone { get; }

        /// <summary>是否有 YouTube 下載、神經網路分離等重量級功能(需要 Python 引擎)。</summary>
        bool SupportsHeavyMedia { get; }

        /// <summary>是不是觸控優先的手機 / 平板外型。</summary>
        bool IsMobile { get; }

        string PlatformName { get; }
    }

    public static class Platform
    {
        /// <summary>各平台專案在啟動時設定;沒設就是桌面。</summary>
        public static Func<IEngineHost>? HostFactory { get; set; }

        public static IPlatformCapabilities Capabilities { get; set; } = new DesktopCapabilities();

        public static IEngineHost CreateHost() => HostFactory?.Invoke() ?? new DesktopEngineHost();

        private sealed class DesktopCapabilities : IPlatformCapabilities
        {
            public bool SupportsVirtualMicrophone => true;
            public bool SupportsHeavyMedia => true;
            public bool IsMobile => false;
            public string PlatformName =>
                OperatingSystem.IsWindows() ? "Windows"
                : OperatingSystem.IsMacOS() ? "macOS"
                : OperatingSystem.IsLinux() ? "Linux" : "Desktop";
        }
    }
}
