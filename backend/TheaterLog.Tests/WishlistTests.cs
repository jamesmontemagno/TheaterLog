using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class WishlistTests
{
    private static WishlistService Service(Fixture f) => new(f.Store, f.Directory, new FakeMovies());
    private static PutWishlist Input(Group group, bool shared = true, string? version = null) =>
        new(group.MembershipId, shared, version, Security.Id());

    [Fact]
    public async Task SameMovieHasIndependentSharesAndRetirementInEachCircle()
    {
        var f = new Fixture();
        var user = (await f.Directory.CreateIdentity()).IdentityId;
        var first = await f.Directory.CreateGroup(user, "Friday", "Sam");
        var second = await f.Directory.CreateGroup(user, "Family", "Sam");
        var service = Service(f);
        var share = await service.Put(user, first.Id, 42, Input(first));
        var other = await service.Put(user, second.Id, 42, Input(second));
        await service.Put(user, first.Id, 42, Input(first, false, share.Version));
        Assert.Empty((await service.Page(user, first.Id, first.MembershipId, null, 10)).Items);
        await f.Directory.UnshareAll(user, first.Id);
        await service.Cleanup();
        Assert.Equal(other, await service.Get(user, second.Id, 42, second.MembershipId));
        Assert.Equal(42, Assert.Single((await service.Page(user, second.Id, second.MembershipId, null, 10)).Items).Movie.Id);
    }

    [Fact]
    public async Task Private_diary_is_untouched_and_replays_cannot_resurrect_a_removed_share()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Owner");
        var service = Service(f);
        var add = Input(group);
        var saved = await service.Put(user.IdentityId, group.Id, 42, add);
        Assert.Equal(saved, await service.Put(user.IdentityId, group.Id, 42, add));
        var remove = Input(group, false, saved.Version);
        var removed = await service.Put(user.IdentityId, group.Id, 42, remove);
        Assert.Equal(removed, await service.Put(user.IdentityId, group.Id, 42, remove));
        Assert.Equal(saved, await service.Put(user.IdentityId, group.Id, 42, add));
        Assert.False((await service.Get(user.IdentityId, group.Id, 42, group.MembershipId))!.Shared);
        Assert.Empty((await service.Page(user.IdentityId, group.Id, group.MembershipId, null, 1)).Items);
        Assert.Empty((await f.Diary.Diary(user.IdentityId, null, 10)).Items);
        Assert.Empty((await f.Groups.Stats(user.IdentityId, group.Id, 42)).Seen);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            service.Put(user.IdentityId, group.Id, 43, add))).Status);
    }

    [Fact]
    public async Task Pages_group_movies_and_fetch_complete_attribution_past_each_member_page_boundary()
    {
        var f = new Fixture();
        var a = await f.Directory.CreateIdentity();
        var b = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(a.IdentityId, "Circle", "Alice");
        var joined = await f.Directory.JoinGroup(b.IdentityId, group.JoinCode!, "Bob");
        var service = Service(f);
        foreach (var id in new[] { 1, 2, 3, 10 })
            await service.Put(a.IdentityId, group.Id, id, Input(group));
        foreach (var id in new[] { 1, 2, 3, 10, 11 })
            await service.Put(b.IdentityId, group.Id, id, Input(joined));
        var collected = new List<WishlistItem>();
        string? cursor = null;
        do
        {
            var page = await service.Page(a.IdentityId, group.Id, group.MembershipId, cursor, 1);
            collected.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(new[] { 1, 2, 3, 10, 11 }, collected.Select(i => i.Movie.Id));
        Assert.All(collected.Take(4), i => Assert.Equal(2, i.Members.Count));
        var state = await service.Get(a.IdentityId, group.Id, 10, group.MembershipId);
        await service.Put(a.IdentityId, group.Id, 10, Input(group, false, state!.Version));
        var refreshed = await service.Page(a.IdentityId, group.Id, group.MembershipId, null, 100);
        Assert.Equal("Bob", Assert.Single(refreshed.Items.Single(i => i.Movie.Id == 10).Members).DisplayName);
    }

    [Fact]
    public async Task Withdrawal_leave_rejoin_and_cleanup_permanently_revoke_old_incarnations()
    {
        var f = new Fixture();
        var a = await f.Directory.CreateIdentity();
        var b = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(a.IdentityId, "Circle", "Alice");
        var joined = await f.Directory.JoinGroup(b.IdentityId, group.JoinCode!, "Bob");
        var service = Service(f);
        var add = Input(joined);
        await service.Put(b.IdentityId, group.Id, 42, add);
        await f.Directory.UnshareAll(b.IdentityId, group.Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => service.Put(b.IdentityId, group.Id, 42, add))).Status);
        Assert.Empty((await service.Page(a.IdentityId, group.Id, group.MembershipId, null, 10)).Items);
        await service.Cleanup();
        await service.Cleanup();
        Assert.Empty(await f.Store.Query(b.IdentityId, WishlistService.Prefix(group.Id, joined.MembershipId),
            WishlistService.Prefix(group.Id, joined.MembershipId) + "~", 100));
        var current = await f.Directory.GetGroup(b.IdentityId, group.Id);
        await service.Put(b.IdentityId, group.Id, 43, Input(current));
        await f.Directory.Leave(b.IdentityId, group.Id);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => service.Page(b.IdentityId, group.Id, current.MembershipId, null, 10))).Status);
        var rejoined = await f.Directory.JoinGroup(b.IdentityId, group.JoinCode!, "Bob");
        Assert.NotEqual(current.MembershipId, rejoined.MembershipId);
        Assert.Empty((await service.Page(b.IdentityId, group.Id, rejoined.MembershipId, null, 10)).Items);
        await f.Directory.DeleteGroup(a.IdentityId, group.Id);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => service.Put(b.IdentityId, group.Id, 44, Input(rejoined)))).Status);
    }

    [Fact]
    public async Task Concurrent_writes_have_one_winner_and_invalid_inputs_are_rejected()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Owner");
        var service = Service(f);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            try { await service.Put(user.IdentityId, group.Id, 42, Input(group)); return true; }
            catch (ApiException e) when (e.Status == 409) { return false; }
        }));
        Assert.Single(attempts, v => v);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => service.Put(user.IdentityId, group.Id, 0, Input(group)))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => service.Page(user.IdentityId, group.Id, group.MembershipId, "bad", 10))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => service.Page(user.IdentityId, group.Id, group.MembershipId, null, 0))).Status);
    }

    [Fact]
    public async Task Concurrent_exact_retries_commit_once_and_lost_response_replays_original_receipt()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Alice");
        var service = Service(f);
        var input = Input(group);
        var arrived = 0;
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeCommit = async (partition, writes) =>
        {
            if (partition == user.IdentityId && writes.Any(w => w.Key.EndsWith(input.MutationId)))
            {
                if (Interlocked.Increment(ref arrived) == 2) barrier.SetResult();
                await barrier.Task;
            }
        };
        var results = await Task.WhenAll(service.Put(user.IdentityId, group.Id, 42, input),
            service.Put(user.IdentityId, group.Id, 42, input));
        Assert.Equal(results[0], results[1]);
        Assert.Equal(results[0], await service.Put(user.IdentityId, group.Id, 42, input));
        Assert.Single((await service.Page(user.IdentityId, group.Id, group.MembershipId, null, 10)).Items);
    }

    [Fact]
    public async Task Retirement_fences_a_write_that_was_in_flight_before_revocation()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Alice");
        var service = Service(f);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefix = WishlistService.Prefix(group.Id, group.MembershipId);
        store.BeforeCommit = async (partition, writes) =>
        {
            if (partition == user.IdentityId && writes.Any(w => w.Key.StartsWith(prefix + "s_") && w.Value is not null))
            {
                entered.SetResult();
                await release.Task;
            }
        };
        var late = service.Put(user.IdentityId, group.Id, 42, Input(group));
        await entered.Task;
        await f.Directory.UnshareAll(user.IdentityId, group.Id);
        await service.Cleanup();
        release.SetResult();
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => late)).Status);
        Assert.Empty(await store.Query(user.IdentityId, prefix, prefix + "~", 100));
        Assert.Empty(await store.Query("directory", "wc_", "wc`", 100));
    }

    [Fact]
    public async Task Identity_deletion_does_not_leave_retired_data_or_cleanup_fences()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Circle", "Alice");
        var joined = await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "Bob");
        var service = Service(f);
        await service.Put(user.IdentityId, group.Id, 42, Input(joined));
        await f.Directory.DeleteIdentity(user.IdentityId);
        await service.Cleanup();
        Assert.Equal("h", Assert.Single(await f.Store.Query(user.IdentityId, "", "~", 100)).Key);
        Assert.Empty((await service.Page(owner.IdentityId, group.Id, group.MembershipId, null, 10)).Items);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() =>
            service.Put(user.IdentityId, group.Id, 42, Input(joined)))).Status);
    }

    [Fact]
    public async Task Cleanup_is_bounded_and_survives_storage_failure()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Alice");
        var service = Service(f);
        for (var movieId = 1; movieId <= 35; movieId++)
            await service.Put(user.IdentityId, group.Id, movieId, Input(group));
        await f.Directory.UnshareAll(user.IdentityId, group.Id);
        var prefix = WishlistService.Prefix(group.Id, group.MembershipId);
        store.BeforeCommit = (partition, writes) =>
            partition == user.IdentityId && writes.Any(w => w.Key.StartsWith(prefix) && w.Value is null)
                ? Task.FromException(new Azure.RequestFailedException(503, "outage"))
                : Task.CompletedTask;
        await Assert.ThrowsAsync<Azure.RequestFailedException>(() => service.Cleanup());
        Assert.Single(await store.Query("directory", "wc_", "wc`", 100));
        store.BeforeCommit = null;
        await service.Cleanup();
        Assert.Equal(40, (await store.Query(user.IdentityId, prefix, prefix + "~", 100)).Count);
        await service.Cleanup();
        await service.Cleanup();
        Assert.Empty(await store.Query(user.IdentityId, prefix, prefix + "~", 100));
        Assert.Empty(await store.Query("directory", "wc_", "wc`", 100));
    }

    [Fact]
    public async Task Removed_members_are_excluded_even_when_their_rows_were_already_read()
    {
        var store = new ReadHookStore();
        var f = new Fixture(store);
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Circle", "Alice");
        var joined = await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "Bob");
        var service = Service(f);
        await service.Put(user.IdentityId, group.Id, 42, Input(joined));
        await service.Put(owner.IdentityId, group.Id, 42, Input(group));
        store.AfterRead = (partition, from) => partition == user.IdentityId && from.Contains("_a_")
            ? f.Directory.Leave(owner.IdentityId, group.Id, user.IdentityId)
            : Task.CompletedTask;
        var page = await service.Page(owner.IdentityId, group.Id, group.MembershipId, null, 10);
        Assert.Equal("Alice", Assert.Single(Assert.Single(page.Items).Members).DisplayName);
        store.AfterRead = (_, from) => from.Contains("_a_")
            ? f.Directory.UnshareAll(owner.IdentityId, group.Id)
            : Task.CompletedTask;
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            service.Page(owner.IdentityId, group.Id, group.MembershipId, null, 10))).Status);
    }

    private sealed class ReadHookStore : IStore
    {
        private readonly MemoryStore inner = new();
        public Func<string, string, Task>? AfterRead { get; set; }
        public Task<Stored?> Get(string partition, string key) => inner.Get(partition, key);
        public Task Commit(string partition, IReadOnlyList<Write> writes) => inner.Commit(partition, writes);
        public async Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit)
        {
            var rows = await inner.Query(partition, fromInclusive, toExclusive, limit);
            if (AfterRead is { } hook) await hook(partition, fromInclusive);
            return rows;
        }

    }

    [Fact]
    public async Task Page_revalidates_all_attribution_with_bounded_parallel_point_reads()
    {
        var store = new ConcurrentReadStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Alice");
        var service = Service(f);
        for (var movieId = 1; movieId <= 12; movieId++)
            await service.Put(user.IdentityId, group.Id, movieId, Input(group));
        store.Measure = true;
        var page = await service.Page(user.IdentityId, group.Id, group.MembershipId, null, 10);
        Assert.Equal(Enumerable.Range(1, 10), page.Items.Select(i => i.Movie.Id));
        Assert.All(page.Items, i => Assert.Equal("Alice", Assert.Single(i.Members).DisplayName));
        Assert.Equal(10, store.PointReads);
        Assert.InRange(store.PeakReads, 2, 8);
        Assert.NotNull(page.NextCursor);
    }

    private sealed class ConcurrentReadStore : IStore
    {
        private readonly MemoryStore inner = new();
        private int activeReads;
        private int peakReads;
        private int pointReads;
        public bool Measure { get; set; }
        public int PeakReads => peakReads;
        public int PointReads => pointReads;
        public async Task<Stored?> Get(string partition, string key)
        {
            if (!Measure || !key.Contains("_a_")) return await inner.Get(partition, key);
            Interlocked.Increment(ref pointReads);
            var active = Interlocked.Increment(ref activeReads);
            int previous;
            do { previous = peakReads; }
            while (active > previous && Interlocked.CompareExchange(ref peakReads, active, previous) != previous);
            try
            {
                await Task.Delay(10);
                return await inner.Get(partition, key);
            }
            finally { Interlocked.Decrement(ref activeReads); }
        }
        public Task Commit(string partition, IReadOnlyList<Write> writes) => inner.Commit(partition, writes);
        public Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit) =>
            inner.Query(partition, fromInclusive, toExclusive, limit);
    }
}
