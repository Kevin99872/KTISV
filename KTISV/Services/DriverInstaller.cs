using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using L = KTISV.Services.Localization;

namespace KTISV.Services
{
    /// <summary>驅動安裝的結果。</summary>
    public sealed record DriverInstallResult(
        bool Success,
        int ExitCode,
        string Message,
        string Log,
        bool Cancelled = false);

    /// <summary>
    /// 安裝 / 移除虛擬麥克風元件(usbip-win2,Microsoft 簽章的虛擬 USB 控制器)。
    ///
    /// 實際工作交給 driver\install-driver.ps1(需要系統管理員權限),
    /// 這裡負責定位資料夾、以 UAC 提權執行、把結束碼翻成看得懂的訊息。
    /// 裝好之後麥克風由引擎自己接上,不再需要管理員。
    /// </summary>
    public sealed class DriverInstaller
    {
        /// <summary>驅動資料夾;找不到時為 null。</summary>
        public string? DriverDirectory { get; private set; }

        /// <summary>資料夾裡有沒有元件安裝檔(跑過 fetch-driver.ps1 才會有)。</summary>
        public bool HasSetup { get; private set; }

        /// <summary>裝好了,但要重新開機才能用(install-driver.ps1 的結束碼)。</summary>
        public const int ExitRebootRequired = 10;

        public DriverInstaller() => Refresh();

        public void Refresh()
        {
            DriverDirectory = LocateDriverDirectory();
            HasSetup = DriverDirectory is not null
                && Directory.EnumerateFiles(DriverDirectory, "USBip-*-x64.exe").Any();
        }

        public string ScriptPath =>
            DriverDirectory is null ? "" : Path.Combine(DriverDirectory, "install-driver.ps1");

        public bool IsAvailable => DriverDirectory is not null && File.Exists(ScriptPath);

        public bool CanInstall => OperatingSystem.IsWindows() && IsAvailable && HasSetup;

        public Task<DriverInstallResult> InstallAsync() => RunScriptAsync(uninstall: false);

        public Task<DriverInstallResult> UninstallAsync() => RunScriptAsync(uninstall: true);

        private async Task<DriverInstallResult> RunScriptAsync(bool uninstall)
        {
            if (!OperatingSystem.IsWindows())
            {
                // Linux 的虛擬裝置由引擎在執行時建立,macOS 請安裝 BlackHole ——
                // 都沒有「驅動安裝腳本」這回事。
                return new DriverInstallResult(false, -4,
                    L.T("這個平台不使用驅動安裝腳本。"), "");
            }
            if (!IsAvailable)
            {
                return new DriverInstallResult(false, -1,
                    L.T("找不到安裝腳本。請重新安裝 KTISV。"),
                    "");
            }
            if (!uninstall && !HasSetup)
                return new DriverInstallResult(false, 3, L.T("這個版本沒有附虛擬麥克風元件。"), "");

            var logPath = Path.Combine(Path.GetTempPath(),
                                       $"ktisv-driver-{Guid.NewGuid():N}.log");
            try
            {
                var exitCode = await RunPowerShellAsync(uninstall, logPath);
                var log = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "";
                return Interpret(exitCode, log, uninstall);
            }
            catch (OperationCanceledException)
            {
                return new DriverInstallResult(false, -2, L.T("已取消(使用者未同意提權)。"), "",
                                               Cancelled: true);
            }
            catch (Exception ex)
            {
                return new DriverInstallResult(false, -3, L.F("執行安裝腳本失敗:{0}", ex.Message), "");
            }
            finally
            {
                try { if (File.Exists(logPath)) File.Delete(logPath); }
                catch (IOException) { /* 暫存檔刪不掉無所謂 */ }
            }
        }

