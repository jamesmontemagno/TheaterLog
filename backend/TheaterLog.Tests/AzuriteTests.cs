using Azure.Data.Tables;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class AzuriteTests
{
    [AzuriteFact]
    public async Task AnalyticsProjectionsSurviveIdentityReplacementsAndDisappearWithTheSourceRows()
    {
        var connection = Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") ?? "UseDevelopmentStorage=true";
        var table = new TableClient(connection, "TheaterLogAnalytics" + Guid.NewGuid().ToString("N"));
        await table.CreateIfNotExistsAsync();
        try
        {
            var store = new TableStore(table);
            var f = new Fixture(store);
            var owner = await f.Directory.CreateIdentity();
            var member = await f.Directory.CreateIdentity();
            var key = "i_" + member.IdentityId;
            var original = (await store.Get("directory", key))!;
            await store.Commit("directory", [Write.Put(key, original.As<IdentityState>() with { AutomatedTest = true }, original.ETag)]);
            var group = await f.Directory.CreateGroup(owner.IdentityId, "Friday", "Owner");
            await f.Directory.JoinGroup(member.IdentityId, group.JoinCode!, "Guest");
            await f.Directory.Recover(member.RecoveryCode);
            var tagged = await table.GetEntityAsync<TableEntity>("directory", key, ["AutomatedTest"]);
            Assert.True(tagged.Value.GetBoolean("AutomatedTest"));
            var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
            var comment = Security.Id();
            await f.Groups.Comment(member.IdentityId, group.Id, owner.IdentityId, log.Id, comment, "Reply");
            await f.Groups.React(member.IdentityId, group.Id, owner.IdentityId, log.Id, ReactionKinds.Popcorn);
            var roster = (await store.Get("directory", "g_" + group.Id))!.As<GroupState>().Members;
            string[] incarnations = [roster.Single(m => m.IdentityId == member.IdentityId).MembershipId, group.Id,
                roster.Single(m => m.IdentityId == owner.IdentityId).MembershipId];
            string[] columns = ["CommentAuthorId", "AuthorMembershipId", "GroupId", "OwnerMembershipId"];
            var commentKey = $"c_{log.Id}_{comment}";
            var reply = (await table.GetEntityAsync<TableEntity>(owner.IdentityId, commentKey, columns)).Value;
            Assert.Equal<string?>([member.IdentityId, .. incarnations], columns.Select(reply.GetString));
            var reactionKey = $"k_{log.Id}_{member.IdentityId}";
            var reaction = (await table.GetEntityAsync<TableEntity>(owner.IdentityId, reactionKey, columns)).Value;
            Assert.Equal<string?>([null, .. incarnations], columns.Select(reaction.GetString));
            await f.Groups.DeleteComment(member.IdentityId, group.Id, owner.IdentityId, log.Id, comment);
            await f.Directory.DeleteIdentity(member.IdentityId);
            Assert.Null(await store.Get("directory", key));
            Assert.Null(await store.Get(owner.IdentityId, commentKey));
        }
        finally { await table.DeleteAsync(); }
    }

    [AzuriteFact]
    public async Task ConcurrentCircleChangesPreserveBothDirectoryProjections()
    {
        var connection = Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") ?? "UseDevelopmentStorage=true";
        var table = new TableClient(connection, "TheaterLogCircles" + Guid.NewGuid().ToString("N"));
        await table.CreateIfNotExistsAsync();
        try
        {
            var directory = new Fixture(new TableStore(table)).Directory;
            var owner = (await directory.CreateIdentity()).IdentityId;
            var member = (await directory.CreateIdentity()).IdentityId;
            var first = await directory.CreateGroup(owner, "First", "Owner");
            var second = await directory.CreateGroup(owner, "Second", "Owner");
            await Task.WhenAll(directory.JoinGroup(member, first.JoinCode!, "A"), directory.JoinGroup(member, second.JoinCode!, "B"));
            Assert.Equal(2, (await directory.Me(member)).Groups!.Count);
            await directory.DeleteGroup(owner, first.Id);
            Assert.Equal(second.Id, Assert.Single((await directory.Me(member)).Groups!).Id);
            await directory.DeleteIdentity(member);
            Assert.Equal(owner, Assert.Single((await directory.GetGroup(owner, second.Id)).Members).IdentityId);
        }
        finally { await table.DeleteAsync(); }
    }

    [AzuriteFact]
    public async Task PushOutboxRegistrationAndDeliveryUseRealConditionalTableTransactions()
    {
        var connection = Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") ?? "UseDevelopmentStorage=true";
        var table = new TableClient(connection, "TheaterLogPushTest" + Guid.NewGuid().ToString("N"));
        await table.CreateIfNotExistsAsync();
        try
        {
            var store = new TableStore(table);
            var f = new Fixture(store);
            var owner = await f.Directory.CreateIdentity();
            var recipient = await f.Directory.CreateIdentity();
            var group = await f.Directory.CreateGroup(owner.IdentityId, "Push test", "Owner");
            var joined = await f.Directory.JoinGroup(recipient.IdentityId, group.JoinCode!, "Recipient");
            var sender = new IntegrationSender();
            var devices = new PushService(store, sender, f.Clock);
            var user = await f.Directory.Authenticate("Bearer " + recipient.Credential);
            var input = new PutPushDevice("fcmV1", "synthetic-token", group.Id, joined.MembershipId, true, true, true);
            await devices.Register(user, input);
            await devices.Register(await f.Directory.Authenticate("Bearer " + owner.Credential),
                new("fcmV1", "owner-token", group.Id, group.MembershipId, false, false, true, Reactions: true));
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            var viewingInput = f.Input(group);
            var logId = Security.Id();
            await Task.WhenAll(f.Diary.Put(owner.IdentityId, logId, viewingInput), f.Diary.Put(owner.IdentityId, logId, viewingInput));
            await new WishlistService(store, f.Directory, new FakeMovies(), f.Clock).Put(owner.IdentityId, group.Id, 42,
                new(group.MembershipId, true, null, Security.Id()));
            await f.Groups.Comment(recipient.IdentityId, group.Id, owner.IdentityId, logId, Security.Id(), "A real-table reply.");
            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                f.Groups.React(recipient.IdentityId, group.Id, owner.IdentityId, logId, ReactionKinds.Popcorn)));
            Assert.Equal(4, (await store.Query(owner.IdentityId, "pn_", "pn`", 10)).Count);
            var worker = new PushWorker(store, sender, devices, f.Clock, new FakeMovies());
            await worker.Deliver(owner.IdentityId);
            Assert.Equal(4, sender.Sends);
            Assert.Empty(await store.Query(owner.IdentityId, "pn_", "pn`", 10));
            await devices.Register(user, input with { GroupId = null, MembershipId = null, Logs = false, Wishlist = false, Replies = false });
            Assert.Empty(await store.Query("directory", PushService.DevicePrefix(recipient.IdentityId),
                PushService.DevicePrefix(recipient.IdentityId) + "~", 10));
            Assert.Null(await store.Get("directory", PushService.ClaimKey(input)));
        }
        finally { await table.DeleteAsync(); }
    }

    private sealed class IntegrationSender : IPushSender
    {
        public bool Enabled => true;
        public int Sends { get; private set; }
        public Task Send(PutPushDevice device, PushEvent notification, string body) { Sends++; return Task.CompletedTask; }
    }

    [AzuriteFact]
    public async Task RealTableTransactionsAndPagination()
    {
        var connection = Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") ?? "UseDevelopmentStorage=true";
        var table = new TableClient(connection, "TheaterLogTest" + Guid.NewGuid().ToString("N"));
        await table.CreateIfNotExistsAsync();
        try
        {
            var store = new TableStore(table);
            var f = new Fixture(store);
            var user = await f.Directory.CreateIdentity();
            var group = await f.Directory.CreateGroup(user.IdentityId, "Azurite", "Tester");
            var first = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group));
            var secondInput = f.Input(group) with { Review = "TEXT_TO_ERASE", Location = "LOCATION_TO_ERASE" };
            var second = await f.Diary.Put(user.IdentityId, Security.Id(), secondInput);
            var retryInput = f.Input(group, version: first.Version);
            var retries = await Task.WhenAll(f.Diary.Put(user.IdentityId, first.Id, retryInput), f.Diary.Put(user.IdentityId, first.Id, retryInput));
            Assert.Equal(retries[0], retries[1]);
            first = retries[0];
            var firstPage = await f.Diary.Diary(user.IdentityId, null, 1);
            var secondPage = await f.Diary.Diary(user.IdentityId, firstPage.NextCursor, 1);
            Assert.NotEqual(firstPage.Items[0].Id, secondPage.Items[0].Id);
            Assert.Null(secondPage.NextCursor);
            var feed = await f.Groups.Feed(user.IdentityId, group.Id, null, 1);
            Assert.NotNull(feed.NextCursor);
            Assert.Single((await f.Groups.Feed(user.IdentityId, group.Id, feed.NextCursor, 1)).Items);
            var wishlist = new WishlistService(store, f.Directory, new FakeMovies());
            var share = new PutWishlist(group.MembershipId, true, null, Security.Id());
            var wishlistRetries = await Task.WhenAll(
                wishlist.Put(user.IdentityId, group.Id, 42, share),
                wishlist.Put(user.IdentityId, group.Id, 42, share));
            Assert.Equal(wishlistRetries[0], wishlistRetries[1]);
            await wishlist.Put(user.IdentityId, group.Id, 43, share with { MutationId = Security.Id() });
            var wishlistPage = await wishlist.Page(user.IdentityId, group.Id, group.MembershipId, null, 1);
            Assert.Single(wishlistPage.Items);
            Assert.NotNull(wishlistPage.NextCursor);
            Assert.Equal(43, Assert.Single((await wishlist.Page(user.IdentityId, group.Id, group.MembershipId, wishlistPage.NextCursor, 1)).Items).Movie.Id);
            var staleHead = await store.Get(user.IdentityId, "h");
            var updated = await f.Diary.Put(user.IdentityId, first.Id, f.Input(group, 10, first.Version));
            var stats = await f.Groups.Stats(user.IdentityId, group.Id, 42);
            Assert.Equal(2, stats.Reviews.Count);
            await f.Diary.Delete(user.IdentityId, second.Id, new(second.Version, Security.Id()));
            var sync = await f.Diary.Sync(user.IdentityId, null, 100);
            Assert.Equal(5, sync.Items.Count);
            Assert.True(sync.Items[^1].Deleted);
            var receipt = await f.Diary.Put(user.IdentityId, second.Id, secondInput);
            Assert.True(receipt.Deleted);
            Assert.Null(receipt.Review);
            Assert.All(await store.Query(user.IdentityId, "", "~", 100), row =>
            {
                Assert.DoesNotContain("TEXT_TO_ERASE", row.Value);
                Assert.DoesNotContain("LOCATION_TO_ERASE", row.Value);
            });
            Assert.Empty(await store.Query("directory", "q_", "q`", 100));
            await Assert.ThrowsAsync<ApiException>(() => store.Commit(user.IdentityId, [Write.Put("h", new Head(999), staleHead!.ETag)]));
            Assert.Equal(updated.Id, (await f.Diary.Diary(user.IdentityId, null, 10)).Items.Single().Id);
            await f.Directory.DeleteGroup(user.IdentityId, group.Id);
            await f.Directory.DeleteIdentity(user.IdentityId);
            Assert.Single(await store.Query(user.IdentityId, "", "~", 100));
            await store.Commit("movies", [
                Write.Put("expired", new CacheValue("{}", f.Clock.Now.AddSeconds(-1))),
                Write.Put("fresh", new CacheValue("{}", f.Clock.Now.AddHours(1)))
            ]);
            await new MovieCacheMaintenance(store, f.Clock).Cleanup();
            Assert.Null(await store.Get("movies", "expired"));
            Assert.NotNull(await store.Get("movies", "fresh"));
        }
        finally { await table.DeleteAsync(); }
    }
}

public sealed class AzuriteFactAttribute : FactAttribute
{
    public AzuriteFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AZURITE_TESTS") != "true" &&
            Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") is null)
            Skip = "Set AZURITE_TESTS=true to run real Azure Tables integration tests against development storage.";
    }
}
