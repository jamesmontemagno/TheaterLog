using System.Net;
using System.Text.Json;

namespace TheaterLog.Client.Tests;

public sealed class IdentityTests
{
    [Theory]
    [InlineData(false, "{}")]
    [InlineData(true, """{"automatedTest":true}""")]
    public async Task OnlyNewTestIdentitiesSendTheAnalyticsTag(bool isTestEnvironment, string expected)
    {
        var server = new FakeServer(new ManualClock(TestData.Start));
        using var http = new HttpClient(server);
        await using var session = new ClientSession(new ApiClient(http, TestData.Endpoint), new MemoryVault(), new LocalStore(":memory:"))
        {
            IsTestEnvironment = isTestEnvironment,
            AutomaticSync = false
        };
        await session.InitializeAsync();
        await session.AuthenticateAsync();
        Assert.Equal(expected, Assert.Single(server.Requests(HttpMethod.Post, "identity")).Body);
        await session.AuthenticateAsync(TestData.User.RecoveryCode);
        Assert.DoesNotContain("automatedTest", Assert.Single(server.Requests(HttpMethod.Post, "identity/recover")).Body);
    }

    [Fact]
    public async Task NewIdentityAndDiarySurviveRestart()
    {
        await using var harness = await Harness.CreateAsync(signedIn: false);
        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);

