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

    public async Task RegisterPushAsync(PutPushDevice input, PushPreferences? preferences,
        IdentityResult? expectedIdentity = null, CancellationToken cancellation = default)
    {
        RequireNotDemo();
        await operation.WaitAsync(cancellation);
        try
        {
            RequireActive();
            if (expectedIdentity is not null && identity != expectedIdentity)
                throw new InvalidOperationException("Identity changed. Refresh notification settings.");
            if (preferences is not null && !preferences.Matches(identity, State.Group))
                throw new InvalidOperationException("Circle membership changed. Refresh notification settings.");
            if ((input.Logs || input.Wishlist || input.Replies) &&
                (preferences is null || input != preferences.Request(input.Platform, input.Token)))
                throw new ArgumentException("Notification consent must match the current circle.");
            await api.PutAsync("notifications/device", input, ClientJson.Default.PutPushDevice,
                ClientJson.Default.PushConfiguration, cancellation);
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            await PublishAsync();
            throw;
        }
        finally { operation.Release(); }
    }
}
