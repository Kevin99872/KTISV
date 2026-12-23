using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KTISV.Native.Audio;
using KTISV.Native.Engine;

namespace KTISV.Services
{
    /// <summary>
    /// 手機版:引擎就在同一個行程裡(C# 寫的 KTISV.Native),不需要 Python、也沒有 TCP。
    /// 各平台專案提供 <see cref="IAudioBackend"/> 與 <see cref="IMediaDecoder"/>。
    /// </summary>
    public sealed class NativeEngineHost(IAudioBackend backend, IMediaDecoder? decoder) : IEngineHost
    {
        private NativeEngineChannel? _channel;

        public event Action<string>? DiagnosticReceived;

        public string EngineVersion => NativeSession.Version;
        public string Description => Localization.T("內建 C# 引擎");

        public Task<IEngineChannel> StartAsync(CancellationToken cancellation = default)
        {
            _channel = new NativeEngineChannel(backend, decoder, AppPaths.DataDirectory);
            DiagnosticReceived?.Invoke(Localization.F("{0}: 行程內引擎已啟動", Platform.Capabilities.PlatformName));
            return Task.FromResult<IEngineChannel>(_channel);
        }

        public void Dispose() => _channel?.Dispose();
    }

    /// <summary>把行程內的 <see cref="NativeSession"/> 包成 ViewModel 認得的 JSON 通道。</summary>
    internal sealed class NativeEngineChannel : IEngineChannel, IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private readonly NativeSession _session;

        public NativeEngineChannel(IAudioBackend backend, IMediaDecoder? decoder, string dataDirectory)
        {
            _session = new NativeSession(backend, decoder, dataDirectory, (name, data) =>
            {
                var element = data is null
                    ? default
                    : JsonSerializer.SerializeToElement(data, JsonOptions);
                try { EventReceived?.Invoke(name, element); }
                catch (Exception ex) { DispatchError?.Invoke(ex); }
            });
            IsConnected = true;
        }

        public bool IsConnected { get; private set; }

        public event Action<string, JsonElement>? EventReceived;
        /// <summary>引擎在同一個行程裡,沒有「斷線」這回事;介面要求有這個事件,訂閱了也不會觸發。</summary>
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public event Action<Exception>? DispatchError;

        public async Task<JsonElement> CallAsync(string command, object? args = null,
                                                 CancellationToken cancellation = default)
        {
            var element = JsonSerializer.SerializeToElement(args ?? new { }, JsonOptions);
            try
            {
                var result = command is "engine_start" or "engine_restart"
                    ? await Task.Run(() => _session.HandleAsync(command, element), cancellation)
                    : await _session.HandleAsync(command, element);
                return result is null
                    ? default
                    : JsonSerializer.SerializeToElement(result, JsonOptions);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                throw new EngineCommandException(command, Localization.FromEngine(ex.Message));
            }
        }

        /// <summary>同步直接執行:呼叫順序就是生效順序,推桿不會互相超車。</summary>
        public void Post(string command, object? args = null)
        {
            try
            {
                var element = JsonSerializer.SerializeToElement(args ?? new { }, JsonOptions);
                _ = _session.HandleAsync(command, element);
            }
            catch (Exception) { /* 與桌面版一致:掉一次推桿更新不值得打擾使用者 */ }
        }

        public void Dispose()
        {
            if (!IsConnected) return;
            IsConnected = false;
            _session.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
