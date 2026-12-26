using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class WrappedTests
{
    private static readonly TimeSpan Eastern = TimeSpan.FromHours(-5);

    [Fact]
    public async Task CircleWrappedCountsLiveSharedVisitsInTheCallersLocalYear()
    {
        var f = new Fixture();
        f.Clock.Now = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var me = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(me.IdentityId, "Cinema", "Me");
        var sam = await f.Directory.CreateIdentity();
        var samGroup = await f.Directory.JoinGroup(sam.IdentityId, group.JoinCode!, "Sam");
        var jo = await f.Directory.CreateIdentity();
        var joGroup = await f.Directory.JoinGroup(jo.IdentityId, group.JoinCode!, "Jo");
        async Task<Viewing> Log(string who, Group? share, int movie, string seen, int? rating, string? location, string? reaction = "liked")
        {
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            return await f.Diary.Put(who, Security.Id(), f.Input(share, rating) with
            {
                MovieId = movie, SeenDate = DateTimeOffset.Parse(seen), Location = location, Reaction = reaction
            });
        }

        var samFirst = await Log(sam.IdentityId, samGroup, 1, "2026-03-10T12:00:00Z", 9, "AMC Lincoln", "amazing");
        await Log(sam.IdentityId, samGroup, 1, "2026-03-20T12:00:00Z", 10, "At home · Netflix", "amazing");
        await Log(sam.IdentityId, samGroup, 2, "2027-01-01T03:00:00Z", 6, "Regal");       // Dec 31 at UTC-5
        var lastYear = await Log(sam.IdentityId, samGroup, 3, "2026-01-01T03:00:00Z", 10, "Regal"); // Dec 31, 2025 at UTC-5
        await Log(sam.IdentityId, null, 4, "2026-05-01T12:00:00Z", 10, "Regal");          // private visits never count
        var joVisit = await Log(jo.IdentityId, joGroup, 1, "2026-03-12T12:00:00Z", 8, "amc lincoln");
        await Log(me.IdentityId, group, 5, "2026-07-04T12:00:00Z", 10, "Cinema", null);
        var unshared = await Log(jo.IdentityId, joGroup, 6, "2026-08-01T12:00:00Z", 10, "Regal");
        f.Clock.Now = f.Clock.Now.AddSeconds(1);
        await f.Diary.Put(jo.IdentityId, unshared.Id, f.Input(null, 10, unshared.Version) with
        {
            MovieId = 6, SeenDate = unshared.SeenDate
        });
        await f.Groups.React(me.IdentityId, group.Id, sam.IdentityId, samFirst.Id, "popcorn");
        await f.Groups.React(jo.IdentityId, group.Id, sam.IdentityId, samFirst.Id, "heart");
        await f.Groups.React(me.IdentityId, group.Id, sam.IdentityId, lastYear.Id, "clap");
        await f.Groups.Comment(jo.IdentityId, group.Id, sam.IdentityId, samFirst.Id, Security.Id(), "So good");
        await f.Groups.Comment(me.IdentityId, group.Id, jo.IdentityId, joVisit.Id, Security.Id(), "Agreed");

        var wrapped = await f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 2026, -300);

        Assert.Equal(2026, wrapped.Year);
        Assert.Equal(5, wrapped.Visits);
        Assert.Equal(3, wrapped.Films);
        Assert.Equal([0, 0, 3, 0, 0, 0, 1, 0, 0, 0, 0, 1], wrapped.Months);
        Assert.Equal((4, 1), (wrapped.CinemaVisits, wrapped.HomeVisits));
        Assert.Equal([("AMC Lincoln", 2), ("Regal", 1)], wrapped.Cinemas.Select(c => (c.Name, c.Count)));
        Assert.Equal([("Netflix", 1)], wrapped.HomeWays.Select(c => (c.Name, c.Count)));
        Assert.Equal([5, 1, 2], wrapped.TopRated.Select(t => t.Movie.Id));
        Assert.Equal((4.5, 2, 2, 3), (wrapped.TopRated[1].AverageRating!.Value, wrapped.TopRated[1].Ratings,
            wrapped.TopRated[1].Viewers, wrapped.TopRated[1].Visits));
        Assert.Equal("Movie 5", wrapped.TopRated[0].Movie.Title);
        Assert.Equal([1], wrapped.MostWatched.Select(t => t.Movie.Id));
        Assert.Equal([("Sam", 3, 2), ("Me", 1, 1), ("Jo", 1, 1)], wrapped.Members.Select(m => (m.DisplayName, m.Visits, m.Films)));
        Assert.Equal(1, wrapped.Members[0].Favorite?.Id);
        Assert.Equal([("amazing", 2), ("liked", 2)], wrapped.Reactions.Select(r => (r.Name, r.Count)));
        Assert.Equal((1, "Sam"), (wrapped.First!.Movie.Id, wrapped.First.DisplayName));
        Assert.Equal(2, wrapped.Latest!.Movie.Id);
        Assert.Null(wrapped.Minutes);
        Assert.Null(wrapped.Genres);
        Assert.Equal((2, 2), (wrapped.EmojiReactions, wrapped.Replies));
        Assert.Equal(samFirst.Id, wrapped.MostTalkedAbout?.Id);
        Assert.Equal(2, wrapped.MostTalkedAbout!.Reactions.Count);
        Assert.Single(wrapped.MostTalkedAbout.Comments);

        // A departed member's visits, reactions and replies stop counting.
        await f.Directory.Leave(jo.IdentityId, group.Id);
        var after = await f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 2026, -300);
        Assert.Equal(4, after.Visits);
        Assert.Equal([("Sam", 3), ("Me", 1)], after.Members.Select(m => (m.DisplayName, m.Visits)));
        Assert.Equal((1, 0), (after.EmojiReactions, after.Replies));

        // The UTC offset decides which year a boundary visit belongs to.
        var utc = await f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 2026, 0);
        Assert.Contains(3, utc.TopRated.Select(t => t.Movie.Id));
        Assert.DoesNotContain(2, utc.TopRated.Select(t => t.Movie.Id));
    }

    [Fact]
    public async Task CircleWrappedRejectsStaleMembershipsAndInvalidYears()
    {
        var f = new Fixture();
        var me = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(me.IdentityId, "Cinema", "Me");
        var outsider = await f.Directory.CreateIdentity();

        var empty = await f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 2026, 0);
        Assert.Equal(0, empty.Visits);
        Assert.Equal(12, empty.Months.Count);
        Assert.Null(empty.MostTalkedAbout);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Wrapped(me.IdentityId, group.Id, Security.Id(), 2026, 0))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 1800, 0))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Wrapped(me.IdentityId, group.Id, group.MembershipId, 2026, 900))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Wrapped(outsider.IdentityId, group.Id, group.MembershipId, 2026, 0))).Status);
    }

    [Fact]
    public void DiaryTotalsIncludeKnownRuntimesAndGenresPerVisit()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("eastern", Eastern, "eastern", "eastern");
        var movies = new Dictionary<int, Movie>
        {
            [1] = new(1, "One", "", null, null, null, 120, ["Drama", "Comedy"]),
            [2] = new(2, "Two", "", null, null, null, 90, ["drama"]),
            [3] = new(3, "Three", "", null, null, null)
        };
        WrappedVisit Visit(int movie, string seen, int? rating, string? location) =>
            new("me", "You", Guid.NewGuid().ToString(), movie, DateTimeOffset.Parse(seen), rating, null, null, location, DateTimeOffset.Parse(seen));

        var wrapped = WrappedMath.Compute(2026, zone, [
            Visit(1, "2026-02-01T12:00:00Z", 8, "At home"),
            Visit(1, "2026-02-02T12:00:00Z", 10, "Home"),
            Visit(2, "2026-02-03T12:00:00Z", null, null),
            Visit(3, "2026-02-04T12:00:00Z", 4, "Cinema"),
            Visit(2, "2025-06-01T12:00:00Z", 10, null)
        ], id => movies[id], members: false);

        Assert.Equal(330, wrapped.Minutes);
        Assert.Equal([("Drama", 3), ("Comedy", 2)], wrapped.Genres!.Select(g => (g.Name, g.Count)));
        Assert.Equal((2, 2), (wrapped.CinemaVisits, wrapped.HomeVisits));
        Assert.Empty(wrapped.Cinemas);
        Assert.Empty(wrapped.HomeWays);
        Assert.Empty(wrapped.Members);
        Assert.Equal([(1, 5.0, 2)], wrapped.TopRated.Take(1).Select(t => (t.Movie.Id, t.AverageRating!.Value, t.Visits)));
        Assert.Equal(3, wrapped.RatedVisits);
        Assert.Equal(11 / 3.0, wrapped.AverageRating!.Value, 6);
    }
}
