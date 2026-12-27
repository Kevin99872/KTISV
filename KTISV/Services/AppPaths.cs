using System;
using System.IO;

namespace KTISV.Services
{
    /// <summary>
    /// 設定檔與資料的存放位置。跟 Python 引擎的 paths.py 用同一套規則,
    /// 這樣前端與引擎的檔案會落在同一個資料夾。
    ///
    ///   Windows  %LOCALAPPDATA%\KTISV
    ///   macOS    ~/Library/Application Support/KTISV
    ///   Linux    $XDG_DATA_HOME/KTISV(沒設就是 ~/.local/share/KTISV)
    /// </summary>
    public static class AppPaths
    {
        public const string AppName = "KTISV";

        public static string DataDirectory
        {
            get
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string dir;
                // 和引擎的 paths.py 同一個變數,兩邊才會一起換位置
                if (Environment.GetEnvironmentVariable("KTISV_DATA_DIR") is { Length: > 0 } custom)
                {
                    dir = custom;
                }
                else if (OperatingSystem.IsWindows())
                {
                    dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        AppName);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    dir = Path.Combine(home, "Library", "Application Support", AppName);
                }
                else
                {
                    var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                    if (string.IsNullOrWhiteSpace(dataHome))
                        dataHome = Path.Combine(home, ".local", "share");
                    dir = Path.Combine(dataHome, AppName);
                }
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }
}
