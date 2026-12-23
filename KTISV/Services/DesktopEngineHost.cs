using System;
using System.Threading;
using System.Threading.Tasks;
using L = KTISV.Services.Localization;

namespace KTISV.Services
{
    /// <summary>桌面版:拉起 Python 引擎子行程,再用 TCP 連上去。</summary>
    public sealed class DesktopEngineHost : IEngineHost
    {
        private readonly EngineProcess _process = new();

        public event Action<string>? DiagnosticReceived
        {
            add => _process.DiagnosticReceived += value;
            remove => _process.DiagnosticReceived -= value;
        }

        public string EngineVersion => _process.EngineVersion;

        public string Description =>
            L.F("埠 {0},Python: {1}", _process.Port, _process.PythonPath);

        public async Task<IEngineChannel> StartAsync(CancellationToken cancellation = default)
        {
            await _process.StartAsync(cancellation);
            var client = new EngineClient();
            try
            {
                await client.ConnectAsync(_process.Port, _process.Token, cancellation);
            }
            catch
            {
                await client.DisposeAsync();
                throw;
            }
            return client;
        }

        public void Dispose() => _process.Dispose();
    }
}
