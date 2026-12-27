namespace TheaterLog.Client.Tests;

public sealed class DemoModeTests
{
    private static Task<ClientSession> CreateAsync() =>
        ClientSession.CreateDemoAsync(new ManualClock(TestData.Start), automaticSync: false);

    [Fact]
    public async Task StartsSignedInWithSampleDiaryCircleAndFeed()
    {
        await using var session = await CreateAsync();
        var state = session.State;

        Assert.True(session.IsDemo);
        Assert.True(state.IsDemo);
        Assert.Equal(AccountStatus.Active, state.Status);
        Assert.Equal("Movie Night Crew", state.Group!.Name);
        Assert.True(state.IsOwner);
        Assert.Equal(DemoCatalog.Viewings(TestData.Start).Count, state.Diary.Count);
        Assert.Equal([129, 329865], state.Favorites);
        Assert.Equal(0, state.PendingCount);
        Assert.Empty(state.Attention);
        Assert.Contains(state.Feed, f => f.DisplayName == "Sam");
        Assert.DoesNotContain(state.Feed, f => f.Id == "demo-alex-everything");
    }

    [Fact]
    public async Task SampleCatalogSupportsSearchDetailsAndCircleStats()
    {
        await using var session = await CreateAsync();

        var results = await session.SearchAsync("tide");
        var details = await session.MovieAsync(129);
        var stats = await session.StatsAsync(329865);

        Assert.Equal("Tideglass", Assert.Single(results.Items).Title);
        Assert.True(details!.HasDetails());
        Assert.Equal(DemoCatalog.Movies.Count, (await session.UpcomingAsync()).Items.Count);
        Assert.Equal(4.75, stats!.AverageRating);
        Assert.Equal(["Alex", "Priya", "Sam"], stats.Seen.Select(m => m.DisplayName).Order());
        Assert.Equal("Jordan", Assert.Single(stats.NotSeen).DisplayName);
    }

    [Fact]
    public async Task LoggingSharingAndDeletingFlowsThroughTheDemoCircle()
    {
        await using var session = await CreateAsync();
        var deepDream = DemoCatalog.Movies.Single(m => m.Id == 27205);

        var id = await session.SaveViewingAsync(new ViewingInput(null, deepDream, TestData.Start, 9, "amazing", "Dreams within dreams",
            "Moonbeam Picture House", Share: true));
        await session.SyncAsync();
        var first = session.State.Feed[0];
        Assert.Equal(id, first.Id);
        Assert.Equal("Alex", first.DisplayName);
        Assert.Equal(EntryStatus.Synced, session.State.Diary.Single(e => e.Id == id).Status);

        var synced = session.State.Diary.Single(e => e.Id == id).Value;
        await session.SaveViewingAsync(new ViewingInput(id, deepDream, TestData.Start, 9, "amazing", "Dreams within dreams",
            "Moonbeam Picture House", Share: false, synced.Version));
        await session.SyncAsync();
        Assert.DoesNotContain(session.State.Feed, f => f.Id == id);

        await session.DeleteViewingAsync(id);
        await session.SyncAsync();
        Assert.DoesNotContain(session.State.Diary, e => e.Id == id);
        Assert.Equal(0, session.State.PendingCount);
    }

    [Fact]
    public async Task CircleMatchesListUnloggedFourStarFavoritesAndHideNewLocalLogsImmediately()
    {
        await using var session = await CreateAsync();

        var page = await session.CircleMatchesAsync();

        // Sam's 4.5 for Tideglass and Jordan's for Blue Hour are hidden because Alex logged both films.
        var match = Assert.Single(page!.Items);
        Assert.Equal("Winter Platform", match.Movie.Title);
        Assert.Equal("Priya \u26055", CircleMatchPresentation.Attribution(match));
        Assert.Equal("Rated 5 stars by Priya", CircleMatchPresentation.AccessibilityText(match));

        // A private, unsynced log hides the match before the server knows about it.
        await session.SaveViewingAsync(new ViewingInput(null, match.Movie, TestData.Start, 4, null, null, null, Share: false));
        Assert.Empty(CircleMatchPresentation.Unlogged(page.Items, session.State));
        await session.SyncAsync();
        Assert.Empty((await session.CircleMatchesAsync())!.Items);

        var several = match with { Ratings = [new("a", "Ana", 10), new("b", "Ben", 9), new("c", "Cy", 8)] };
        Assert.Equal("Ana \u26055 · Ben \u26054.5 +1 more", CircleMatchPresentation.Attribution(several));
    }

    [Fact]
    public async Task RecentVenuesSkipHomeAndGenericCinema()
    {
        await using var session = await CreateAsync();
        var movie = DemoCatalog.Movies[0];
        var id = await session.SaveViewingAsync(new ViewingInput(null, movie, TestData.Start, null, null, null,
            DiaryMath.NormalizeVenue(true, "Moonbeam Picture House", " Grandma's projector "), Share: false));

        var venues = session.State.RecentVenues();
        var location = session.State.Diary.Single(entry => entry.Id == id).Value.Location;

        Assert.Equal("At home · Grandma's projector", location);
        Assert.True(DiaryMath.IsHome(location));
        Assert.Equal("Grandma's projector", DiaryMath.HomeDetailFor(location));
        Assert.Equal(DiaryMath.HomeLocation, DiaryMath.NormalizeVenue(true, null, "  "));
        Assert.Null(DiaryMath.HomeDetailFor("Netflix"));
        Assert.Contains("Moonbeam Picture House", venues);
        Assert.Contains("Lantern Screen Theater", venues);
        Assert.DoesNotContain("Cinema", venues);
        Assert.DoesNotContain(venues, v => v.Contains("home", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ResetRestoresTheOriginalSampleData()
    {
        await using var session = await CreateAsync();
        var original = session.State.Diary.Select(e => e.Id).Order().ToList();
        await session.DeleteViewingAsync(original[0]);
        await session.SaveViewingAsync(new ViewingInput(null, DemoCatalog.Movies[^1], TestData.Start, null, null, null, null, false));
        await session.SyncAsync();

        await session.ResetDemoAsync();

        Assert.Equal(original, session.State.Diary.Select(e => e.Id).Order().ToList());
        Assert.Equal([129, 329865], session.State.Favorites);
        Assert.Empty(session.State.Outbox);
        Assert.Equal(AccountStatus.Active, session.State.Status);
    }

    [Fact]
    public async Task AccountAndCircleAdministrationIsDisabled()
    {
        await using var session = await CreateAsync();

        Assert.Equal(DemoBackend.AdministrationMessage,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.AuthenticateAsync())).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteIdentityAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CreateGroupAsync("Other", "Alex"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.LeaveGroupAsync(deleteGroup: false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetInviteAsync(enabled: false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RenameGroupAsync("Other"));
        Assert.Equal("Movie Night Crew", session.State.Group!.Name);
    }

    [Fact]
    public async Task ExportExcludesDemoCredentials()
    {
        await using var session = await CreateAsync();

        var export = session.Export();

        Assert.Contains("Tideglass", export);
        Assert.DoesNotContain(DemoBackend.Identity.Credential, export);
        Assert.DoesNotContain(DemoBackend.Identity.RecoveryCode, export);
    }
}
