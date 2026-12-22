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

    internal static PutPushDevice Device(string platform, string token, bool multi, IReadOnlyList<PushPreferences> preferences)
    {
        var enabled = preferences.Where(p => p.HasEnabledAlerts()).OrderBy(p => p.GroupId, StringComparer.Ordinal);
        if (!multi) return enabled.SingleOrDefault()?.Request(platform, token) ?? new(platform, token, null, null, false, false);
        return new(platform, token, null, null, false, false, false, false,
            enabled.Select(p => new PushSubscription(p.GroupId, p.MembershipId, p.Logs, p.Wishlist, p.Replies, p.Reactions)).ToArray());
    }
}

public sealed record PushLocalState(PushPreferences? Preferences, string? Token, IReadOnlyList<string> RetiredTokens,
    IReadOnlyList<PushPreferences>? Circles = null)
{
    public static PushLocalState Empty => new(null, null, []);
    internal IReadOnlyList<PushPreferences> All => Circles ?? (Preferences is null ? [] : [Preferences]);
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

    public PushUiState For(Group group)
    {
        var p = local.All.FirstOrDefault(p => p.Matches(session.Identity, group));
        var snapshot = State;
        var status = snapshot.Status == "Enabled on this device." && p?.HasEnabledAlerts() != true
            ? "Off for this circle." : snapshot.Status;
        return new(p?.Logs ?? false, p?.Wishlist ?? false, p?.Replies ?? false, snapshot.Busy, status, p?.Reactions ?? false);
    }

    public async Task SetAsync(bool logs, bool wishlist, bool replies = false, bool reactions = false, Group? target = null)
    {
        if (session.IsDemo || !loaded || !await gate.WaitAsync(0)) return;
        Publish(true, "Updating this device...");
        try
        {
            var identity = session.Identity ?? throw new InvalidOperationException("Recover your identity first.");
            var group = target ?? session.State.Group ?? throw new InvalidOperationException("Join a circle first.");
            if (!Live(identity, group)) throw new InvalidOperationException("This circle changed. Refresh settings.");
            var preferences = new PushPreferences(identity.IdentityId, group.Id, group.MembershipId,
                PushPreferences.Fingerprint(identity), logs, wishlist, replies, reactions);
            var token = local.Token;
            if (preferences.HasEnabledAlerts())
            {
                if (!(await session.PushConfigurationAsync()).Enabled)
                    throw new InvalidOperationException("Circle notifications are not configured on this server.");
                token = await platform.TokenAsync(requestPermission: true);
            }
            if (!Live(identity, group)) return;
            var desired = local.All.Where(p => p.GroupId != group.Id &&
                session.State.Groups.Any(g => p.Matches(identity, g))).Append(preferences).ToArray();
            await SaveAsync(WithToken(WithPreferences(desired), token));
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
        var scope = session.State;
        var valid = local.All.Where(p => scope.Groups.Any(g => p.Matches(identity, g))).DistinctBy(p => p.GroupId).ToArray();
        if (valid.Length != local.All.Count || scope.SupportsCircles != (local.Circles is not null) && local.All.Count > 0)
        {
            await SaveAsync(WithPreferences(valid));
            confirmed = null;
        }
        var enabled = valid.Any(p => p.HasEnabledAlerts());
        var permissionRevoked = false;
        if (enabled && !await platform.HasPermissionAsync())
        {
            await SaveAsync(WithPreferences([]));
            confirmed = null;
            enabled = false;
            permissionRevoked = true;
        }
        if (enabled)
        {
            var token = await platform.TokenAsync(requestPermission: false);
            if (!Current()) return;
            if (token != local.Token) await SaveAsync(WithToken(local, token));
        }
        else await platform.StopAsync();
        foreach (var token in local.RetiredTokens.ToArray())
        {
            if (!Current()) return;
            await session.RegisterSubscriptionsAsync(PushPreferences.Device(platform.Platform, token, scope.SupportsCircles, []), [], identity);
            if (!Current()) return;
            await SaveAsync(local with { RetiredTokens = local.RetiredTokens.Where(t => t != token).ToArray() });
        }
        if (local.Token is not { } current)
        {
            Publish(false, "Off on this device.");
            return;
        }
        var request = PushPreferences.Device(platform.Platform, current, scope.SupportsCircles, local.All);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (!Current()) return;
        if (!Equivalent(request, confirmed) || confirmedIdentity != identity.IdentityId ||
            confirmedFingerprint != PushPreferences.Fingerprint(identity) || now - confirmedAt >= TimeSpan.FromDays(1))
        {
            await session.RegisterSubscriptionsAsync(request, local.All, identity);
            if (!Current()) return;
            confirmed = request;
            confirmedIdentity = identity.IdentityId;
            confirmedFingerprint = PushPreferences.Fingerprint(identity);
            confirmedAt = now;
        }
        Publish(false, permissionRevoked ? "Notifications were disabled in Android Settings." :
            request.HasEnabledAlerts() ? "Enabled on this device." : "Off on this device.");

        bool Current() => session.Identity == identity && session.State.CanEdit &&
            session.State.SupportsCircles == scope.SupportsCircles &&
            local.All.All(p => session.State.Groups.Any(g => p.Matches(identity, g)));
    }

    internal static bool Equivalent(PutPushDevice request, PutPushDevice? other) =>
        other is not null && request with { Subscriptions = other.Subscriptions } == other &&
        (request.Subscriptions is null ? other.Subscriptions is null :
            other.Subscriptions is not null && request.Subscriptions.SequenceEqual(other.Subscriptions));

    private PushLocalState WithPreferences(IReadOnlyList<PushPreferences> values) => session.State.SupportsCircles
        ? local with { Preferences = null, Circles = values }
        : local with { Preferences = values.FirstOrDefault(), Circles = null };

    private bool Live(IdentityResult identity, Group group) => session.Identity == identity && session.State.CanEdit &&
        session.State.Groups.Any(g => g.Id == group.Id && g.MembershipId == group.MembershipId && g.Name == group.Name);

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
            ? value with { Token = token, RetiredTokens = value.RetiredTokens.Append(old).Where(t => t != token).Distinct().ToArray() }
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
        local.All.FirstOrDefault(p => p.Matches(session.Identity, session.State.Group));
}
