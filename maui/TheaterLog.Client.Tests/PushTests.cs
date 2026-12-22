using System.Text.Json;

namespace TheaterLog.Client.Tests;

public sealed class PushTests
{
    [Fact]
    public async Task LegacyConsentMigratesToExactPairAndMultiRegistrationReplacesWholeList()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, vault, platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, false, reactions: true);
        var first = TestData.Circle;
        var other = first with { Id = "other", MembershipId = "family", Name = "Family" };
        h.Server.Groups = [other, first];
        await h.Session.SyncAsync();
        h.Server.Log.Clear();
        await coordinator.RefreshAsync();
        Assert.True(coordinator.For(first).Logs);
        Assert.True(coordinator.For(first).Reactions);
        Assert.False(coordinator.For(other).Logs);
        Assert.Equal(first.MembershipId, Assert.Single(LastRegistration()).MembershipId);
        await coordinator.SetAsync(false, true, replies: true, target: other);
        Assert.Equal(first.Id, h.State.Group?.Id);
        Assert.Equal([new PushSubscription(first.Id, first.MembershipId, true, false, false, true),
            new PushSubscription(other.Id, other.MembershipId, false, true, true, false)], LastRegistration());
        h.Server.Log.Clear();
        await h.Session.SelectGroupAsync(other);
        await coordinator.RefreshAsync();
        Assert.Empty(h.Server.Requests(HttpMethod.Put, "notifications/device"));
        Assert.True(coordinator.State.Replies);
        h.Server.Groups = [other, first with { MembershipId = "rotated" }];
        await h.Session.SyncAsync();
        await coordinator.RefreshAsync();
        Assert.Equal(other.MembershipId, Assert.Single(LastRegistration()).MembershipId);
        h.Server.Offline = true;
        await coordinator.SetAsync(false, false, target: other);
        Assert.Contains("not confirmed", coordinator.State.Status);
        h.Server.Offline = false;
        var serialized = JsonSerializer.Serialize(vault.Saved, ClientJson.Default.PushLocalState);
        vault.Saved = JsonSerializer.Deserialize(serialized, ClientJson.Default.PushLocalState);
        var restarted = new PushCoordinator(h.Session, vault, platform);
        await restarted.InitializeAsync();
        Assert.Empty(LastRegistration());

        IReadOnlyList<PushSubscription> LastRegistration()
        {
            var body = h.Server.Requests(HttpMethod.Put, "notifications/device").Last().Body;
            var registration = JsonSerializer.Deserialize(body, ClientJson.Default.PutPushDevice)!;
            Assert.Null(registration.GroupId);
            Assert.Null(registration.MembershipId);
            Assert.False(registration.Logs || registration.Wishlist || registration.Replies || registration.Reactions);
            Assert.NotNull(registration.Subscriptions);
            return registration.Subscriptions;
        }
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    public async Task IntroRequiresUnseenAvailablePush(bool seen, bool configured, bool serverEnabled, bool checksServer)
    {
        await using var h = await Setup();
        h.Server.Intercept = request => request.Path == "notifications/configuration"
            ? TestData.Json(new PushConfiguration(serverEnabled), ClientJson.Default.PushConfiguration) : null;
        var platform = new PushPlatform { IsConfigured = configured };
        var coordinator = new PushCoordinator(h.Session, new PushVault(), platform);
        await coordinator.InitializeAsync();
        var platformCalls = platform.Calls;

        var intro = await coordinator.GetIntroAsync(seen);

        Assert.Equal(checksServer && serverEnabled, intro is not null);
        Assert.Equal(checksServer, h.Server.Log.Any(r => r.Path == "notifications/configuration"));
        Assert.DoesNotContain(h.Server.Log, r => r.Path == "notifications/device");
        Assert.Equal(platformCalls, platform.Calls);
        Assert.Equal(0, platform.PermissionRequests);
        if (intro is not null) Assert.False(intro.Logs || intro.Wishlist || intro.Replies || intro.Reactions);
    }

    [Fact]
    public async Task IntroReadsExistingConsentWithoutRePromptingOrRegistering()
    {
        await using var h = await Setup();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, new PushVault(), platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(false, true, replies: true);
        h.Server.Log.Clear();
        var platformCalls = platform.Calls;

        var intro = await coordinator.GetIntroAsync(hasSeen: false);

        Assert.NotNull(intro);
        Assert.False(intro.Logs);
        Assert.True(intro.Wishlist);
        Assert.True(intro.Replies);
        Assert.Equal(platformCalls, platform.Calls);
        Assert.Equal("notifications/configuration", Assert.Single(h.Server.Log).Path);
    }

    [Fact]
    public async Task PermissionIsOnlyRequestedForExplicitOptInAndWirePreservesBothSwitches()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, vault, platform, h.Clock);
        await coordinator.InitializeAsync();
        Assert.Equal(0, platform.PermissionRequests);
        Assert.Empty(h.Server.Log);

        await coordinator.SetAsync(true, false);

        Assert.Equal(1, platform.PermissionRequests);
        Assert.True(coordinator.State.Logs);
        Assert.False(coordinator.State.Wishlist);
        var request = Assert.Single(h.Server.Log, r => r.Path == "notifications/device");
        using var json = JsonDocument.Parse(request.Body);
        Assert.True(json.RootElement.GetProperty("logs").GetBoolean());
        Assert.False(json.RootElement.GetProperty("wishlist").GetBoolean());
        Assert.Equal(TestData.Circle.MembershipId, json.RootElement.GetProperty("membershipId").GetString());
        Assert.DoesNotContain(TestData.User.Credential, request.Body);
    }

    [Fact]
    public async Task ReplyConsentIsIndependentAndOldSavedPreferencesDefaultItToOff()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, vault, platform, h.Clock);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(false, false, replies: true);

        Assert.True(coordinator.State.Replies);
        var request = Assert.Single(h.Server.Log, r => r.Path == "notifications/device");
        using var json = JsonDocument.Parse(request.Body);
        Assert.False(json.RootElement.GetProperty("logs").GetBoolean());
        Assert.False(json.RootElement.GetProperty("wishlist").GetBoolean());
        Assert.True(json.RootElement.GetProperty("replies").GetBoolean());
        Assert.Equal(TestData.Circle.MembershipId, json.RootElement.GetProperty("membershipId").GetString());

        var old = JsonSerializer.Deserialize<PushPreferences>(
            """{"identityId":"id","groupId":"group","membershipId":"membership","credentialFingerprint":"fingerprint","logs":true,"wishlist":false}""",
            ClientJson.Default.PushPreferences);
        Assert.NotNull(old);
        Assert.False(old.Replies);
    }

    [Fact]
    public async Task ReactionsAloneRegisterConsentForTheCurrentCircle()
    {
        await using var h = await Setup();
        var coordinator = new PushCoordinator(h.Session, new PushVault(), new PushPlatform());
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(false, false, reactions: true);

        Assert.True(coordinator.State.Reactions);
        var request = Assert.Single(h.Server.Log, r => r.Path == "notifications/device");
        using var json = JsonDocument.Parse(request.Body);
        Assert.True(json.RootElement.GetProperty("reactions").GetBoolean());
        Assert.False(json.RootElement.GetProperty("replies").GetBoolean());
        Assert.Equal(TestData.Circle.MembershipId, json.RootElement.GetProperty("membershipId").GetString());
    }

    [Fact]
    public async Task ReplyRegistrationRequiresMatchingExplicitConsent()
    {
        await using var h = await Setup();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Session.RegisterPushAsync(
            new("fcmV1", "token", TestData.Circle.Id, TestData.Circle.MembershipId, false, false, Replies: true), null));
        Assert.DoesNotContain(h.Server.Log, request => request.Path == "notifications/device");
    }

    [Fact]
    public async Task DeniedPermissionNeverSavesConsentOrRegisters()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform { Granted = false };
        var coordinator = new PushCoordinator(h.Session, vault, platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, true);
        Assert.False(coordinator.State.Logs);
        Assert.False(coordinator.State.Wishlist);
        Assert.Null(vault.Saved?.Preferences);
        Assert.DoesNotContain(h.Server.Log, r => r.Path == "notifications/device");
        Assert.Contains("not confirmed", coordinator.State.Status);
    }

    [Fact]
    public async Task OfflineOptOutSurvivesRestartAndDoesNotPretendToBeConfirmed()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, vault, platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, true);
        h.Server.Offline = true;
        await coordinator.SetAsync(false, false);
        Assert.False(vault.Saved!.Preferences!.Logs);
        Assert.Contains("not confirmed", coordinator.State.Status);
        h.Server.Offline = false;
        h.Server.Log.Clear();
        var relaunched = new PushCoordinator(h.Session, vault, platform);
        await relaunched.InitializeAsync();
        var request = Assert.Single(h.Server.Log, r => r.Path == "notifications/device");
        Assert.Contains("\"groupId\":null", request.Body);
        Assert.Contains("\"membershipId\":null", request.Body);
        Assert.Contains("\"logs\":false", request.Body);
        Assert.Contains("Off", relaunched.State.Status);
    }

    [Fact]
    public async Task TokenRotationUnregistersOldTokenBeforeRegisteringTheReplacement()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, vault, platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, false);
        h.Server.Log.Clear();
        platform.Token = "replacement-token";
        await coordinator.RefreshAsync();
        var requests = h.Server.Log.Where(r => r.Path == "notifications/device").ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Contains("\"token\":\"original-token\"", requests[0].Body);
        Assert.Contains("\"logs\":false", requests[0].Body);
        Assert.Contains("\"token\":\"replacement-token\"", requests[1].Body);
        Assert.Contains("\"logs\":true", requests[1].Body);
        Assert.Empty(vault.Saved!.RetiredTokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipOrCredentialChangeRequiresFreshOptIn(bool recovery)
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var coordinator = new PushCoordinator(h.Session, vault, new PushPlatform());
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, true);
        if (recovery)
        {
            h.Server.Identity = TestData.User with { Credential = "rotated-credential" };
            await h.Session.AuthenticateAsync(TestData.User.RecoveryCode);
        }
        else
        {
            h.Server.Group = TestData.Circle with { MembershipId = "rejoined" };
            await h.Session.SyncAsync();
        }
        h.Server.Log.Clear();
        await coordinator.RefreshAsync();
        Assert.False(coordinator.State.Logs);
        Assert.False(coordinator.State.Wishlist);
        Assert.Null(vault.Saved!.Preferences);
        Assert.Contains("\"logs\":false", Assert.Single(h.Server.Log, r => r.Path == "notifications/device").Body);
    }

    [Fact]
    public async Task PermissionResponseCannotOptInADifferentMembership()
    {
        await using var h = await Setup();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vault = new PushVault();
        var platform = new PushPlatform { BeforeToken = async () => { started.SetResult(); await release.Task; } };
        var coordinator = new PushCoordinator(h.Session, vault, platform);
        await coordinator.InitializeAsync();
        var pending = coordinator.SetAsync(true, true);
        await started.Task;
        h.Server.Group = TestData.Circle with { MembershipId = "changed" };
        await h.Session.SyncAsync();
        release.SetResult();
        await pending;
        Assert.Null(vault.Saved?.Preferences);
        Assert.DoesNotContain(h.Server.Log, r => r.Path == "notifications/device");
    }

    [Fact]
    public async Task RevokingOsPermissionDisablesServerConsentWithoutRePrompting()
    {
        await using var h = await Setup();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(h.Session, new PushVault(), platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(false, false, replies: true);
        platform.Granted = false;
        h.Server.Log.Clear();
        await coordinator.RefreshAsync();
        Assert.False(coordinator.State.Logs);
        Assert.False(coordinator.State.Replies);
        Assert.Contains("\"logs\":false", Assert.Single(h.Server.Log, r => r.Path == "notifications/device").Body);
        Assert.Contains("\"replies\":false", Assert.Single(h.Server.Log, r => r.Path == "notifications/device").Body);
        Assert.Equal(1, platform.PermissionRequests);
    }

    [Fact]
    public async Task SecureSettingsReadFailureIsNotHiddenByACachedRegistration()
    {
        await using var h = await Setup();
        var vault = new PushVault();
        var coordinator = new PushCoordinator(h.Session, vault, new PushPlatform());
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, false);
        vault.FailRead = true;
        h.Server.Log.Clear();
        await coordinator.InitializeAsync();
        await coordinator.RefreshAsync();
        Assert.Contains("could not be read", coordinator.State.Status);
        Assert.False(coordinator.State.Busy);
        Assert.Empty(h.Server.Log);
    }

    [Fact]
    public async Task DemoNeverReadsSecureSettingsOrCallsThePlatformOrPushApi()
    {
        await using var session = await ClientSession.CreateDemoAsync(automaticSync: false);
        var vault = new PushVault();
        var platform = new PushPlatform();
        var coordinator = new PushCoordinator(session, vault, platform);
        await coordinator.InitializeAsync();
        await coordinator.SetAsync(true, true);
        await coordinator.RefreshAsync();
        Assert.Null(await coordinator.GetIntroAsync(hasSeen: false));
        Assert.Equal(0, vault.Reads);
        Assert.Equal(0, platform.Calls);
        Assert.Null(vault.Saved);
        Assert.False(coordinator.State.Logs);
    }

    private static async Task<Harness> Setup()
    {
        var h = await Harness.CreateAsync(beforeOpen: h => { h.Server.Group = TestData.Circle; return Task.CompletedTask; });
        h.Server.Intercept = request => request.Path.StartsWith("notifications/", StringComparison.Ordinal)
            ? TestData.Json(new PushConfiguration(true), ClientJson.Default.PushConfiguration) : null;
        await h.Session.SyncAsync();
        h.Server.Log.Clear();
        return h;
    }

    private sealed class PushVault : IPushSettingsVault
    {
        public PushLocalState? Saved;
        public int Reads;
        public bool FailRead;
        public Task<PushLocalState?> LoadAsync()
        {
            Reads++;
            return FailRead ? Task.FromException<PushLocalState?>(new IOException("Secure storage is unavailable.")) : Task.FromResult(Saved);
        }
        public Task SaveAsync(PushLocalState settings) { Saved = settings; return Task.CompletedTask; }
    }

    private sealed class PushPlatform : IPushPlatform
    {
        public string Platform => "fcmV1";
        public bool IsConfigured { get; init; } = true;
        public bool Granted = true;
        public string Token = "original-token";
        public int PermissionRequests, Calls;
        public Func<Task>? BeforeToken;
        public Task<bool> HasPermissionAsync() { Calls++; return Task.FromResult(Granted); }
        public async Task<string> TokenAsync(bool requestPermission)
        {
            Calls++;
            if (requestPermission) PermissionRequests++;
            if (BeforeToken is { } before) await before();
            if (!Granted) throw new InvalidOperationException("Permission denied.");
            return Token;
        }
        public Task StopAsync() { Calls++; return Task.CompletedTask; }
    }
}
