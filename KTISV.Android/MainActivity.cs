using System;
using System.Collections.Generic;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using KTISV.Services;
using KTISV.Views;

namespace KTISV.Android
{
    /// <summary>
    /// Avalonia 12 的 Android 進入點拆成兩塊:Application 負責建立 AppBuilder,
    /// Activity 只是畫面容器。引擎(音訊後端 + 解碼器)要在 Application 建立時註冊,
    /// 因為 Avalonia 一啟動就會建 ViewModel,而 ViewModel 一建立就向 Platform 要引擎。
    /// </summary>
    [Application]
    public class KtisvApplication(nint handle, JniHandleOwnership transfer)
        : AvaloniaAndroidApplication<App>(handle, transfer)
    {
        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            Platform.Capabilities = new AndroidCapabilities();
            Platform.HostFactory = () => new NativeEngineHost(
                new AndroidAudioBackend(), new AndroidMediaDecoder(Context!));
            return base.CustomizeAppBuilder(builder).WithInterFont();
        }
    }

    [Activity(Label = "KTISV", Theme = "@style/MyTheme.NoActionBar", MainLauncher = true,
              // 通知點下去要回到同一個畫面,不能疊出第二個(引擎與 View 只有一份)
              LaunchMode = LaunchMode.SingleTask,
              ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
                                   | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
                                   | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : AvaloniaMainActivity
    {
        private const int PermissionRequest = 1001;
        private const string Mic = global::Android.Manifest.Permission.RecordAudio;
        private const string DeniedNotice = "沒有麥克風權限,無法唱歌。請允許 KTISV 使用麥克風。";
        private const string BlockedNotice = "麥克風權限已被封鎖。請到系統設定的「權限」開啟麥克風,再回到這裡。";

        private static MainActivity? _current;
        private static bool _asked;     // 這次行程裡問過了沒:沒問過時 rationale 為 false 不代表被封鎖

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            _current = this;
            // 只在第一次建立時主動問;畫面重建不重複跳視窗
            if (savedInstanceState is null && !HasMicPermission) Request();
        }

        protected override void OnResume()
        {
            base.OnResume();
            _current = this;
            if (HasMicPermission)
            {
                // 可能剛從系統設定開完權限回來
                MobileNotices.Clear(DeniedNotice);
                MobileNotices.Clear(BlockedNotice);
            }
            AndroidAudioBackend.Active?.OnForeground();
        }

        protected override void OnDestroy()
        {
            if (_current == this) _current = null;
            base.OnDestroy();
        }

        private bool HasMicPermission => CheckSelfPermission(Mic) == Permission.Granted;

        private void Request()
        {
            var permissions = new List<string> { Mic };
            // Android 13 起通知要另外問。拒絕不影響唱歌,只是背景時看不到那則通知
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                permissions.Add(global::Android.Manifest.Permission.PostNotifications);
            RequestPermissions([.. permissions], PermissionRequest);
        }

        public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
                                                        [GeneratedEnum] Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
            // 空陣列 = 對話框被系統打斷,不算使用者拒絕
            if (requestCode != PermissionRequest || grantResults.Length == 0) return;
            _asked = true;
            if (HasMicPermission) MobileNotices.Clear();
            else ShowPermissionNotice();
        }

        /// <summary>
        /// 在主畫面顯示「沒有麥克風權限」與重試按鈕。系統還肯跳視窗時按鈕重新詢問;
        /// 勾了「不要再問」(或拒絕兩次)之後詢問會直接失敗,只能帶使用者去系統設定。
        /// </summary>
        public static void ShowPermissionNotice()
        {
            var activity = _current;
            var blocked = activity is not null && _asked && !activity.ShouldShowRequestPermissionRationale(Mic);
            MobileNotices.Show(blocked
                ? new MobileNotice(BlockedNotice, "開啟系統設定", OpenSettings)
                : new MobileNotice(DeniedNotice, "允許麥克風", () => _current?.Request()));
        }

        private static void OpenSettings()
        {
            if (_current is not { } activity) return;
            var intent = new Intent(global::Android.Provider.Settings.ActionApplicationDetailsSettings,
                                    global::Android.Net.Uri.FromParts("package", activity.PackageName, null));
            activity.StartActivity(intent);
        }
    }

    internal sealed class AndroidCapabilities : IPlatformCapabilities
    {
        public bool SupportsVirtualMicrophone => false;
        public bool SupportsHeavyMedia => false;
        public bool IsMobile => true;
        public string PlatformName => "Android";
    }
}
