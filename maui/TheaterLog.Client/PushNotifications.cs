using System.Security.Cryptography;
using System.Text;

namespace TheaterLog.Client;

public sealed record PushPreferences(string IdentityId, string GroupId, string MembershipId,
    string CredentialFingerprint, bool Logs = false, bool Wishlist = false, bool Replies = false, bool Reactions = false)
{
    public bool HasEnabledAlerts() => Logs || Wishlist || Replies || Reactions;
    public static string Fingerprint(IdentityResult identity) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.Credential)));
    public bool Matches(IdentityResult? identity, Group? group) => identity is not null &&
        IdentityId == identity.IdentityId && GroupId == group?.Id && MembershipId == group?.MembershipId &&
        CredentialFingerprint == Fingerprint(identity);
    public PutPushDevice Request(string platform, string token) => new(platform, token,
        HasEnabledAlerts() ? GroupId : null, HasEnabledAlerts() ? MembershipId : null, Logs, Wishlist, Replies, Reactions);
}

public sealed record PushLocalState(PushPreferences? Preferences, string? Token, IReadOnlyList<string> RetiredTokens)
{
    public static PushLocalState Empty => new(null, null, []);
}

public sealed record PushUiState(bool Logs, bool Wishlist, bool Replies, bool Busy, string Status, bool Reactions = false);

public interface IPushSettingsVault
{
    Task<PushLocalState?> LoadAsync();
    Task SaveAsync(PushLocalState settings);
}

public interface IPushPlatform
{
    string Platform { get; }
    bool IsConfigured { get; }
    Task<bool> HasPermissionAsync();
    Task<string> TokenAsync(bool requestPermission);
    Task StopAsync();
}

