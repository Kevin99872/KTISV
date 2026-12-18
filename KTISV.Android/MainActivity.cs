using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using KTISV.Services;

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
              ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
                                   | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
                                   | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : AvaloniaMainActivity
    {
        private const int RecordAudioRequest = 1001;

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != Permission.Granted)
                RequestPermissions([global::Android.Manifest.Permission.RecordAudio], RecordAudioRequest);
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
