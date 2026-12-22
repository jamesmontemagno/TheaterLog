using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using Microsoft.Maui.Platform;
using TheaterLog.App.Design;
using TheaterLog.App.Services;

namespace TheaterLog.App;

[Activity(Name = "com.refractored.theaterlog.MainActivity", Theme = "@style/Maui.SplashTheme", MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
        ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "https", DataHost = "theaterlog.app", DataPath = "/join/", AutoVerify = true)]
public class MainActivity : MauiAppCompatActivity
{
    private FrameLayout? privacyCover;
    private string? pendingLaunchInvite;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
#if DEBUG
        // adb shell am start -n com.refractored.theaterlog/com.refractored.theaterlog.MainActivity --ez demo true
        if (Intent?.GetBooleanExtra("demo", false) == true) AppConfig.DemoRequested = true;
#endif
        base.OnCreate(savedInstanceState);
        if (savedInstanceState is null) OpenCircleFromNotification(Intent);
        if (savedInstanceState is null && (Intent?.Flags & ActivityFlags.LaunchedFromHistory) == 0)
            CaptureCircleInvite(Intent);
        // Diary entries, reviews and codes stay out of the recents thumbnail, matching the iOS privacy screen.
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) SetRecentsScreenshotEnabled(false);
    }

    protected override void OnPause()
    {
        base.OnPause();
        if (OperatingSystem.IsAndroidVersionAtLeast(33) || Window?.DecorView is not ViewGroup decor) return;
        // Best effort on older Android: cover content before the recents snapshot is taken.
        privacyCover ??= new FrameLayout(this) { ContentDescription = "TheaterLog privacy screen" };
        privacyCover.SetBackgroundColor(Palette.Canvas.ToPlatform());
        if (privacyCover.Parent is null)
            decor.AddView(privacyCover, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenCircleFromNotification(intent);
        CaptureCircleInvite(intent);
    }

    private void CaptureCircleInvite(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView || intent.DataString is not { } link) return;
        pendingLaunchInvite = link;
        intent.SetAction(null);
        intent.SetData(null);
        DeliverCircleInvite();
    }

    private void DeliverCircleInvite()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (pendingLaunchInvite is not { } link || IPlatformApplication.Current is not { } platform) return;
            pendingLaunchInvite = null;
            platform.Services.GetRequiredService<AppNavigator>().InviteTapped(link);
        });
    }

    private static void OpenCircleFromNotification(Intent? intent)
    {
        if (intent?.GetStringExtra("kind") is not ("log" or "wishlist" or "reply" or "reaction")) return;
        var membershipId = intent.GetStringExtra("membershipId");
        intent.RemoveExtra("kind");
        intent.RemoveExtra("membershipId");
        if (string.IsNullOrWhiteSpace(membershipId)) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            IPlatformApplication.Current?.Services.GetRequiredService<AppNavigator>().NotificationTapped(membershipId);
        });
    }

    protected override void OnResume()
    {
        base.OnResume();
        DeliverCircleInvite();
        if (privacyCover?.Parent is ViewGroup parent) parent.RemoveView(privacyCover);
    }

    public override async void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        if (IPlatformApplication.Current is { } platform)
            await platform.Services.GetRequiredService<AppNavigator>().RefreshSystemThemeAsync();
    }
}