public sealed class PushCoordinator(ClientSession session, IPushSettingsVault vault, IPushPlatform platform, TimeProvider? clock = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private PushLocalState local = PushLocalState.Empty;
    private bool loaded;
    private PutPushDevice? confirmed;
    private string? confirmedIdentity, confirmedFingerprint;
    private DateTimeOffset confirmedAt;
    private PushUiState state = new(false, false, false, false, "Off on this device.");

    public event Action<PushUiState>? Changed;
    public PushUiState State => Volatile.Read(ref state);

    public async Task<PushUiState?> GetIntroAsync(bool hasSeen, CancellationToken cancellation = default)
    {
        if (hasSeen || session.IsDemo || !loaded || session.State.Status != AccountStatus.Active ||
            !session.State.Sync.IsOnline || session.State.Group is not { } group ||
            session.Identity is not { } identity || !platform.IsConfigured) return null;

        var configuration = await session.PushConfigurationAsync(cancellation);
        if (!configuration.Enabled || !loaded || session.State.Status != AccountStatus.Active ||
            !session.State.Sync.IsOnline || !SameScope(identity, group)) return null;

        var preferences = CurrentPreferences;
        return State with { Logs = preferences?.Logs ?? false, Wishlist = preferences?.Wishlist ?? false,
            Replies = preferences?.Replies ?? false, Reactions = preferences?.Reactions ?? false };
    }

    public async Task InitializeAsync()
    {
        if (session.IsDemo) { Publish(false, "Notifications are unavailable in demo mode."); return; }
        await gate.WaitAsync();
        try
        {
            loaded = false;
            Publish(true, "Loading notification settings...");
            local = await vault.LoadAsync() ?? PushLocalState.Empty;
            loaded = true;
        }
        catch (Exception error) { Publish(false, "Notification settings could not be read. " + ClientSession.Describe(error)); }
        finally { gate.Release(); }
        if (loaded) await RefreshAsync();
    }

    public async Task SetAsync(bool logs, bool wishlist, bool replies = false, bool reactions = false)
    {
        if (session.IsDemo || !loaded || !await gate.WaitAsync(0)) return;
        Publish(true, "Updating this device...");
        try
        {
            var identity = session.Identity ?? throw new InvalidOperationException("Recover your identity first.");
            var group = session.State.Group ?? throw new InvalidOperationException("Join a circle first.");
            var preferences = new PushPreferences(identity.IdentityId, group.Id, group.MembershipId,
                PushPreferences.Fingerprint(identity), logs, wishlist, replies, reactions);
            var token = local.Token;
            if (preferences.HasEnabledAlerts())
            {
                if (!(await session.PushConfigurationAsync()).Enabled)
                    throw new InvalidOperationException("Circle notifications are not configured on this server.");
                token = await platform.TokenAsync(requestPermission: true);
            }
            if (!preferences.Matches(session.Identity, session.State.Group)) return;
            await SaveAsync(WithToken(local with { Preferences = preferences }, token));
            confirmed = null;
            await RefreshCoreAsync();
        }
        catch (Exception error) { Publish(false, "Notification changes are not confirmed. " + ClientSession.Describe(error)); }
        finally
        {
            if (State.Busy) Publish(false, "Waiting for server confirmation. Reconnect or retry.");
            gate.Release();
        }
    }

    public async Task RefreshAsync()
    {
        if (session.IsDemo || !loaded || !await gate.WaitAsync(0)) return;
        try
        {
            Publish(true, "Updating this device...");
            await RefreshCoreAsync();
        }
        catch (Exception error) { Publish(false, "Notification changes are not confirmed. " + ClientSession.Describe(error)); }
        finally
        {
            if (State.Busy) Publish(false, "Waiting for server confirmation. Reconnect or retry.");
            gate.Release();
        }
    }

    private async Task RefreshCoreAsync()
    {
        var identity = session.Identity;
        if (identity is null || session.State.Status != AccountStatus.Active)
        {
            await platform.StopAsync();
            Publish(false, "Recover your identity to manage notifications.");
            return;
        }
        var group = session.State.Group;
        if (local.Preferences is { } old && !old.Matches(identity, group))
        {
            await SaveAsync(local with { Preferences = null });
            confirmed = null;
        }
        var enabled = local.Preferences?.HasEnabledAlerts() == true;
        var permissionRevoked = false;
        if (enabled && !await platform.HasPermissionAsync())
        {
            await SaveAsync(local with { Preferences = local.Preferences! with
                { Logs = false, Wishlist = false, Replies = false, Reactions = false } });
            confirmed = null;
            enabled = false;
            permissionRevoked = true;
        }
        if (enabled)
        {
            var token = await platform.TokenAsync(requestPermission: false);
            if (!SameScope(identity, group)) return;
            if (token != local.Token) await SaveAsync(WithToken(local, token));
        }
        else await platform.StopAsync();
        foreach (var token in local.RetiredTokens.ToArray())
        {
            if (!SameScope(identity, group)) return;
            await session.RegisterPushAsync(new(platform.Platform, token, null, null, false, false), null, identity);
            if (!SameScope(identity, group)) return;
            await SaveAsync(local with { RetiredTokens = local.RetiredTokens.Where(t => t != token).ToArray() });
        }
        if (local.Token is not { } current)
        {
            Publish(false, "Off on this device.");
            return;
        }
        var request = local.Preferences?.Request(platform.Platform, current) ??
            new PutPushDevice(platform.Platform, current, null, null, false, false);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (!SameScope(identity, group)) return;
        if (request != confirmed || confirmedIdentity != identity.IdentityId ||
            confirmedFingerprint != PushPreferences.Fingerprint(identity) || now - confirmedAt >= TimeSpan.FromDays(1))
        {
            await session.RegisterPushAsync(request, local.Preferences, identity);
            if (!SameScope(identity, group)) return;
            confirmed = request;
            confirmedIdentity = identity.IdentityId;
            confirmedFingerprint = PushPreferences.Fingerprint(identity);
            confirmedAt = now;
        }
        Publish(false, permissionRevoked ? "Notifications were disabled in Android Settings." :
            request.HasEnabledAlerts() ? "Enabled on this device." : "Off on this device.");
    }

    private bool SameScope(IdentityResult identity, Group? group) =>
        session.Identity == identity && session.State.Group?.Id == group?.Id &&
        session.State.Group?.MembershipId == group?.MembershipId;

    private async Task SaveAsync(PushLocalState next)
    {
        await vault.SaveAsync(next);
        local = next;
    }

    private static PushLocalState WithToken(PushLocalState value, string? token) =>
        value.Token is { } old && token is not null && old != token
            ? value with { Token = token, RetiredTokens = value.RetiredTokens.Append(old).Distinct().ToArray() }
            : value with { Token = token };

    private void Publish(bool busy, string status)
    {
        var preferences = CurrentPreferences;
        var next = new PushUiState(preferences?.Logs ?? false, preferences?.Wishlist ?? false,
            preferences?.Replies ?? false, busy, status, preferences?.Reactions ?? false);
        Volatile.Write(ref state, next);
        Changed?.Invoke(next);
    }

    private PushPreferences? CurrentPreferences =>
        local.Preferences is { } preferences && preferences.Matches(session.Identity, session.State.Group)
            ? preferences : null;
}
