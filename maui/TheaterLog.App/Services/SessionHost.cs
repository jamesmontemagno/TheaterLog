using Microsoft.Extensions.Logging;
using System.Text.Json;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

public enum StartResult { Ready, InvalidEndpoint, StorageFailure }

/// <summary>
/// Owns the single <see cref="ClientSession"/> for the process: opens it once, forwards connectivity, and republishes
/// state changes on the main thread, coalesced so a burst of background commits renders once.
/// </summary>
public sealed class SessionHost(ILogger<SessionHost> logger)
{
    private readonly object gate = new();
    private Task<StartResult>? start;
    private ClientSession? session;
    private int dispatchQueued;
    private PushCoordinator? notifications;
    private string? notificationScope;
    private DateTimeOffset? notificationSync;
    internal CircleWrappedCache WrappedCache { get; } = new();
    public PushCoordinator Notifications => notifications ?? throw new InvalidOperationException("Notifications have not initialized.");

    /// <summary>Raised on the main thread with the latest committed state.</summary>
    public event Action<SessionState>? Changed;

    public ClientSession Session => session ?? throw new InvalidOperationException("The session has not started.");

    public SessionState State => session?.State ?? SessionState.Empty;

    public bool IsDemo => session?.IsDemo ?? AppConfig.IsDemo;

    internal async Task<PushUiState?> CheckPushIntroAsync(bool hasSeen, CancellationToken cancellation)
    {
        try { return await Notifications.GetIntroAsync(hasSeen, cancellation); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is ApiException or HttpRequestException or JsonException or
            OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning("Could not check availability for the circle notification intro.");
            return null;
        }
    }

    /// <summary>The reason the last start failed, for the failure screens.</summary>
    public string? StartError { get; private set; }

    public Task<StartResult> StartAsync()
    {
        lock (gate) return start ??= OpenAsync();
    }

    /// <summary>Retries after a failed start, for example once the user fixes the API URL.</summary>
    public Task<StartResult> RestartAsync()
    {
        lock (gate)
        {
            if (session is not null) return start!;
            return start = OpenAsync();
        }
    }

    public void SetForeground(bool foreground)
    {
        session?.SetForeground(foreground);
        if (foreground && notifications is not null) _ = notifications.RefreshAsync();
    }

    private async Task<StartResult> OpenAsync()
    {
        StartError = null;
        ClientSession? opened = null;
        try
        {
            if (AppConfig.IsDemo)
            {
                opened = await ClientSession.CreateDemoAsync();
                opened.StateChanged += OnStateChanged;
            }
            else
            {
                ApiClient api;
                try
                {
                    api = new ApiClient(CreateHttpClient(), AppConfig.Endpoint);
                }
                catch (ArgumentException error)
                {
                    StartError = error.Message;
                    return StartResult.InvalidEndpoint;
                }
                var store = await Task.Run(() => new LocalStore(Path.Combine(FileSystem.AppDataDirectory, "theaterlog.db3")));
                opened = new ClientSession(api, new IdentityVault(), store) { IsTestEnvironment = DeviceServices.IsTestEnvironment };
                opened.StateChanged += OnStateChanged;
                await opened.InitializeAsync();
                opened.SetOnline(IsOnline(Connectivity.Current.NetworkAccess));
                Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
            }
            notifications = new PushCoordinator(opened, new PushSettingsVault(), new PushPlatform());
            session = opened;
            await Notifications.InitializeAsync();
            return StartResult.Ready;
        }
        catch (Exception error)
        {
            logger.LogError(error, "TheaterLog could not open its session");
            StartError = ClientSession.Describe(error);
            if (opened is not null)
            {
                opened.StateChanged -= OnStateChanged;
                try { await opened.DisposeAsync(); } catch (Exception) { /* Already failing; keep the original error. */ }
            }
            return StartResult.StorageFailure;
        }
    }

    private static HttpClient CreateHttpClient() =>
        new(new SentryHttpTelemetry(new HttpClientHandler { AllowAutoRedirect = false })) { Timeout = TimeSpan.FromSeconds(30) };

    private static bool IsOnline(NetworkAccess access) => access is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet;

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
        session?.SetOnline(IsOnline(e.NetworkAccess));

    private void OnStateChanged(object? sender, SessionState state)
    {
        if (Interlocked.Exchange(ref dispatchQueued, 1) == 1) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Volatile.Write(ref dispatchQueued, 0);
            WrappedCache.SetScope(CircleMatchPresentation.Scope(State));
            Changed?.Invoke(State);
            if (notifications is null || IsDemo) return;
            // Refresh on membership/credential changes and after sync for retries, not for every
            // feed or diary publication. Local circle selection is not a consent change.
            var current = State;
            var key = string.Join('|', current.Status, current.SupportsCircles,
                Session.Identity is { } identity ? PushPreferences.Fingerprint(identity) : null,
                string.Join(',', current.Groups.Select(g => $"{g.Id}:{g.MembershipId}").Order(StringComparer.Ordinal)));
            if (key == notificationScope && current.Sync.LastSyncedAt == notificationSync) return;
            notificationScope = key;
            notificationSync = current.Sync.LastSyncedAt;
            _ = notifications.RefreshAsync();
        });
    }
}
