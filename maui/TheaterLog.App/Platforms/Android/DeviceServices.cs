using Android.Content;
using Android.OS;
using Android.Views;
using Microsoft.Maui.Platform;

namespace TheaterLog.App.Services;

/// <summary>Android-specific privacy and sharing helpers.</summary>
public static class DeviceServices
{
    private static int secureScreens;

    /// <summary>Writes the diary export to the private cache and opens the Android share sheet.</summary>
    public static async Task ShareExportAsync(string json)
    {
        var folder = Path.Combine(FileSystem.CacheDirectory, "exports");
        Directory.CreateDirectory(folder);
        foreach (var stale in Directory.EnumerateFiles(folder)) File.Delete(stale);
        var path = Path.Combine(folder, $"theaterlog-diary-{DateTime.Now:yyyy-MM-dd}.json");
        await File.WriteAllTextAsync(path, json);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Export TheaterLog diary",
            File = new ShareFile(path, "application/json")
        });
    }

    /// <summary>
    /// Blocks screenshots, screen recording and the recents thumbnail while a secret is visible. Nested callers are
    /// reference-counted; dispose the result when the secret is hidden.
    /// </summary>
    public static IDisposable ProtectScreen()
    {
        if (Interlocked.Increment(ref secureScreens) == 1) SetSecure(true);
        return new Releaser();
    }

    /// <summary>Copies a secret and marks it sensitive so Android 13+ hides it from clipboard previews.</summary>
    /// <returns>True when the system shows its own copy confirmation.</returns>
    public static bool CopySensitive(string label, string text)
    {
        var context = Android.App.Application.Context;
        if (context.GetSystemService(Context.ClipboardService) is not ClipboardManager clipboard)
            throw new InvalidOperationException("The clipboard is unavailable. Save your recovery code in a password manager before continuing.");
        var clip = ClipData.NewPlainText(label, text);
        if (clip is null)
            throw new InvalidOperationException("The recovery code could not be copied. Save it in a password manager before continuing.");
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var extras = new PersistableBundle();
            extras.PutBoolean(ClipDescription.ExtraIsSensitive, true);
            clip.Description!.Extras = extras;
        }
        clipboard.PrimaryClip = clip;
        return OperatingSystem.IsAndroidVersionAtLeast(33);
    }

    private static void SetSecure(bool secure) => MainThread.BeginInvokeOnMainThread(() =>
    {
        var window = Platform.CurrentActivity?.Window;
        if (window is null) return;
        if (secure) window.AddFlags(WindowManagerFlags.Secure);
        else window.ClearFlags(WindowManagerFlags.Secure);
    });

    private sealed class Releaser : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0 && Interlocked.Decrement(ref secureScreens) == 0) SetSecure(false);
        }
    }
}
