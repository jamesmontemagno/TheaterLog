using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    public Task<PushConfiguration> PushConfigurationAsync(CancellationToken cancellation = default)
    {
        RequireNotDemo();
        RequireActive();
        return api.GetAsync("notifications/configuration", ClientJson.Default.PushConfiguration, cancellation);
    }

    public Task RegisterPushAsync(PutPushDevice input, PushPreferences? preferences,
        IdentityResult? expectedIdentity = null, CancellationToken cancellation = default) =>
        RegisterSubscriptionsAsync(input, preferences is null ? [] : [preferences], expectedIdentity, cancellation);

    internal async Task RegisterSubscriptionsAsync(PutPushDevice input, IReadOnlyList<PushPreferences> preferences,
        IdentityResult? expectedIdentity, CancellationToken cancellation = default)
    {
        RequireNotDemo();
        await operation.WaitAsync(cancellation);
        try
        {
            RequireActive();
            if (expectedIdentity is not null && identity != expectedIdentity)
                throw new InvalidOperationException("Identity changed. Refresh notification settings.");
            if (preferences.Any(p => !State.Groups.Any(g => p.Matches(identity, g))))
                throw new InvalidOperationException("Circle membership changed. Refresh notification settings.");
            if (!PushCoordinator.Equivalent(input, PushPreferences.Device(input.Platform, input.Token, State.SupportsCircles, preferences)))
                throw new ArgumentException("Notification consent must match the current circle.");
            await api.PutAsync("notifications/device", input, ClientJson.Default.PutPushDevice,
                ClientJson.Default.PushConfiguration, cancellation);
        }
        catch (ApiException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.Conflict)
        {
            await RefreshDirectoryAsync(RequireActive(), Interlocked.Read(ref generation), cancellation);
            throw;
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            await PublishAsync();
            throw;
        }
        finally { operation.Release(); }
    }

    /// <summary>
    /// Opens the circle a tapped notification belongs to, making it active. Only a user tap may invoke this. Never infer
    /// the recipient from the current selection or cached roster: the membership is resolved from a fresh directory read.
    /// <paramref name="canSwitch"/> is checked just before changing the active circle; returning false defers the switch
    /// (for example while a form is open).
    /// </summary>
    public async Task<NotificationTarget> OpenNotificationAsync(string? membershipId, Func<bool>? canSwitch = null,
        CancellationToken cancellation = default)
    {
        if (IsDemo || string.IsNullOrWhiteSpace(membershipId) || !State.CanEdit || !State.Sync.IsOnline) return NotificationTarget.Unavailable;
        var signedIn = Identity;
        try
        {
            Group? target;
            SessionState resolved;
            await operation.WaitAsync(cancellation);
            try
            {
                if (signedIn != Identity || !State.CanEdit) return NotificationTarget.Unavailable;
                await RefreshDirectoryAsync(RequireActive(), Interlocked.Read(ref generation), cancellation);
                resolved = State;
                target = resolved.Groups.SingleOrDefault(g => g.MembershipId == membershipId);
            }
            finally { operation.Release(); }
            if (target is null) return NotificationTarget.Unavailable;
            if (resolved.Group?.MembershipId == membershipId) return new(NotificationOutcome.AlreadyActive, target);
            if (canSwitch?.Invoke() == false) return new(NotificationOutcome.Deferred, target);
            await SelectGroupAsync(target, resolved.CircleRevision);
            return new(NotificationOutcome.Switched, target);
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or OperationCanceledException or
            InvalidOperationException or System.Text.Json.JsonException or StorageException)
        {
            return NotificationTarget.Unavailable;
        }
    }
}

public enum NotificationOutcome { Unavailable, Deferred, AlreadyActive, Switched }

/// <summary>What opening a tapped notification did, and the circle it belongs to.</summary>
public sealed record NotificationTarget(NotificationOutcome Outcome, Group? Circle)
{
    public static readonly NotificationTarget Unavailable = new(NotificationOutcome.Unavailable, null);
}
