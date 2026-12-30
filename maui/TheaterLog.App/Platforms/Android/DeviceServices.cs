using Android.Content;
using Android.Media;
using Android.OS;
using Android.Views;
using AndroidX.Core.Content;
using AndroidX.Credentials;
using AndroidX.Credentials.Exceptions;
using Microsoft.Maui.Platform;

namespace TheaterLog.App.Services;

/// <summary>Android-specific privacy and sharing helpers.</summary>
public static class DeviceServices
{
    private static int secureScreens;
    private static MediaPlayer? wrappedMusic;

    public static bool IsTestEnvironment
    {
        get
        {
            if (DeviceInfo.Current.DeviceType == DeviceType.Virtual) return true;
            try
            {
                return Android.Provider.Settings.System.GetString(Android.App.Application.Context.ContentResolver, "firebase.test.lab") == "true";
            }
            catch (Java.Lang.SecurityException)
            {
                Android.Util.Log.Warn("TheaterLog", "Test Lab setting unavailable. New accounts will be untagged.");
                return false;
            }
        }
    }

    /// <summary>Starts the locally bundled Wrapped soundtrack in a loop.</summary>
    public static void StartWrappedMusic()
    {
        StopWrappedMusic();
        var player = MediaPlayer.Create(Android.App.Application.Context, Resource.Raw.wrapped_score)
            ?? throw new InvalidOperationException("The Wrapped soundtrack could not be loaded.");
        player.Looping = true;
        player.SetVolume(0.45f, 0.45f);
        try
        {
            player.Start();
            wrappedMusic = player;
        }
        catch
        {
            player.Release();
            throw;
        }
    }

    /// <summary>Changes the Wrapped soundtrack volume without interrupting playback.</summary>
    public static void SetWrappedMusicMuted(bool muted)
    {
        var player = wrappedMusic ?? throw new InvalidOperationException("The Wrapped soundtrack is not playing.");
        player.SetVolume(muted ? 0f : 0.45f, muted ? 0f : 0.45f);
    }

    /// <summary>Stops and releases the Wrapped soundtrack when the story closes.</summary>
    public static void StopWrappedMusic()
    {
        var player = wrappedMusic;
        wrappedMusic = null;
        if (player is null) return;
        player.Stop();
        player.Release();
    }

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
            Title = "Export TheaterLog log",
            File = new ShareFile(path, "application/json")
        });
    }

    /// <summary>True when Android's "Remove animations" accessibility setting is on.</summary>
    public static bool ReduceMotion => Android.Provider.Settings.Global.GetFloat(Android.App.Application.Context.ContentResolver,
        Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0f;

    /// <summary>Writes a PNG to the private cache and opens the Android share sheet.</summary>
    public static async Task ShareImageAsync(System.IO.Stream png, string fileName, string title)
    {
        var folder = Path.Combine(FileSystem.CacheDirectory, "images");
        Directory.CreateDirectory(folder);
        foreach (var stale in Directory.EnumerateFiles(folder)) File.Delete(stale);
        var path = Path.Combine(folder, fileName);
        await using (var file = File.Create(path)) await png.CopyToAsync(file);
        await Share.Default.RequestAsync(new ShareFileRequest { Title = title, File = new ShareFile(path, "image/png") });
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

    /// <summary>Opens the system Credential Manager so the user can save the recovery code in their password manager.</summary>
    /// <returns>True when saved, false when the user dismissed the prompt.</returns>
    public static Task<bool> SavePasswordAsync(string userName, string password)
    {
        var activity = Platform.CurrentActivity
            ?? throw new InvalidOperationException("Open TheaterLog before saving your recovery code.");
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ICredentialManager.Create(activity).CreateCredentialAsync(
            activity,
            new CreatePasswordRequest(userName, password),
            null,
            ContextCompat.GetMainExecutor(activity)!,
            new CredentialCallback(result));
        return result.Task;
    }

    private sealed class CredentialCallback(TaskCompletionSource<bool> result) : Java.Lang.Object, ICredentialManagerCallback
    {
        public void OnResult(Java.Lang.Object? response) => result.TrySetResult(true);

        public void OnError(Java.Lang.Object error)
        {
            // Kotlin exceptions arrive as erased Java.Lang.Object; rewrap the handle to get the bound exception type.
            var exception = GetObject<Java.Lang.Throwable>(error.Handle, Android.Runtime.JniHandleOwnership.DoNotTransfer);
            if (exception is CreateCredentialCancellationException) result.TrySetResult(false);
            else result.TrySetException(new InvalidOperationException(
                "Your password manager couldn't save the code. Copy it and save it manually.", exception));
        }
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
