using Microsoft.Maui.Handlers;
using TheaterLog.App.Design;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

// Compiled only with -p:TheaterLogCompileCheck=true: stand-ins for Platforms/Android so the shared app code type-checks
// against plain net10.0 without the Android SDK. Keep signatures in sync with the Android implementations.

public static class DeviceServices
{
    public static bool IsTestEnvironment => false;
    public static Task ShareExportAsync(string json) => throw new PlatformNotSupportedException();
    public static void StartWrappedMusic() => throw new PlatformNotSupportedException();
    public static void SetWrappedMusicMuted(bool muted) => throw new PlatformNotSupportedException();
    public static void StopWrappedMusic() => throw new PlatformNotSupportedException();
    public static bool ReduceMotion => false;
    public static Task ShareImageAsync(Stream png, string fileName, string title) => throw new PlatformNotSupportedException();
    public static IDisposable ProtectScreen() => throw new PlatformNotSupportedException();
    public static bool CopySensitive(string label, string text) => throw new PlatformNotSupportedException();
    public static Task<bool> SavePasswordAsync(string userName, string password) => throw new PlatformNotSupportedException();
}

public sealed class CircleSectionsHandler() : ViewHandler<CircleSections, object>(ViewMapper)
{
    protected override object CreatePlatformView() => throw new PlatformNotSupportedException();
}

public static class TextInputs
{
    public static MauiAppBuilder UseBorderlessTextInputs(this MauiAppBuilder builder) => builder;
}

public static class ImageViews
{
    public static MauiAppBuilder UsePlainImageViews(this MauiAppBuilder builder) => builder;
}

public sealed class PushPlatform : IPushPlatform
{
    public string Platform => "fcmV1";
    public bool IsConfigured => false;
    public Task<bool> HasPermissionAsync() => throw new PlatformNotSupportedException();
    public Task<string> TokenAsync(bool requestPermission) => throw new PlatformNotSupportedException();
    public Task StopAsync() => throw new PlatformNotSupportedException();
}
