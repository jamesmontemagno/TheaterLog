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
        Assert.Contains(h.Sender.Accepted, n => n.Device.Token == new string('a', 64) && n.Event.Kind == "log");
        Assert.Contains(h.Sender.Accepted, n => n.Device.Token == new string('c', 64) && n.Event.Kind == "wishlist");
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
        Assert.All(h.Sender.Accepted, sent => Assert.Equal("reply", sent.Event.Kind));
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
    public async Task ProviderUsesSignedDirectSendAndGenericBoundedNativePayloads()
    {
        var h = await Setup();
        await h.F.Diary.Put(h.Owner.IdentityId, Security.Id(), h.F.Input(h.Group));
        var notification = (await h.F.Store.Query(h.Owner.IdentityId, "pn_", "pn`", 1))[0].As<PushEvent>();
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        const string secret = "c3ludGhldGljLXRlc3Qta2V5";
        using var sender = new NotificationHubSender(http, h.F.Clock, true,
            "Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=SendOnly;SharedAccessKey=" + secret, "crew");
        await sender.Send(new("apple", new string('a', 64), null, null, true, false), notification);
        Assert.Equal("https://example.servicebus.windows.net/crew/messages?api-version=2020-06&direct", handler.Url);
        Assert.Equal("apple", handler.Format);
        Assert.Equal(new string('a', 64), handler.DeviceHandle);
        var resource = Uri.EscapeDataString("https://example.servicebus.windows.net/crew");
        var expiry = h.F.Clock.Now.AddMinutes(5).ToUnixTimeSeconds().ToString();
        var signature = Uri.EscapeDataString(Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(resource + "\n" + expiry))));
        Assert.Equal($"SharedAccessSignature sr={resource}&sig={signature}&se={expiry}&skn=SendOnly", handler.Authorization);
        Assert.Contains("\"aps\"", handler.Body);
        Assert.DoesNotContain(h.Owner.IdentityId, handler.Body);
        Assert.DoesNotContain(h.Group.Id, handler.Body);
        Assert.DoesNotContain("Good movie", handler.Body);
        using var fcm = JsonDocument.Parse(NotificationHubSender.Payload("fcmV1", notification, h.F.Clock.Now.AddHours(1)));
        Assert.Equal("82800s", fcm.RootElement.GetProperty("message").GetProperty("android").GetProperty("ttl").GetString());
        Assert.Equal("circle_activity", fcm.RootElement.GetProperty("message").GetProperty("android").GetProperty("notification").GetProperty("channel_id").GetString());

        var reply = notification with { Kind = "reply", SourceId = Security.Id(), SourceVersion = Security.Id() };
        var replyPayload = NotificationHubSender.Payload("apple", reply, h.F.Clock.Now);
        using var appleReplyJson = JsonDocument.Parse(replyPayload);
        Assert.Equal("reply", appleReplyJson.RootElement.GetProperty("kind").GetString());
        Assert.Contains("Someone replied to a movie log in your circle.", replyPayload);
        Assert.DoesNotContain(reply.SourceVersion!, replyPayload);
        Assert.DoesNotContain(h.Owner.IdentityId, replyPayload);
        using var fcmReplyJson = JsonDocument.Parse(NotificationHubSender.Payload("fcmV1", reply, h.F.Clock.Now));
        Assert.Equal("reply", fcmReplyJson.RootElement.GetProperty("message").GetProperty("data").GetProperty("kind").GetString());
    }

    private static async Task<Harness> Setup(IStore? store = null)
    {
        var f = new Fixture(store);
        var owner = await f.Directory.CreateIdentity();
        var member = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Crew", "Owner");
        var joined = await f.Directory.JoinGroup(member.IdentityId, group.JoinCode!, "Member");
        var sender = new FakeSender();
        var devices = new PushService(f.Store, sender, f.Clock);
        return new(f, owner, member, group, joined, sender, devices, new(f.Store, sender, devices, f.Clock));
    }

    private static async Task Register(Harness h, IdentityResult identity, Group group, char token, bool logs, bool wishlist,
        bool replies = false)
    {
        await h.Devices.Register(await h.F.Directory.Authenticate("Bearer " + identity.Credential),
            new("apple", new string(token, 64), group.Id, group.MembershipId, logs, wishlist, replies));
    }

    private sealed record Harness(Fixture F, IdentityResult Owner, IdentityResult Member, Group Group, Group Joined,
        FakeSender Sender, PushService Devices, PushWorker Worker);

    private sealed class FakeSender : IPushSender
    {
        public bool Enabled { get; set; } = true;
        public List<(PutPushDevice Device, PushEvent Event)> Accepted { get; } = [];
        public Func<PutPushDevice, PushEvent, Task>? BeforeSend { get; set; }
        public async Task Send(PutPushDevice device, PushEvent notification)
        {
            if (BeforeSend is { } before) await before(device, notification);
            Accepted.Add((device, notification));
        }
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
