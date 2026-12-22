using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class PushTests
{
    [Fact]
    public async Task OnlyNewSharedLogsAndWishlistTransitionsEnqueueAtomicallyAndReplayOnce()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Crew", "Owner");
        var privateLog = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input());
        await f.Diary.Put(owner.IdentityId, privateLog.Id, f.Input(group, version: privateLog.Version));
        var input = f.Input(group);
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), input);
        await f.Diary.Put(owner.IdentityId, log.Id, input);
        await f.Diary.Put(owner.IdentityId, log.Id, f.Input(group, version: log.Version));
        var wishlist = new WishlistService(f.Store, f.Directory, new FakeMovies(), f.Clock);
        var add = new PutWishlist(group.MembershipId, true, null, Security.Id());
        var state = await wishlist.Put(owner.IdentityId, group.Id, 42, add);
        await wishlist.Put(owner.IdentityId, group.Id, 42, add);
        await wishlist.Put(owner.IdentityId, group.Id, 42, add with { ExpectedVersion = state.Version, MutationId = Security.Id() });
        var events = await f.Store.Query(owner.IdentityId, "pn_", "pn`", 100);
        Assert.Equal(2, events.Count);
        Assert.Contains(events, r => r.As<PushEvent>().Kind == "log");
        Assert.Contains(events, r => r.As<PushEvent>().Kind == "wishlist");
        Assert.All(events, r => Assert.DoesNotContain("Good movie", r.Value));
    }

    [Fact]
    public async Task RecipientsAreOtherCurrentMembersWithIndependentPerTypeConsent()
    {
        var h = await Setup();
        await Register(h, h.Owner, h.Group, 'b', logs: true, wishlist: true);
        await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
        await Register(h, h.Member, h.Joined, 'c', logs: false, wishlist: true);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await new WishlistService(h.F.Store, h.F.Directory, new FakeMovies(), h.F.Clock).Put(
            h.Owner.IdentityId, h.Group.Id, 42, new(h.Group.MembershipId, true, null, Security.Id()));
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(2, h.Sender.Accepted.Count);
        Assert.Contains(h.Sender.Accepted, n => n.Device.Token == new string('a', 64) && n.Event.Kind == "log" &&
            n.Body == "Owner just logged Movie 42.");
        Assert.Contains(h.Sender.Accepted, n => n.Device.Token == new string('c', 64) && n.Event.Kind == "wishlist" &&
            n.Body == "Owner added Movie 42 to your circle wishlist.");
        Assert.DoesNotContain(h.Sender.Accepted, n => n.Device.Token == new string('b', 64));
    }

    [Fact]
    public async Task RepliesAreAtomicallyQueuedIdempotentAndDeliveredOnlyToOtherReplyOptedInMembers()
    {
        var h = await Setup();
        var other = await h.F.Directory.CreateIdentity();
        var otherGroup = await h.F.Directory.JoinGroup(other.IdentityId, h.Group.JoinCode!, "Other");
        await Register(h, h.Owner, h.Group, 'b', logs: false, wishlist: false, replies: true);
        await Register(h, h.Member, h.Joined, 'a', logs: false, wishlist: false, replies: true);
        await Register(h, other, otherGroup, 'c', logs: false, wishlist: false, replies: true);

        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        var replyId = Security.Id();
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, replyId, "A great movie.");
        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, replyId, "A great movie.");

        var firstEvents = (await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 100))
            .Select(row => row.As<PushEvent>()).Where(notification => notification.Kind == "reply").ToArray();
        var firstEvent = Assert.Single(firstEvents);
        Assert.Equal(h.Member.IdentityId, firstEvent.ActorIdentityId);
        Assert.Equal(h.Owner.IdentityId, firstEvent.SourceOwnerId);
        Assert.Equal(log.Id, firstEvent.SourceId);
        Assert.Equal(replyId, firstEvent.SourceVersion);
        Assert.DoesNotContain(firstEvent.Recipients, recipient => recipient.IdentityId == h.Member.IdentityId);

        var secondLog = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, secondLog.Id, replyId, "Another visit.");
        var replyEvents = (await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 100))
            .Select(row => row.As<PushEvent>()).Where(notification => notification.Kind == "reply").ToArray();
        Assert.Equal(2, replyEvents.Length);
        Assert.NotEqual(replyEvents[0].Id, replyEvents[1].Id);

        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(4, h.Sender.Accepted.Count);
        Assert.DoesNotContain(h.Sender.Accepted, sent => sent.Device.Token == new string('a', 64));
        Assert.All(h.Sender.Accepted, sent =>
        {
            Assert.Equal("reply", sent.Event.Kind);
            Assert.Equal(sent.Device.Token[0] == 'b'
                ? "Member replied to your log for Movie 42."
                : "Member replied to Owner's log for Movie 42.", sent.Body);
        });
    }

    [Fact]
    public async Task ReactionAlertsUseTheLiveEmojiAndOnlyReachTheOptedInLogOwner()
    {
        var h = await Setup();
        var other = await h.F.Directory.CreateIdentity();
        var otherGroup = await h.F.Directory.JoinGroup(other.IdentityId, h.Group.JoinCode!, "Other");
        await Register(h, h.Owner, h.Group, 'a', false, false, reactions: true);
        await Register(h, h.Owner, h.Group, 'b', false, false, replies: true);
        await Register(h, h.Member, h.Joined, 'c', false, false, reactions: true);
        await Register(h, other, otherGroup, 'd', false, false, reactions: true);
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        Task React(string kind) => h.F.Groups.React(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, kind);
        await React(ReactionKinds.Clap);
        await React(ReactionKinds.Clap);
        await React(ReactionKinds.Popcorn);

        await h.Worker.Deliver(h.Owner.IdentityId);
        var sent = Assert.Single(h.Sender.Accepted);
        Assert.Equal(new string('a', 64), sent.Device.Token);
        Assert.Equal("reaction", sent.Event.Kind);
        Assert.Equal("Member reacted 🍿 to your log for Movie 42.", sent.Body);
        using var apple = JsonDocument.Parse(NotificationHubSender.Payload("apple", sent.Event, sent.Body, h.F.Clock.Now));
        Assert.Equal(sent.Body, apple.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
        using var fcm = JsonDocument.Parse(NotificationHubSender.Payload("fcmV1", sent.Event, sent.Body, h.F.Clock.Now));
        Assert.Equal(sent.Body, fcm.RootElement.GetProperty("message").GetProperty("notification").GetProperty("body").GetString());
        await React(ReactionKinds.Heart);
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedReactionDoesNotDeliverEvenIfTheSameEmojiIsAddedAgain(bool reAdd)
    {
        var h = await Setup();
        await Register(h, h.Owner, h.Group, 'a', false, false, reactions: true);
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        Task React(string? kind) => h.F.Groups.React(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, kind);
        await React(ReactionKinds.Heart);
        await React(null);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        if (reAdd) await React(ReactionKinds.Heart);

        await h.Worker.Deliver(h.Owner.IdentityId);
        if (reAdd) Assert.Equal(h.F.Clock.Now, Assert.Single(h.Sender.Accepted).Event.CreatedAt);
        else Assert.Empty(h.Sender.Accepted);
    }

    [Fact]
    public async Task RegistrationRefreshDuringMovieLookupRetriesWithoutLosingDelivery()
    {
        var movies = new DeliveryMovies();
        var h = await Setup(movies: movies);
        await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        movies.Lookup = async id =>
        {
            h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
            await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
            return await new FakeMovies().Get(id);
        };

        await h.Worker.Deliver(h.Owner.IdentityId);

        Assert.Empty(h.Sender.Accepted);
        var pending = Assert.Single(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 5)).As<PushEvent>();
        movies.Lookup = new FakeMovies().Get;
        h.F.Clock.Now = pending.NextAttempt;

        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal("Owner just logged Movie 42.", Assert.Single(h.Sender.Accepted).Body);
        Assert.Empty(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 5));
    }

    [Fact]
    public async Task OptOutDuringMovieLookupPreventsDelivery()
    {
        var movies = new DeliveryMovies();
        var h = await Setup(movies: movies);
        await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        movies.Lookup = async id =>
        {
            await h.Devices.Register(await h.F.Directory.Authenticate("Bearer " + h.Member.Credential),
                new("apple", new string('a', 64), null, null, false, false));
            return await new FakeMovies().Get(id);
        };

        await h.Worker.Deliver(h.Owner.IdentityId);

        Assert.Empty(h.Sender.Accepted);
        Assert.Empty(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 5));
    }

    [Fact]
    public async Task MissingTitleStillDeliversTheActorName()
    {
        var h = await Setup(movies: new DeliveryMovies { Lookup = _ => throw ApiException.Missing() });
        await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));

        await h.Worker.Deliver(h.Owner.IdentityId);

        Assert.Equal("Owner just logged a movie.", Assert.Single(h.Sender.Accepted).Body);
    }

    [Theory]
    [InlineData("apple")]
    [InlineData("fcmV1")]
    public async Task LongUnicodeTitlesFitNativePayloads(string platform)
    {
        var glyph = char.ConvertFromUtf32(0x1F3AC);
        var title = string.Concat(Enumerable.Repeat(glyph, 1000));
        var h = await Setup(movies: new DeliveryMovies
        {
            Lookup = id => Task.FromResult(new Movie(id, title, "", null, null, null))
        });
        await Register(h, h.Member, h.Joined, 'a', logs: true, wishlist: false);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));

        await h.Worker.Deliver(h.Owner.IdentityId);

        var sent = Assert.Single(h.Sender.Accepted);
        var payload = NotificationHubSender.Payload(platform, sent.Event, sent.Body, h.F.Clock.Now);
        Assert.InRange(Encoding.UTF8.GetByteCount(payload), 1, 4096);
        Assert.Contains(string.Concat(Enumerable.Repeat(glyph, 140)), sent.Body);
        Assert.DoesNotContain('\uFFFD', sent.Body);
    }

    [Fact]
    public async Task DeletedReplyIsNotDelivered()
    {
        var h = await Setup();
        await Register(h, h.Owner, h.Group, 'b', logs: false, wishlist: false, replies: true);
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        var replyId = Security.Id();
        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, replyId, "A reply.");
        await h.F.Groups.DeleteComment(h.Owner.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, replyId);

        await h.Worker.Deliver(h.Owner.IdentityId);

        Assert.Empty(h.Sender.Accepted);
        Assert.DoesNotContain(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 10),
            row => row.As<PushEvent>().Kind == "reply");
    }

    [Fact]
    public async Task ReplyOptInDoesNotDeliverEarlierReplies()
    {
        var h = await Setup();
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, Security.Id(), "Earlier reply.");
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await Register(h, h.Owner, h.Group, 'b', logs: false, wishlist: false, replies: true);

        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Empty(h.Sender.Accepted);

        await h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id, h.Owner.IdentityId, log.Id, Security.Id(), "New reply.");
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
        Assert.Equal("reply", Assert.Single(h.Sender.Accepted).Event.Kind);
    }

    [Theory]
    [InlineData("leave")]
    [InlineData("rejoin")]
    [InlineData("withdraw")]
    [InlineData("recover")]
    [InlineData("deleteIdentity")]
    [InlineData("deleteCircle")]
    [InlineData("disable")]
    [InlineData("reassignToken")]
    public async Task RevocationAndTokenReassignmentFenceQueuedDelivery(string change)
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, true);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        switch (change)
        {
            case "leave": await h.F.Directory.Leave(h.Member.IdentityId, h.Group.Id); break;
            case "rejoin":
                await h.F.Directory.Leave(h.Member.IdentityId, h.Group.Id);
                var joined = await h.F.Directory.JoinGroup(h.Member.IdentityId, h.Group.JoinCode!, "Member");
                await Register(h, h.Member, joined, 'a', true, true);
                break;
            case "withdraw": await h.F.Directory.UnshareAll(h.Member.IdentityId, h.Group.Id); break;
            case "recover": await h.F.Directory.Recover(h.Member.RecoveryCode); break;
            case "deleteIdentity": await h.F.Directory.DeleteIdentity(h.Member.IdentityId); break;
            case "deleteCircle": await h.F.Directory.DeleteGroup(h.Owner.IdentityId, h.Group.Id); break;
            case "disable":
                await h.Devices.Register(await h.F.Directory.Authenticate("Bearer " + h.Member.Credential),
                    new("apple", new string('a', 64), null, null, false, false));
                break;
            case "reassignToken":
                var other = await h.F.Directory.CreateIdentity();
                var circle = await h.F.Directory.CreateGroup(other.IdentityId, "Other", "Other");
                await Register(h, other, circle, 'a', true, true);
                break;
        }
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Empty(h.Sender.Accepted);
    }

    [Fact]
    public async Task OptInAfterAnEventDoesNotDeliverBacklogAndRefreshPreservesConsent()
    {
        var h = await Setup();
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Empty(h.Sender.Accepted);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
    }

    [Fact]
    public async Task FailedDeliveryRetriesWithoutRepeatingSuccessfulDevices()
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await Register(h, h.Member, h.Joined, 'b', true, false);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        h.Sender.BeforeSend = (device, _) => device.Token[0] == 'b' ? throw new PushDeliveryException(503) : Task.CompletedTask;
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
        Assert.Single(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 10));
        h.Sender.BeforeSend = null;
        h.F.Clock.Now = h.F.Clock.Now.AddMinutes(2);
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(2, h.Sender.Accepted.Count);
        Assert.Single(h.Sender.Accepted, n => n.Device.Token[0] == 'a');
        Assert.Empty(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 10));
    }

    [Fact]
    public async Task ConcurrentWorkersClaimOneLeaseAndRespectTheSendBudget()
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await Register(h, h.Member, h.Joined, 'b', true, false);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Sender.BeforeSend = async (_, _) => { started.TrySetResult(); await release.Task; };
        var first = h.Worker.Deliver(h.Owner.IdentityId, 1);
        await started.Task;
        Assert.Equal(0, await h.Worker.Deliver(h.Owner.IdentityId));
        release.SetResult();
        Assert.Equal(1, await first);
        Assert.Single(h.Sender.Accepted);
        h.F.Clock.Now = h.F.Clock.Now.AddMinutes(2);
        h.Sender.BeforeSend = null;
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(2, h.Sender.Accepted.Count);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("unshare")]
    [InlineData("expire")]
    public async Task StaleSourceOrExpiredEventIsRemovedWithoutSending(string change)
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, false);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        if (change == "delete") await h.F.Diary.Delete(h.Owner.IdentityId, log.Id, new(log.Version, Security.Id()));
        if (change == "unshare") await h.F.Diary.Put(h.Owner.IdentityId, log.Id, h.F.Input(version: log.Version));
        if (change == "expire") { h.Sender.Enabled = false; h.F.Clock.Now = h.F.Clock.Now.AddDays(1); }
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Empty(h.Sender.Accepted);
        Assert.Empty(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 10));
    }

    [Fact]
    public async Task ExpiringDuringFanoutStopsFurtherDeviceSendsAtTheBoundary()
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await Register(h, h.Member, h.Joined, 'b', true, false);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        h.F.Clock.Now = h.F.Clock.Now.AddHours(24).AddSeconds(-1);
        h.Sender.BeforeSend = (_, _) => { h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1); return Task.CompletedTask; };
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
        Assert.Empty(await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 10));
    }

    [Fact]
    public async Task RegistrationIsFencedAgainstRecoveryDuringItsDirectoryCommit()
    {
        var store = new MemoryStore();
        var h = await Setup(store);
        var interrupted = false;
        store.BeforeCommit = async (partition, writes) =>
        {
            if (interrupted || partition != "directory" || !writes.Any(w => w.Key.StartsWith("pd_"))) return;
            interrupted = true;
            await h.F.Directory.Recover(h.Member.RecoveryCode);
        };
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => Register(h, h.Member, h.Joined, 'a', true, true))).Status);
        Assert.Empty(await store.Query("directory", PushService.DevicePrefix(h.Member.IdentityId),
            PushService.DevicePrefix(h.Member.IdentityId) + "~", 10));
    }

    [Fact]
    public async Task FailedSourceTransactionCannotQueueNotifications()
    {
        var store = new MemoryStore();
        var h = await Setup(store);
        store.BeforeCommit = (partition, writes) => partition == h.Owner.IdentityId && writes.Any(w => w.Key.StartsWith("v_"))
            ? throw new IOException("Injected storage failure") : Task.CompletedTask;
        await Assert.ThrowsAsync<IOException>(() => h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group)));
        Assert.Empty(await store.Query(h.Owner.IdentityId, "pn_", "pn`", 10));
    }

    [Fact]
    public async Task FailedReplyTransactionCannotQueueNotifications()
    {
        var store = new MemoryStore();
        var h = await Setup(store);
        var log = await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        store.BeforeCommit = (partition, writes) => partition == h.Owner.IdentityId &&
            writes.Any(write => write.Key.StartsWith("c_", StringComparison.Ordinal))
                ? throw new IOException("Injected storage failure") : Task.CompletedTask;

        await Assert.ThrowsAsync<IOException>(() => h.F.Groups.Comment(h.Member.IdentityId, h.Group.Id,
            h.Owner.IdentityId, log.Id, Security.Id(), "A reply."));

        Assert.DoesNotContain(await store.Query(h.Owner.IdentityId, "pn_", "pn`", 10),
            row => row.As<PushEvent>().Kind == "reply");
    }

    [Fact]
    public async Task InvalidScopeAndTokensAreRejectedAndDeletedIdentityCleansDirectoryDevices()
    {
        var h = await Setup();
        var user = await h.F.Directory.Authenticate("Bearer " + h.Member.Credential);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => h.Devices.Register(user,
            new("apple", new string('a', 64) + "\n", h.Group.Id, h.Joined.MembershipId, true, false)))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => h.Devices.Register(user,
            new("apple", new string('a', 64), h.Group.Id, h.Group.MembershipId, true, false)))).Status);
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await h.F.Directory.DeleteIdentity(h.Member.IdentityId);
        await h.Devices.CleanupDeletedDevices();
        Assert.Empty(await h.F.Store.Query("directory", PushService.DevicePrefix(h.Member.IdentityId),
            PushService.DevicePrefix(h.Member.IdentityId) + "~", 10));
        Assert.Empty(await h.F.Store.Query("directory", "pc_", "pc`", 10));
    }

    [Fact]
    public async Task WishlistRedundantSavesKeepTheAdditionButRemoveReaddRetiresItsEarlierEvent()
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', false, true);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        var wishlist = new WishlistService(h.F.Store, h.F.Directory, new FakeMovies(), h.F.Clock);
        var added = await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, true, null, Security.Id()));
        var redundant = await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, true, added.Version, Security.Id()));
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Single(h.Sender.Accepted);
        var removed = await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, false, redundant.Version, Security.Id()));
        var next = await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, true, removed.Version, Security.Id()));
        removed = await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, false, next.Version, Security.Id()));
        await wishlist.Put(h.Owner.IdentityId, h.Group.Id, 42,
            new(h.Group.MembershipId, true, removed.Version, Security.Id()));
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(2, h.Sender.Accepted.Count);
        Assert.All(h.Sender.Accepted, sent => Assert.Equal("wishlist", sent.Event.Kind));
    }

    [Fact]
    public async Task TokenCaseAliasesShareOwnershipAndExpiredDevicesDoNotConsumeTheQuota()
    {
        var h = await Setup();
        await Register(h, h.Member, h.Joined, 'a', true, false);
        await Register(h, h.Member, h.Joined, 'A', true, false);
        for (var token = 'b'; token <= 'e'; token++) await Register(h, h.Member, h.Joined, token, true, false);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => Register(h, h.Member, h.Joined, 'f', true, false))).Status);
        h.F.Clock.Now = h.F.Clock.Now.AddDays(31);
        await Register(h, h.Member, h.Joined, 'f', true, false);
        Assert.Single(await h.F.Store.Query("directory", PushService.DevicePrefix(h.Member.IdentityId),
            PushService.DevicePrefix(h.Member.IdentityId) + "~", 10));
    }

    [Fact]
    public async Task OneDeviceReceivesIndependentCircleAlertsAndRetainsOtherConsentOnRemoval()
    {
        var h = await Setup();
        var second = await h.F.Directory.CreateGroup(h.Owner.IdentityId, "Second", "Owner");
        var joined = await h.F.Directory.JoinGroup(h.Member.IdentityId, second.JoinCode!, "Member");
        var user = await h.F.Directory.Authenticate("Bearer " + h.Member.Credential);
        var firstScope = new PushSubscription(h.Group.Id, h.Joined.MembershipId, true, false, false, false);
        var secondScope = new PushSubscription(second.Id, joined.MembershipId, true, false, false, false);
        var request = new PutPushDevice("apple", new string('a', 64), null, null, false, false,
            Subscriptions: [firstScope, secondScope]);
        var legacyInput = new PutPushDevice("apple", request.Token, h.Group.Id, h.Joined.MembershipId, true, false);
        var key = PushService.DevicePrefix(user.Id) + PushService.TokenHash(legacyInput);
        await h.F.Store.Commit("directory", [
            Write.Put(key, new { Input = legacyInput, user.CredentialHash, LogsSince = h.F.Clock.Now,
                ExpiresAt = h.F.Clock.Now.AddDays(30) }),
            Write.Put(PushService.ClaimKey(legacyInput), key)
        ]);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(second));
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.Devices.Register(user, request);
        var prefix = PushService.DevicePrefix(user.Id);
        Assert.Single(await h.F.Store.Query("directory", prefix, prefix + "~", 10));
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(h.Joined.MembershipId, Assert.Single(h.Sender.Accepted).Device.MembershipId);
        h.Sender.Accepted.Clear();
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(second));
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(2, h.Sender.Accepted.Count);
        Assert.Contains(h.Sender.Accepted, n => n.Device.MembershipId == joined.MembershipId && n.Event.GroupId == second.Id);

        await h.F.Directory.Leave(user.Id, h.Group.Id);
        await h.Devices.CleanupDevices(user.Id);
        var remaining = Assert.Single(await h.F.Store.Query("directory", prefix, prefix + "~", 10)).As<PushDevice>();
        Assert.Equal(joined.MembershipId, Assert.Single(remaining.ActiveConsents()).MembershipId);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => h.Devices.Register(user, request))).Status);
        await h.Devices.Register(user, request with { Subscriptions = [] });
        Assert.Empty(await h.F.Store.Query("directory", prefix, prefix + "~", 10));
        Assert.Null(await h.F.Store.Get("directory", PushService.ClaimKey(request)));
    }

    [Fact]
    public async Task OptingOutOfOneCircleDoesNotCancelTheOtherCirclesQueuedAlert()
    {
        var h = await Setup();
        var second = await h.F.Directory.CreateGroup(h.Owner.IdentityId, "Second", "Owner");
        var joined = await h.F.Directory.JoinGroup(h.Member.IdentityId, second.JoinCode!, "Member");
        var user = await h.F.Directory.Authenticate("Bearer " + h.Member.Credential);
        var firstScope = new PushSubscription(h.Group.Id, h.Joined.MembershipId, true, false, false, false);
        var secondScope = new PushSubscription(second.Id, joined.MembershipId, true, false, false, false);
        var request = new PutPushDevice("fcmV1", "example-device", null, null, false, false,
            Subscriptions: [firstScope, secondScope]);
        await h.Devices.Register(user, request);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => h.Devices.Register(user,
            request with { Subscriptions = [firstScope, firstScope] }))).Status);
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(second));
        h.F.Clock.Now = h.F.Clock.Now.AddSeconds(1);
        await h.Devices.Register(user, request with { Subscriptions = [secondScope] });
        await h.Worker.Deliver(h.Owner.IdentityId);
        Assert.Equal(joined.MembershipId, Assert.Single(h.Sender.Accepted).Device.MembershipId);
    }

    [Fact]
    public async Task ProviderUsesSignedDirectSendAndKeepsPersonalizedCopyInsideNativeAlerts()
    {
        var h = await Setup();
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        var notification = (await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 1))[0].As<PushEvent>();
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        const string secret = "c3ludGhldGljLXRlc3Qta2V5";
        using var sender = new NotificationHubSender(http, h.F.Clock, true,
            "Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=SendOnly;SharedAccessKey=" + secret, "crew");
        const string logBody = "Owner just logged Movie 42.";
        await sender.Send(new("apple", new string('a', 64), h.Group.Id, h.Joined.MembershipId, true, false), notification, logBody);
        Assert.Equal("https://example.servicebus.windows.net/crew/messages?api-version=2020-06&direct", handler.Url);
        Assert.Equal("apple", handler.Format);
        Assert.Equal(new string('a', 64), handler.DeviceHandle);
        var resource = Uri.EscapeDataString("https://example.servicebus.windows.net/crew");
        var expiry = h.F.Clock.Now.AddMinutes(5).ToUnixTimeSeconds().ToString();
        var signature = Uri.EscapeDataString(Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(resource + "\n" + expiry))));
        Assert.Equal($"SharedAccessSignature sr={resource}&sig={signature}&se={expiry}&skn=SendOnly", handler.Authorization);
        using var apple = JsonDocument.Parse(handler.Body!);
        Assert.Equal(h.Joined.MembershipId, apple.RootElement.GetProperty("membershipId").GetString());
        Assert.Equal(logBody, apple.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
        Assert.DoesNotContain(h.Owner.IdentityId, handler.Body);
        Assert.DoesNotContain(h.Group.Id, handler.Body);
        Assert.DoesNotContain("Good movie", handler.Body);
        using var fcm = JsonDocument.Parse(NotificationHubSender.Payload("fcmV1", notification, logBody, h.F.Clock.Now.AddHours(1), h.Joined.MembershipId));
        Assert.Equal(h.Joined.MembershipId, fcm.RootElement.GetProperty("message").GetProperty("data").GetProperty("membershipId").GetString());
        Assert.Equal("82800s", fcm.RootElement.GetProperty("message").GetProperty("android").GetProperty("ttl").GetString());
        Assert.Equal("circle_activity", fcm.RootElement.GetProperty("message").GetProperty("android").GetProperty("notification").GetProperty("channel_id").GetString());

        var reply = notification with { Kind = "reply", SourceId = Security.Id(), SourceVersion = Security.Id() };
        const string replyBody = "Member replied to your log for Movie 42.";
        var replyPayload = NotificationHubSender.Payload("apple", reply, replyBody, h.F.Clock.Now);
        using var appleReplyJson = JsonDocument.Parse(replyPayload);
        Assert.Equal("reply", appleReplyJson.RootElement.GetProperty("kind").GetString());
        Assert.Contains(replyBody, replyPayload);
        Assert.DoesNotContain(reply.SourceVersion!, replyPayload);
        Assert.DoesNotContain(h.Owner.IdentityId, replyPayload);
        using var fcmReplyJson = JsonDocument.Parse(NotificationHubSender.Payload("fcmV1", reply, replyBody, h.F.Clock.Now));
        var replyMessage = fcmReplyJson.RootElement.GetProperty("message");
        Assert.Equal(replyBody, replyMessage.GetProperty("notification").GetProperty("body").GetString());
        Assert.Equal("reply", replyMessage.GetProperty("data").GetProperty("kind").GetString());
        Assert.DoesNotContain("Member", replyMessage.GetProperty("data").GetRawText());
    }

    private static async Task<Harness> Setup(IStore? store = null, IMovies? movies = null)
    {
        var f = new Fixture(store);
        var owner = await f.Directory.CreateIdentity();
        var member = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Crew", "Owner");
        var joined = await f.Directory.JoinGroup(member.IdentityId, group.JoinCode!, "Member");
        var sender = new FakeSender();
        var devices = new PushService(f.Store, sender, f.Clock);
        return new(f, owner, member, group, joined, sender, devices, new(f.Store, sender, devices, f.Clock, movies ?? new FakeMovies()));
    }

    private static async Task Register(Harness h, IdentityResult identity, Group group, char token, bool logs, bool wishlist,
        bool replies = false, bool reactions = false)
    {
        await h.Devices.Register(await h.F.Directory.Authenticate("Bearer " + identity.Credential),
            new("apple", new string(token, 64), group.Id, group.MembershipId, logs, wishlist, replies, reactions));
    }

    private sealed record Harness(Fixture F, IdentityResult Owner, IdentityResult Member, Group Group, Group Joined,
        FakeSender Sender, PushService Devices, PushWorker Worker);

    private sealed class FakeSender : IPushSender
    {
        public bool Enabled { get; set; } = true;
        public List<(PutPushDevice Device, PushEvent Event, string Body)> Accepted { get; } = [];
        public Func<PutPushDevice, PushEvent, Task>? BeforeSend { get; set; }
        public async Task Send(PutPushDevice device, PushEvent notification, string body)
        {
            if (BeforeSend is { } before) await before(device, notification);
            Accepted.Add((device, notification, body));
        }
    }

    private sealed class DeliveryMovies : IMovies
    {
        public Func<int, Task<Movie>> Lookup { get; set; } = new FakeMovies().Get;
        public Task<Movie> Get(int id) => Lookup(id);
        public Task<MovieDetails> Details(int id) => throw new NotSupportedException();
        public Task<MoviePage> Search(string query, int page) => throw new NotSupportedException();
        public Task<MoviePage> Upcoming(int page) => throw new NotSupportedException();
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? Url, Authorization, Format, DeviceHandle, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Url = request.RequestUri!.AbsoluteUri;
            Authorization = request.Headers.GetValues("Authorization").Single();
            Format = request.Headers.GetValues("ServiceBusNotification-Format").Single();
            DeviceHandle = request.Headers.GetValues("ServiceBusNotification-DeviceHandle").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellation);
            return new(HttpStatusCode.Created);
        }
    }
}
