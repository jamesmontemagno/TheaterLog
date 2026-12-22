using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Firebase;
using Firebase.Messaging;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

public sealed class PushPlatform : IPushPlatform
{
    public string Platform => "fcmV1";
    public bool IsConfigured => FirebaseOptions.FromResource(Android.App.Application.Context) is not null;

    public Task<bool> HasPermissionAsync()
    {
        var context = Android.App.Application.Context;
        var manager = context.GetSystemService(Context.NotificationService) as NotificationManager;
        var granted = !OperatingSystem.IsAndroidVersionAtLeast(33) ||
            context.CheckSelfPermission(Manifest.Permission.PostNotifications) == Permission.Granted;
        return Task.FromResult(granted && manager?.AreNotificationsEnabled() == true &&
            manager.GetNotificationChannel("circle_activity")?.Importance != NotificationImportance.None);
    }

    public async Task<string> TokenAsync(bool requestPermission)
    {
        if (AppConfig.IsDemo) throw new InvalidOperationException("Notifications are unavailable in demo mode.");
        var context = Android.App.Application.Context;
        if (FirebaseApp.InitializeApp(context) is null)
            throw new InvalidOperationException("This build has no Firebase configuration for notifications.");
        if (requestPermission && OperatingSystem.IsAndroidVersionAtLeast(33) &&
            await Permissions.RequestAsync<NotificationPermission>() != PermissionStatus.Granted)
            throw new InvalidOperationException("Allow notifications in Android Settings before enabling circle alerts.");
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            throw new InvalidOperationException("Android notification services are unavailable.");
        manager.CreateNotificationChannel(new NotificationChannel("circle_activity", "Circle activity", NotificationImportance.Default)
        {
            Description = "Movie logs, wishlist additions, and replies from your circle"
        });
        if (!await HasPermissionAsync())
            throw new InvalidOperationException("Enable TheaterLog's Circle activity channel in Android Settings.");
        // Explicit token requests work with auto-init off; demo/startup never generates a token automatically.
        FirebaseMessaging.Instance.AutoInitEnabled = false;
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        FirebaseMessaging.Instance.GetToken().AddOnCompleteListener(new TokenListener(completion));
        return await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public Task StopAsync()
    {
        if (!AppConfig.IsDemo && FirebaseApp.GetApps(Android.App.Application.Context).Count > 0)
            FirebaseMessaging.Instance.AutoInitEnabled = false;
        return Task.CompletedTask;
    }

    private sealed class TokenListener(TaskCompletionSource<string> completion) : Java.Lang.Object, Android.Gms.Tasks.IOnCompleteListener
    {
        public void OnComplete(Android.Gms.Tasks.Task task)
        {
            var token = task.IsSuccessful ? task.Result?.ToString() : null;
            if (string.IsNullOrEmpty(token))
                completion.TrySetException(new InvalidOperationException("Firebase could not register this device. Reconnect and retry."));
            else completion.TrySetResult(token);
        }
    }

    public sealed class NotificationPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(33) ? [(Manifest.Permission.PostNotifications, true)] : [];
    }
}

[Service(Name = "com.refractored.theaterlog.CircleMessagingService", Exported = false)]
[IntentFilter(["com.google.firebase.MESSAGING_EVENT"])]
public sealed class CircleMessagingService : FirebaseMessagingService
{
    public override void OnMessageReceived(RemoteMessage message)
    {
        var data = message.Data;
        if (!data.TryGetValue("kind", out var kind)) return;
        var alert = message.GetNotification();
        if (kind is not ("log" or "wishlist" or "reply" or "reaction") ||
            alert is null ||
            GetSystemService(Context.NotificationService) is not NotificationManager manager)
            return;

        var eventId = data.TryGetValue("eventId", out var id) ? id : message.MessageId ?? Guid.NewGuid().ToString("N");
        var notificationId = eventId.GetHashCode();
        var openCircle = new Intent(this, typeof(MainActivity));
        openCircle.SetAction(eventId);
        openCircle.PutExtra("kind", kind);
        if (data.TryGetValue("membershipId", out var recipient)) openCircle.PutExtra("membershipId", recipient);
        var tap = PendingIntent.GetActivity(this, notificationId, openCircle,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, "circle_activity")
            .SetContentTitle(alert.Title ?? "TheaterLog")
            .SetContentText(alert.Body ?? "")
            .SetSmallIcon(Resource.Drawable.ic_stat_ticket)
            .SetContentIntent(tap)
            .SetAutoCancel(true)
            .Build();
        manager.Notify(notificationId, notification);
    }
}
