using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class DeletionAndInviteTests
{
    [Fact]
    public async Task ShortInvitesNormalizeAndCollisionsRetryAtomically()
    {
        var f = new Fixture();
        var codes = new SequenceCodes("ABCDEFGH", "ABCDEFGH", "JKLMNPQR", "ABCDEFGH", "STUVWXYZ");
        var directory = new DirectoryService(f.Store, f.Throttle, codes);
        var owner = await directory.CreateIdentity();
        var secondOwner = await directory.CreateIdentity();
        var member = await directory.CreateIdentity();
        var first = await directory.CreateGroup(owner.IdentityId, "First", "Owner");
        var second = await directory.CreateGroup(secondOwner.IdentityId, "Second", "Owner");
        Assert.Equal("ABCDEFGH", first.JoinCode);
        Assert.Equal("JKLMNPQR", second.JoinCode);
        var joined = await directory.JoinGroup(member.IdentityId, "  abcdefgh  ", "Member");
        Assert.Equal(first.Id, joined.Id);
        Assert.Null(joined.JoinCode);
        var rotated = await directory.Invite(secondOwner.IdentityId, second.Id, true);
        Assert.Equal("STUVWXYZ", rotated.JoinCode);
        Assert.Null(await f.Store.Get("directory", "j_" + Security.Hash("JKLMNPQR")));
        await directory.DeleteGroup(owner.IdentityId, first.Id);
        Assert.Null(await f.Store.Get("directory", "j_" + Security.Hash("ABCDEFGH")));
    }

    [Fact]
    public async Task IdentityDeletionSurvivesFailureBetweenPartitions()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input());
        store.BeforeCommit = (partition, _) => partition == user.IdentityId
            ? Task.FromException(new IOException("Simulated storage outage")) : Task.CompletedTask;
        await Assert.ThrowsAsync<IOException>(() => f.Directory.DeleteIdentity(user.IdentityId));
        Assert.NotNull(await store.Get("directory", "z_" + user.IdentityId));
        await Assert.ThrowsAsync<ApiException>(() => f.Directory.Authenticate("Bearer " + user.Credential));
        store.BeforeCommit = null;
        await f.Directory.CleanupDeletions();
        Assert.Null(await store.Get("directory", "z_" + user.IdentityId));
        Assert.Single(await store.Query(user.IdentityId, "", "~", 100));
        Assert.True((await store.Get(user.IdentityId, "h"))!.As<Head>().Disabled);
    }

    [Fact]
    public async Task DeletedTextIsImmediatelyHiddenAndDurablyScrubbedAfterFailure()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var id = Security.Id();
        var input = f.Input() with { Review = "ERASE_THIS_REVIEW", Location = "ERASE_THIS_LOCATION" };
        var first = await f.Diary.Put(user.IdentityId, id, input);
        var second = await f.Diary.Put(user.IdentityId, id, input with { ExpectedVersion = first.Version, MutationId = Security.Id() });
        var deletion = new DeleteViewing(second.Version, Security.Id());
        store.BeforeCommit = (partition, writes) => partition == user.IdentityId && writes.Any(w => w.Key.StartsWith("a_") && w.Value is null)
            ? Task.FromException(new IOException("Simulated cleanup interruption")) : Task.CompletedTask;
        await Assert.ThrowsAsync<IOException>(() => f.Diary.Delete(user.IdentityId, id, deletion));
        Assert.NotEmpty(await store.Query("directory", "q_", "q`", 100));
        var sync = await f.Diary.Sync(user.IdentityId, null, 100);
        Assert.All(sync.Items, item => { Assert.True(item.Deleted); Assert.Null(item.Review); Assert.Null(item.Location); });
        var retry = await f.Diary.Put(user.IdentityId, id, input);
        Assert.True(retry.Deleted);
        Assert.Null(retry.Review);
        store.BeforeCommit = null;
        await f.Diary.CleanupDeletedViewings();
        Assert.Empty(await store.Query("directory", "q_", "q`", 100));
        var rows = await store.Query(user.IdentityId, "", "~", 100);
        Assert.All(rows, row => { Assert.DoesNotContain("ERASE_THIS_REVIEW", row.Value); Assert.DoesNotContain("ERASE_THIS_LOCATION", row.Value); });
        Assert.Equal(retry, await f.Diary.Delete(user.IdentityId, id, deletion));
    }

    [Fact]
    public async Task AcceptedDeleteIntentSurvivesCrashBeforeDiaryCommit()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var first = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input());
        var deletion = new DeleteViewing(first.Version, Security.Id());
        store.BeforeCommit = (partition, _) => partition == user.IdentityId
            ? Task.FromException(new IOException("Simulated storage outage")) : Task.CompletedTask;
        await Assert.ThrowsAsync<IOException>(() => f.Diary.Delete(user.IdentityId, first.Id, deletion));
        store.BeforeCommit = null;
        await f.Diary.CleanupDeletedViewings();
        Assert.True((await store.Get(user.IdentityId, "v_" + first.Id))!.As<Viewing>().Deleted);
        Assert.Empty(await store.Query("directory", "q_", "q`", 100));
    }

    private sealed class SequenceCodes(params string[] codes) : InviteCodes
    {
        private readonly Queue<string> values = new(codes);
        public override string Create() => values.Dequeue();
    }
}
