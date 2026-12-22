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

    /// <summary>Only a user tap may invoke this. Never infer the recipient from the current selection or cached roster.</summary>
    public async Task<bool> OpenNotificationAsync(string? membershipId, Func<string, Task<bool>> confirm,
        CancellationToken cancellation = default)
    {
        if (IsDemo || string.IsNullOrWhiteSpace(membershipId) || !State.CanEdit || !State.Sync.IsOnline) return false;
        var signedIn = Identity;
        async Task<Group?> Resolve()
        {
            await operation.WaitAsync(cancellation);
            try
            {
                if (signedIn != Identity || !State.CanEdit) return null;
                await RefreshDirectoryAsync(RequireActive(), Interlocked.Read(ref generation), cancellation);
                return State.Groups.SingleOrDefault(g => g.MembershipId == membershipId);
            }
            finally { operation.Release(); }
        }
        try
        {
            if (await Resolve() is not { } target) return false;
            var current = State;
            if (current.Group?.MembershipId == membershipId) return true;
            var label = current.CircleLabel(target);
            if (!await confirm(label) || !SameSelection(current) || await Resolve() is not { } refreshed ||
                !SameSelection(current) || State.CircleLabel(refreshed) != label || refreshed.Id != target.Id) return false;
            await SelectGroupAsync(refreshed, current.CircleRevision);
            return true;
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or OperationCanceledException or
            InvalidOperationException or System.Text.Json.JsonException or StorageException)
        {
            return false;
        }
    }
}
