using System.Net;
using System.Text.Json;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    public const int MaxGroupNameLength = 80;
    public const int MaxDisplayNameLength = 60;

    // Local selection must not wait for network work (including a slow background sync). A circle whose Watched feed
    // loaded recently shows its saved pages; any other circle refreshes right away instead of waiting for the next sync.
    public async Task SelectGroupAsync(Group target, long? expectedRevision = null)
    {
        await store.SelectAsync(RequireActive(), target, expectedRevision);
        await PublishAsync();
        if (AutomaticSync) _ = RefreshCircleIfStaleAsync(lifetime.Token);
    }

    private void CheckCapacity()
    {
        if (!State.CanAddCircle)
            throw new InvalidOperationException(State.Groups.Count >= 5 ? "5 of 5 circles. Leave a circle before adding another."
                : "This server supports only one circle.");
    }

    public Task CreateGroupAsync(string name, string displayName, CancellationToken cancellation = default)
    {
        var cleanName = Required(name, MaxGroupNameLength, "Enter a circle name of 80 characters or fewer.");
        var cleanDisplay = Required(displayName, MaxDisplayNameLength, "Enter a display name of 60 characters or fewer.");
        return AdministerAsync(async identityId =>
        {
            CheckCapacity();
            await store.UpdateCircleAsync(identityId, await api.PostAsync("groups", new CreateGroupInput(cleanName, cleanDisplay),
                ClientJson.Default.CreateGroupInput, ClientJson.Default.Group, cancellation), activate: true);
        });
    }

    public Task JoinGroupAsync(string joinCode, string displayName, CancellationToken cancellation = default)
    {
        var code = Required(joinCode, 64, "Enter the circle's join code.");
        var cleanDisplay = Required(displayName, MaxDisplayNameLength, "Enter a display name of 60 characters or fewer.");
        return AdministerAsync(async identityId =>
        {
            CheckCapacity();
            await store.UpdateCircleAsync(identityId, await api.PostAsync("groups/join", new JoinInput(code, cleanDisplay),
                ClientJson.Default.JoinInput, ClientJson.Default.Group, cancellation), activate: true);
        });
    }

    /// <summary>Renames the circle (owner only).</summary>
    public Task RenameGroupAsync(string name, CancellationToken cancellation = default, Group? target = null)
    {
        var cleanName = Required(name, MaxGroupNameLength, "Enter a circle name of 80 characters or fewer.");
        return ManageAsync(target, true, async (identityId, group) =>
        {
            await UpdateTargetAsync(identityId, group, await api.PutAsync(GroupPath(group, "name"), new GroupNameInput(cleanName),
                ClientJson.Default.GroupNameInput, ClientJson.Default.Group, cancellation));
        });
    }

    /// <summary>Enables a fresh join code (rotating any old one) or disables joining.</summary>
    public Task SetInviteAsync(bool enabled, CancellationToken cancellation = default, Group? target = null) =>
        ManageAsync(target, true, async (identityId, group) =>
    {
        await UpdateTargetAsync(identityId, group, await api.PutAsync(GroupPath(group, "invite"), new InviteInput(enabled),
            ClientJson.Default.InviteInput, ClientJson.Default.Group, cancellation));
    });

    public Task TransferOwnershipAsync(string memberIdentityId, CancellationToken cancellation = default, Group? target = null) =>
        ManageAsync(target, true, async (identityId, group) =>
    {
        CheckMember(group, memberIdentityId);
        await UpdateTargetAsync(identityId, group, await api.PutAsync(GroupPath(group, "owner"), new OwnerInput(memberIdentityId),
            ClientJson.Default.OwnerInput, ClientJson.Default.Group, cancellation));
    });

    public Task RemoveMemberAsync(string memberIdentityId, CancellationToken cancellation = default, Group? target = null) =>
        ManageAsync(target, true, async (identityId, group) =>
    {
        CheckMember(group, memberIdentityId);
        await api.DeleteAsync(GroupPath(group, "members/" + Uri.EscapeDataString(memberIdentityId)), cancellation);
        await store.UpdateCircleAsync(identityId, group with { Members = group.Members.Where(m => m.IdentityId != memberIdentityId).ToList() });
        await UpdateTargetAsync(identityId, group, await api.GetAsync(GroupPath(group, null), ClientJson.Default.Group, cancellation));
    });

    /// <summary>Leaves the circle, or deletes it when <paramref name="deleteGroup"/> is set (owner only).</summary>
    public Task LeaveGroupAsync(bool deleteGroup = false, CancellationToken cancellation = default, Group? target = null) =>
        ManageAsync(target, deleteGroup, async (identityId, group) =>
    {
        await api.DeleteAsync(GroupPath(group, deleteGroup ? null : "membership"), cancellation);
        await store.UpdateCircleAsync(identityId, group, remove: true);
    });

    /// <summary>Withdraws visit and wishlist shares. The private diary and personal wishlist stay on this device.</summary>
    public Task WithdrawSharesAsync(CancellationToken cancellation = default, Group? target = null) =>
        ManageAsync(target, null, async (identityId, group) =>
    {
        await api.DeleteAsync(GroupPath(group, "shares"), cancellation);
        await store.UpdateCircleAsync(identityId, group, remove: true, withdrawing: true);
        await PublishAsync();
        await RefreshDirectoryAsync(identityId, Interlocked.Read(ref generation), cancellation);
    });

    /// <summary>
    /// Deletes the identity on the server, then the credential and this identity's local data. The server rejects the
    /// request while the identity still owns a circle. The intent is persisted first: if the response is lost, a retry,
    /// the next rejected credential or the next launch finishes the local deletion.
    /// </summary>
    public async Task DeleteIdentityAsync(CancellationToken cancellation = default)
    {
        RequireNotDemo();
        var identityId = RequireActive();
        await operation.WaitAsync(cancellation);
        try
        {
            if (RequireActive() != identityId) throw new InvalidOperationException("Identity changed.");
            Interlocked.Increment(ref generation);
            await store.BeginDeletionAsync(identityId);
            pendingDeletionId = identityId;
            try
            {
                await api.DeleteAsync("me", cancellation);
            }
            catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
            {
                // An earlier attempt reached the server; the credential no longer exists.
            }
            catch (ApiException error) when (!ApiClient.IsTransient(error))
            {
                // A definitive rejection (such as owning a circle): nothing was deleted.
                await store.CancelDeletionAsync();
                pendingDeletionId = null;
                throw;
            }
            catch (Exception error) when (ApiClient.IsTransient(error) && !cancellation.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    "TheaterLog couldn't confirm the deletion. Try again when you're online; if the server already deleted your identity, this device finishes automatically.",
                    error);
            }
            await FinalizeDeletionAsync(identityId);
        }
        finally
        {
            operation.Release();
        }
        await PublishAsync();
    }

    /// <summary>Permanently removes a diary left behind by a previous identity on this device.</summary>
    public async Task ForgetOrphanAsync(string orphanIdentityId)
    {
        await operation.WaitAsync();
        try
        {
            if (orphanIdentityId == scopeIdentityId) throw new InvalidOperationException("The active diary cannot be forgotten here.");
            await store.DeleteIdentityDataAsync(orphanIdentityId);
        }
        finally { operation.Release(); }
        await PublishAsync();
    }

    /// <summary>
    /// A portable JSON copy of the diary including unsent changes. It never contains the credential or recovery code.
    /// Available even when the credential is missing or revoked.
    /// </summary>
    public string Export()
    {
        var current = State;
        var entries = current.Diary.Select(entry =>
        {
            var movie = current.MovieOrPlaceholder(entry.Value.MovieId);
            return new ExportEntry(entry.Value, movie.Title, movie.ReleaseDate, entry.Status.ToString().ToLowerInvariant());
        }).ToList();
        return JsonSerializer.Serialize(new DiaryExport(clock.GetUtcNow(), "theaterlog-diary/1", entries), ClientJson.Default.DiaryExport);
    }

    public Task SaveEditorDraftAsync(string draftKey, EditorDraft draft) =>
        scopeIdentityId is { } id ? store.SaveEditorDraftAsync(id, draftKey, draft) : Task.CompletedTask;

    public Task<EditorDraft?> EditorDraftAsync(string draftKey) =>
        scopeIdentityId is { } id ? store.EditorDraftAsync(id, draftKey) : Task.FromResult<EditorDraft?>(null);

    public Task DeleteEditorDraftAsync(string draftKey) =>
        scopeIdentityId is { } id ? store.DeleteEditorDraftAsync(id, draftKey) : Task.CompletedTask;

    /// <summary>
    /// Serializes circle administration with sync. Any failure is followed by a sync so local state matches the server.
    /// </summary>
    private async Task AdministerAsync(Func<string, Task> action)
    {
        RequireNotDemo();
        var identityId = RequireActive();
        await operation.WaitAsync();
        try
        {
            if (RequireActive() != identityId) throw new InvalidOperationException("Identity changed.");
            Interlocked.Increment(ref generation);
            await action(identityId);
        }
        catch (ApiException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            // Best-effort: a failed refresh must not replace the rejection the user needs to see.
            try { await RefreshDirectoryAsync(identityId, Interlocked.Read(ref generation), lifetime.Token); }
            catch (ApiException refresh) when (refresh.Status == HttpStatusCode.Unauthorized) { await RevokeAsync(); }
            catch (Exception) { /* The next sync reconciles the directory. */ }
            throw;
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            throw;
        }
        finally
        {
            try { await PublishSafelyAsync(); }
            finally { operation.Release(); }
            RequestSync();
        }
    }

    private Task ManageAsync(Group? target, bool? owner, Func<string, Group, Task> action)
    {
        target ??= RequireGroup();
        return AdministerAsync(async id =>
        {
            VerifyTarget(target, owner);
            // Group management URLs address a group, not an incarnation. Check again after a
            // confirmation dialog rather than trusting a stale cache after removal or rejoin.
            await RefreshDirectoryAsync(id, Interlocked.Read(ref generation), lifetime.Token);
            await action(id, VerifyTarget(target, owner));
        });
    }

    private Group VerifyTarget(Group target, bool? owner)
    {
        var group = State.Groups.FirstOrDefault(g => g.Id == target.Id);
        if (group is null || DiaryMath.SharingSignature(group) != DiaryMath.SharingSignature(target) ||
            group.OwnerId != target.OwnerId || group.Name != target.Name || group.JoinCode != target.JoinCode ||
            owner.HasValue && (group.OwnerId == RequireActive()) != owner.Value)
            throw new InvalidOperationException("Your circle or role changed. Review the circle before continuing.");
        return group;
    }

    private static void CheckMember(Group group, string id)
    {
        if (id == group.OwnerId || group.Members.All(m => m.IdentityId != id))
            throw new InvalidOperationException("Choose a current member other than the owner.");
    }

    private Task UpdateTargetAsync(string identityId, Group target, Group response)
    {
        if (response.Id != target.Id || response.MembershipId != target.MembershipId)
            throw new InvalidOperationException("Membership changed. Refresh your circles.");
        return store.UpdateCircleAsync(identityId, response);
    }

    private Group RequireGroup() => State.Group ?? throw new InvalidOperationException("Join a circle first.");

    private static string GroupPath(Group group, string? action) =>
        "groups/" + Uri.EscapeDataString(group.Id) + (action is null ? "" : "/" + action);

    private static string Required(string? text, int max, string message)
    {
        var value = text?.Trim() ?? "";
        if (value.Length == 0 || value.Length > max) throw new ArgumentException(message);
        return value;
    }
}