        private async Task<int> RunPowerShellAsync(bool uninstall, string logPath)
        {
            // UAC 提權(Verb=runas)必須 UseShellExecute=true,而那時就不能重導向
            // 標準輸出。所以讓 PowerShell 自己把所有輸出串流寫進暫存檔,事後再讀。
            //
            // 腳本若不是走自己的 exit N、而是被未處理的例外中斷,例外訊息不屬於任何
            // 輸出串流,*> 收不到 —— 它只會印在看不見的主控台上,記錄裡什麼都沒有,
            // 使用者只看到「結束碼 1」。所以包一層 try/catch 把例外寫進記錄,並明確回報 1。
            var args = uninstall ? "-Uninstall" : "";
            var log = Quote(logPath);
            var command =
                "$code = 1; " +
                $"try {{ & {Quote(ScriptPath)} -DriverPath {Quote(DriverDirectory!)} {args} *> {log}; " +
                "$code = $LASTEXITCODE } " +
                $"catch {{ $_ | Out-File -Append -FilePath {log}; $code = 1 }}; " +
                "exit $code";

            var info = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add(command);

            info.Verb = "runas";

            if (OperatingSystem.IsIOS()) throw new PlatformNotSupportedException();   // 手機上沒有虛擬音效卡可裝

            Process? started;
            try
            {
                started = Process.Start(info);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                // 使用者在 UAC 對話框按了「否」。ShellExecute 在這種情況是丟
                // ERROR_CANCELLED,不是回傳 null —— 只看 null 的話,取消會被當成
                // 「執行安裝腳本失敗」顯示成錯誤。
                throw new OperationCanceledException(L.T("使用者未同意提權"), ex);
            }
            if (started is null) throw new OperationCanceledException();

            // 直接等它結束。原本在 Exited 事件裡 Dispose,和下面 HasExited 的檢查
            // 會互搶:事件先跑完的話,這裡就是在碰一個已經 Dispose 的物件。
            using var process = started;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }

        /// <summary>Win32 ERROR_CANCELLED:使用者取消了 UAC 提權。</summary>
        private const int ErrorCancelled = 1223;

        /// <summary>PowerShell 單引號字串:內部的單引號要成對加倍。</summary>
        private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

        /// <summary>把腳本的結束碼翻成使用者看得懂的說明(對應 install-driver.ps1 開頭的說明)。</summary>
        private static DriverInstallResult Interpret(int exitCode, string log, bool uninstall) => exitCode switch
        {
            0 when uninstall => new DriverInstallResult(true, 0,
                L.T("已移除虛擬麥克風元件。建議重新開機讓變更完全生效。"), log),

            _ when uninstall => new DriverInstallResult(false, exitCode,
                L.F("移除失敗(結束碼 {0})。詳見記錄。", exitCode), log),

            0 => new DriverInstallResult(true, 0, L.T("元件安裝完成。"), log),

            2 => new DriverInstallResult(false, 2,
                L.T("需要系統管理員權限才能安裝。"), log),

            3 or 4 => new DriverInstallResult(false, exitCode,
                L.T("元件安裝檔不見了或內容不對。請重新安裝 KTISV,或改用 VB-CABLE。"), log),

            9 => new DriverInstallResult(false, 9,
                L.T("元件裝好了,但沒有啟動。請重新開機再試一次;仍然不行就改用 VB-CABLE。"), log),

            ExitRebootRequired => new DriverInstallResult(false, exitCode,
                L.T("裝好了。請重新開機,之後開啟 KTISV 就會自動接上。"), log),

            12 => new DriverInstallResult(false, 12,
                L.T("需要 64 位元的 Windows 10(1903)以上。請改用 VB-CABLE。"), log),

            _ => new DriverInstallResult(false, exitCode,
                L.F("安裝失敗(結束碼 {0})。詳見記錄。", exitCode), log),
        };

        /// <summary>往上找 driver 資料夾:發佈版在 exe 旁邊,開發樹在方案根目錄。</summary>
        private static string? LocateDriverDirectory()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "driver");
                if (File.Exists(Path.Combine(candidate, "install-driver.ps1")))
                    return candidate;
            }
            return null;
        }
    }
}
