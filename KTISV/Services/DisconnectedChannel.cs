using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using L = KTISV.Services.Localization;

namespace KTISV.Services
{
    /// <summary>引擎尚未啟動時的佔位通道:Post 默默丟掉,Call 丟出「尚未連線」。</summary>
    internal sealed class DisconnectedChannel : IEngineChannel
    {
        public bool IsConnected => false;

        public event Action<string, JsonElement>? EventReceived { add { } remove { } }
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public event Action<Exception>? DispatchError { add { } remove { } }

        public Task<JsonElement> CallAsync(string command, object? args = null,
                                           CancellationToken cancellation = default)
            => throw new InvalidOperationException(L.T("尚未連線到引擎。"));

        public void Post(string command, object? args = null) { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
