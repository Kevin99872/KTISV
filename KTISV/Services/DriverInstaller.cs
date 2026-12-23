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
        bool SignatureRejected = false,
        bool Cancelled = false);

    /// <summary>
    /// 安裝 / 移除選用的虛擬音訊驅動。
    ///
    /// 實際工作交給 driver\install-driver.ps1(需要系統管理員權限),
    /// 這裡負責定位資料夾、以 UAC 提權執行、把結束碼翻成看得懂的訊息。
    /// </summary>
    public sealed class DriverInstaller
    {
        /// <summary>驅動資料夾;找不到時為 null。</summary>
        public string? DriverDirectory { get; private set; }

        /// <summary>資料夾裡是否已備妥驅動檔(有 .inf)。</summary>
        public bool HasDriverFiles { get; private set; }

        /// <summary>是否備妥 nefconw.exe(建立裝置節點必需)。</summary>
        public bool HasNefcon { get; private set; }

        /// <summary>腳本剛啟用測試簽章、需要重新開機(install-driver.ps1 的結束碼)。</summary>
        public const int ExitRebootRequired = 10;

        public DriverInstaller() => Refresh();

        public void Refresh()
        {
            DriverDirectory = LocateDriverDirectory();
            HasDriverFiles = DriverDirectory is not null
                && Directory.EnumerateFiles(DriverDirectory, "*.inf", SearchOption.AllDirectories).Any();
            HasNefcon = DriverDirectory is not null
                && Directory.EnumerateFiles(DriverDirectory, "nefconw.exe", SearchOption.AllDirectories).Any();
        }

        public string ScriptPath =>
            DriverDirectory is null ? "" : Path.Combine(DriverDirectory, "install-driver.ps1");

        public bool IsAvailable => DriverDirectory is not null && File.Exists(ScriptPath);

        /// <summary>
        /// 驅動檔、安裝腳本、nefconw.exe 三樣都齊了,按「安裝」才有機會成功。
        /// 少了 nefconw.exe 時腳本一定在提權之後以結束碼 6 失敗 —— 使用者白按一次 UAC。
        /// </summary>
        public bool CanInstall => OperatingSystem.IsWindows()
            && IsAvailable && HasDriverFiles && HasNefcon;

        /// <summary>安裝驅動。<paramref name="testSigning"/> 是簽章被拒時的最後手段。</summary>
        public Task<DriverInstallResult> InstallAsync(bool testSigning = false) =>
            RunScriptAsync(testSigning ? ["-TestSigning"] : []);

        public Task<DriverInstallResult> UninstallAsync() => RunScriptAsync(["-Uninstall"]);

        /// <summary>只解析 INF 印出硬體 ID —— 不需提權,用來確認檔案是否備妥。</summary>
        public Task<DriverInstallResult> ParseOnlyAsync() =>
            RunScriptAsync(["-ParseOnly"], elevate: false);

        private async Task<DriverInstallResult> RunScriptAsync(string[] extraArgs,
                                                               bool elevate = true)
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
                    L.T("找不到驅動安裝腳本。請確認 driver 資料夾存在,並依其 README 放入驅動檔。"),
                    "");
            }
            if (!HasDriverFiles)
            {
                return new DriverInstallResult(false, 4,
                    L.T("driver 資料夾裡沒有 .inf 驅動檔。請先依 driver\\README.md 下載並放入檔案。"),
                    "");
            }

            var logPath = Path.Combine(Path.GetTempPath(),
                                       $"ktisv-driver-{Guid.NewGuid():N}.log");
            try
            {
                var exitCode = await RunPowerShellAsync(extraArgs, logPath, elevate);
                var log = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "";
                return Interpret(exitCode, log, uninstall: extraArgs.Contains("-Uninstall"));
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

        private async Task<int> RunPowerShellAsync(string[] extraArgs, string logPath, bool elevate)
        {
            // UAC 提權(Verb=runas)必須 UseShellExecute=true,而那時就不能重導向
            // 標準輸出。所以讓 PowerShell 自己把所有輸出串流寫進暫存檔,事後再讀。
            //
            // 腳本若不是走自己的 exit N、而是被未處理的例外中斷,例外訊息不屬於任何
            // 輸出串流,*> 收不到 —— 它只會印在看不見的主控台上,記錄裡什麼都沒有,
            // 使用者只看到「結束碼 1」。所以包一層 try/catch 把例外寫進記錄,並明確回報 1。
            var args = string.Join(" ", extraArgs);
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

            if (elevate) info.Verb = "runas";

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

        /// <summary>把腳本的結束碼翻成使用者看得懂的說明(對應 driver\README.md)。</summary>
        private static DriverInstallResult Interpret(int exitCode, string log, bool uninstall) => exitCode switch
        {
            0 when uninstall => new DriverInstallResult(true, 0,
                L.T("驅動已移除。建議重新開機讓變更完全生效。"), log),

            0 => new DriverInstallResult(true, 0,
                L.T("驅動安裝完成。KTISV 會重新掃描裝置;Discord 的輸入請選「Virtual Mic」。"), log),

            2 => new DriverInstallResult(false, 2,
                L.T("需要系統管理員權限才能安裝驅動。"), log),

            3 or 4 => new DriverInstallResult(false, exitCode,
                L.T("driver 資料夾裡沒有驅動檔。請依 driver\\README.md 下載並放入。"), log),

            5 => new DriverInstallResult(false, 5,
                L.T("無法從 INF 解析硬體 ID。這個驅動的格式可能不受支援。"), log),

            6 => new DriverInstallResult(false, 6,
                L.T("缺少 nefconw.exe。虛擬裝置沒有實體硬體可觸發安裝,需要它建立裝置節點。"), log),

            7 => new DriverInstallResult(false, 7,
                L.T("驅動安裝被拒絕,通常是簽章問題。這個開源驅動的憑證不是 Microsoft 核心驅動認證,在開啟 Secure Boot 的系統上可能無法載入。建議改用 VB-CABLE。"),
                log, SignatureRejected: true),

            8 => new DriverInstallResult(false, 8,
                L.T("建立裝置節點失敗。"), log),

            9 => new DriverInstallResult(false, 9,
                L.T("裝置已建立但無法正常啟動,通常是簽章未被系統接受。建議改用 VB-CABLE。"),
                log, SignatureRejected: true),

            ExitRebootRequired => new DriverInstallResult(false, exitCode,
                L.T("測試簽章已啟用,請重新開機後再安裝一次驅動。"), log),

            11 => new DriverInstallResult(false, 11,
                L.T("無法啟用測試簽章模式(Secure Boot 開啟時 Windows 會拒絕)。建議改用 VB-CABLE。"), log),

            _ when uninstall => new DriverInstallResult(false, exitCode,
                L.F("驅動移除失敗(結束碼 {0})。詳見記錄。", exitCode), log),

            _ => new DriverInstallResult(false, exitCode,
                L.F("驅動安裝失敗(結束碼 {0})。詳見記錄。", exitCode), log),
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
