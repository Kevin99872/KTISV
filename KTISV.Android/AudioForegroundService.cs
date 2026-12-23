using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using L = KTISV.Services.Localization;

namespace KTISV.Android
{
    /// <summary>
    /// 串流期間的前景服務。沒有它,App 切到背景後系統給的麥克風資料全是靜音(Android 9 起),
    /// 行程也可能被回收。服務本身不做事,音訊仍由 <see cref="AndroidAudioBackend"/> 的執行緒處理。
    /// </summary>
    [Service(Name = "com.ktisv.app.AudioForegroundService", Exported = false,
             ForegroundServiceType = ForegroundService.TypeMicrophone | ForegroundService.TypeMediaPlayback)]
    public sealed class AudioForegroundService : Service
    {
        private const string ChannelId = "ktisv.audio";
        private const int NotificationId = 1;

        /// <summary>
        /// 只會在使用者按「啟動音訊」時呼叫,App 一定在前景,用 StartService 就夠了;
        /// StartForegroundService 反而有「服務還沒起來就被停掉 → 整個 App 被系統殺掉」的競態。
        /// </summary>
        public static void Start(Context context)
        {
            try
            {
                context.StartService(new Intent(context, typeof(AudioForegroundService)));
            }
            catch (Java.Lang.Exception ex)
            {
                // 剛按完就切走的極端情況:音訊照跑,只是沒有背景保護
                global::Android.Util.Log.Warn("KTISV", $"前景服務無法啟動: {ex.Message}");
            }
        }

        public static void Stop(Context context)
            => context.StopService(new Intent(context, typeof(AudioForegroundService)));

        public override IBinder? OnBind(Intent? intent) => null;

        public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
        {
            try
            {
                var notification = BuildNotification();
                if (OperatingSystem.IsAndroidVersionAtLeast(30))
                    StartForeground(NotificationId, notification,
                                    ForegroundService.TypeMicrophone | ForegroundService.TypeMediaPlayback);
                else if (OperatingSystem.IsAndroidVersionAtLeast(29))
                    StartForeground(NotificationId, notification, ForegroundService.TypeMediaPlayback);
                else
                    StartForeground(NotificationId, notification);
            }
            catch (Java.Lang.Exception ex)
            {
                global::Android.Util.Log.Warn("KTISV", $"前景服務被拒: {ex.Message}");
                StopSelf();
            }
            // 被系統殺掉後不要自己重開:沒有畫面、也沒有音訊可保護
            return StartCommandResult.NotSticky;
        }

        /// <summary>使用者從最近使用清單滑掉 App:麥克風要跟著關,不能在看不到畫面時繼續收音。</summary>
        public override void OnTaskRemoved(Intent? rootIntent)
        {
            AndroidAudioBackend.Active?.Stop();
            StopSelf();
            base.OnTaskRemoved(rootIntent);
        }

        private Notification BuildNotification()
        {
            Notification.Builder builder;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var manager = (NotificationManager)GetSystemService(NotificationService)!;
                manager.CreateNotificationChannel(
                    new NotificationChannel(ChannelId, L.T("音訊執行中"), NotificationImportance.Low));
                builder = new Notification.Builder(this, ChannelId);
            }
            else
            {
#pragma warning disable CA1422 // Android 7.x 沒有通知頻道
                builder = new Notification.Builder(this);
#pragma warning restore CA1422
            }

            var open = new Intent(this, typeof(MainActivity));
            open.SetFlags(ActivityFlags.SingleTop);
            builder.SetContentTitle("KTISV")!
                .SetContentText(L.T("麥克風使用中,點一下回到 KTISV"))!
                .SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)!
                .SetContentIntent(PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable))!
                .SetOngoing(true);
            // Android 12 起前景服務通知預設延後 10 秒才顯示;麥克風開著就該立刻看得到
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
                builder.SetForegroundServiceBehavior((int)NotificationForegroundService.Immediate);
            return builder.Build()!;
        }
    }
}