        await harness.Session.AuthenticateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        await harness.RestartAsync();

        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.Equal(TestData.User, harness.Vault.Identity);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
        Assert.Equal("A movie", harness.State.MovieOrPlaceholder(TestData.Film.Id).Title);
    }

    [Fact]
    public async Task VaultFailureLeavesOnboardingAndNoAdoption()
    {
        await using var harness = await Harness.CreateAsync(signedIn: false);
        harness.Vault.FailSave = true;

        await Assert.ThrowsAsync<StorageException>(() => harness.Session.AuthenticateAsync());

        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
        var account = await harness.Session.Store.LoadAccountAsync();
        Assert.Null(account.ActiveIdentityId);
        Assert.Null(account.PendingAdoptionId);
        await harness.RestartAsync();
        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
    }

    [Fact]
    public async Task AdoptionInterruptedAfterVaultWriteCompletesOnRestart()
    {
        await using var harness = await Harness.CreateAsync(signedIn: false);
        harness.Session.Store.BeforeCommit = operation =>
        {
            if (operation == "complete-adoption") throw new IOException("Process killed.");
        };

        await Assert.ThrowsAsync<StorageException>(() => harness.Session.AuthenticateAsync());
        Assert.Equal(TestData.User, harness.Vault.Identity);
        await harness.RestartAsync();

        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.Equal(TestData.User.IdentityId, harness.State.IdentityId);
        Assert.Null((await harness.Session.Store.LoadAccountAsync()).PendingAdoptionId);
    }

    [Fact]
    public async Task SwitchingIdentityQuarantinesThePreviousDiaryUntilForgotten()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        harness.Server.Identity = TestData.OtherUser;

        await harness.Session.AuthenticateAsync(TestData.OtherUser.RecoveryCode);

        Assert.Equal(TestData.OtherUser.IdentityId, harness.State.IdentityId);
        Assert.Empty(harness.State.Diary);
        var orphan = Assert.Single(harness.State.OrphanedDiaries);
        Assert.Equal(new OrphanedDiary(TestData.User.IdentityId, 1, 0), orphan);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.ForgetOrphanAsync(TestData.OtherUser.IdentityId));

        await harness.Session.ForgetOrphanAsync(TestData.User.IdentityId);

        Assert.Empty(harness.State.OrphanedDiaries);
    }

    [Fact]
    public async Task MissingCredentialKeepsDiaryReadOnlyExportableAndRecoverable()
    {
        await using var harness = await Harness.CreateAsync();
        var synced = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        var unsent = await harness.Session.SaveViewingAsync(TestData.Visit(TestData.SecondFilm, review: "Unsent thoughts"));
        harness.Vault.Identity = null;

        await harness.RestartAsync();

        Assert.Equal(AccountStatus.MissingCredential, harness.State.Status);
        Assert.Equal(2, harness.State.Diary.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.SaveViewingAsync(TestData.Visit()));
        var export = harness.Session.Export();
        Assert.Contains("Unsent thoughts", export);
        Assert.Contains("Second movie", export);
        Assert.DoesNotContain(TestData.User.Credential, export);
        Assert.DoesNotContain(TestData.User.RecoveryCode, export);
        var parsed = JsonSerializer.Deserialize(export, ClientJson.Default.DiaryExport)!;
        Assert.Equal("theaterlog-diary/1", parsed.Format);
        Assert.Contains(parsed.Entries, e => e.Viewing.Id == unsent && e.SyncState == "pending");

        await harness.Session.AuthenticateAsync(TestData.User.RecoveryCode);
        await harness.Session.SyncAsync();

        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.All(harness.State.Diary, e => Assert.Equal(EntryStatus.Synced, e.Status));
        Assert.Contains(harness.State.Diary, e => e.Id == synced);
        Assert.True(harness.Server.Viewings.ContainsKey(unsent));
    }

    [Fact]
    public async Task RevokedCredentialPersistsAcrossRestartUntilRecovered()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.ValidCredential = false;

        var error = await Assert.ThrowsAsync<ApiException>(() => harness.Session.SyncAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.Status);
        Assert.Equal(AccountStatus.Revoked, harness.State.Status);
        await harness.RestartAsync();

        Assert.Equal(AccountStatus.Revoked, harness.State.Status);
        Assert.Single(harness.State.Diary);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.SaveViewingAsync(TestData.Visit()));

        harness.Server.Identity = TestData.User with { Credential = "rotated-credential" };
        await harness.Session.AuthenticateAsync(TestData.User.RecoveryCode);
        await harness.Session.SyncAsync();

        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
        Assert.Equal("rotated-credential", harness.Vault.Identity!.Credential);
    }

    [Fact]
    public async Task CreatingACircleAdoptsItAndSharesNewVisits()
    {
        await using var harness = await Harness.CreateAsync();

        await harness.Session.CreateGroupAsync(" Friday crew ", " Alex ");
        var id = await harness.Session.SaveViewingAsync(TestData.Visit(share: true));
        await harness.Session.SyncAsync();

        Assert.Equal("Friday crew", harness.State.Group!.Name);
        Assert.True(harness.State.IsOwner);
        Assert.Equal("group-new", harness.Server.Viewings[id].GroupId);
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.CreateGroupAsync("", "Alex"));
    }

    [Fact]
    public async Task OwnerCanRenameTheCircle()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.CreateGroupAsync("Friday crew", "Alex");

        await harness.Session.RenameGroupAsync("  Saturday crew ");

        Assert.Equal("Saturday crew", harness.State.Group!.Name);
        Assert.Equal("Saturday crew", harness.Server.Group!.Name);
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.RenameGroupAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.RenameGroupAsync(new string('x', 81)));
    }

    [Fact]
    public async Task DeletingTheIdentityErasesTheCredentialAndLocalDiary()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());

        await harness.Session.DeleteIdentityAsync();

        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
        Assert.Null(harness.Vault.Identity);
        Assert.False(await harness.Session.Store.HasDataAsync(TestData.User.IdentityId));
        Assert.Equal(new AccountRecord(null, null, false), await harness.Session.Store.LoadAccountAsync());
    }

    [Fact]
    public async Task RejectedDeletionKeepsTheIdentity()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.CreateGroupAsync("Friday crew", "Alex");

        var error = await Assert.ThrowsAsync<ApiException>(() => harness.Session.DeleteIdentityAsync());

        Assert.Equal(HttpStatusCode.Conflict, error.Status);
        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.Equal(TestData.User, harness.Vault.Identity);
        Assert.Null((await harness.Session.Store.LoadAccountAsync()).PendingDeletionId);
    }

    [Fact]
    public async Task LostDeletionResponseFinishesOnTheNextRejectedCredential()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.LoseResponse = r => r.Method == HttpMethod.Delete && r.Path == "me";

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.DeleteIdentityAsync());

        Assert.Equal(AccountStatus.Active, harness.State.Status);
        Assert.Equal(TestData.User.IdentityId, (await harness.Session.Store.LoadAccountAsync()).PendingDeletionId);
        harness.Server.LoseResponse = null;

        await harness.Session.SyncAsync();

        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
        Assert.Null(harness.Vault.Identity);
        Assert.False(await harness.Session.Store.HasDataAsync(TestData.User.IdentityId));
        Assert.Null(harness.State.Sync.LastError);
        Assert.Null((await harness.Session.Store.LoadAccountAsync()).PendingDeletionId);
    }

    [Fact]
    public async Task RetryingALostDeletionFinishesLocally()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.LoseResponse = r => r.Method == HttpMethod.Delete && r.Path == "me";
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.DeleteIdentityAsync());
        harness.Server.LoseResponse = null;

        await harness.Session.DeleteIdentityAsync();

        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
        Assert.Null(harness.Vault.Identity);
    }

    [Fact]
    public async Task DeletionInterruptedAfterTheVaultWasClearedCompletesOnRestart()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Session.Store.BeforeCommit = operation =>
        {
            if (operation == "delete-identity") throw new IOException("Process killed.");
        };

        await Assert.ThrowsAsync<StorageException>(() => harness.Session.DeleteIdentityAsync());
        Assert.Null(harness.Vault.Identity);
        harness.Session.Store.BeforeCommit = null;
        await harness.RestartAsync();

        Assert.Equal(AccountStatus.Onboarding, harness.State.Status);
        Assert.False(await harness.Session.Store.HasDataAsync(TestData.User.IdentityId));
        Assert.Empty(harness.State.OrphanedDiaries);
        Assert.Equal(new AccountRecord(null, null, false), await harness.Session.Store.LoadAccountAsync());
    }

    [Fact]
    public async Task UnconfirmedDeletionIsDroppedOnceTheIdentityAuthenticatesAgain()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.Offline = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.DeleteIdentityAsync());
        harness.Server.Offline = false;

        await harness.Session.SyncAsync();
        Assert.Null((await harness.Session.Store.LoadAccountAsync()).PendingDeletionId);
        harness.Server.ValidCredential = false;
        await Assert.ThrowsAsync<ApiException>(() => harness.Session.SyncAsync());

        Assert.Equal(AccountStatus.Revoked, harness.State.Status);
        Assert.Equal(TestData.User, harness.Vault.Identity);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
    }
}
