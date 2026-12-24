using System;
using System.IO;

namespace KTISV.Services
{
    /// <summary>
    /// 取代 KTISV/Services/AppPaths.cs:設定一律落在這次錄影專用的暫存資料夾,
    /// 碰不到使用者真正的 %LOCALAPPDATA%\KTISV。沒先指定就直接失敗。
    /// </summary>
    public static class AppPaths
    {
        public const string AppName = "KTISV";

        private static string? _root;

        public static void UseTemporary(string root)
        {
            Directory.CreateDirectory(root);
            _root = root;
        }

        public static string DataDirectory =>
            _root ?? throw new InvalidOperationException("錄影前必須先呼叫 AppPaths.UseTemporary");
    }
}
