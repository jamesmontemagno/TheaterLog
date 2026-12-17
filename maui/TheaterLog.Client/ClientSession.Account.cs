using System.Net;
using System.Text.Json;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    public const int MaxGroupNameLength = 80;
    public const int MaxDisplayNameLength = 60;

    public Task CreateGroupAsync(string name, string displayName, CancellationToken cancellation = default)
    {
        var cleanName = Required(name, MaxGroupNameLength, "Enter a circle name of 80 characters or fewer.");
        var cleanDisplay = Required(displayName, MaxDisplayNameLength, "Enter a display name of 60 characters or fewer.");
        return AdministerAsync(async identityId =>
            await AdoptAsync(identityId, await api.PostAsync("groups", new CreateGroupInput(cleanName, cleanDisplay),
                ClientJson.Default.CreateGroupInput, ClientJson.Default.Group, cancellation)));
    }

    public Task JoinGroupAsync(string joinCode, string displayName, CancellationToken cancellation = default)
    {
        var code = Required(joinCode, 64, "Enter the circle's join code.");
        var cleanDisplay = Required(displayName, MaxDisplayNameLength, "Enter a display name of 60 characters or fewer.");
        return AdministerAsync(async identityId =>
            await AdoptAsync(identityId, await api.PostAsync("groups/join", new JoinInput(code, cleanDisplay),
                ClientJson.Default.JoinInput, ClientJson.Default.Group, cancellation)));
    }

    /// <summary>Renames the circle (owner only).</summary>
    public Task RenameGroupAsync(string name, CancellationToken cancellation = default)
    {
        var cleanName = Required(name, MaxGroupNameLength, "Enter a circle name of 80 characters or fewer.");
        return AdministerAsync(async identityId =>
        {
            var group = RequireGroup();
            await AdoptAsync(identityId, await api.PutAsync(GroupPath(group, "name"), new GroupNameInput(cleanName),
                ClientJson.Default.GroupNameInput, ClientJson.Default.Group, cancellation));
        });
    }

    /// <summary>Enables a fresh join code (rotating any old one) or disables joining.</summary>
    public Task SetInviteAsync(bool enabled, CancellationToken cancellation = default) => AdministerAsync(async identityId =>
    {
        var group = RequireGroup();
        await AdoptAsync(identityId, await api.PutAsync(GroupPath(group, "invite"), new InviteInput(enabled),
            ClientJson.Default.InviteInput, ClientJson.Default.Group, cancellation));
    });

    public Task TransferOwnershipAsync(string memberIdentityId, CancellationToken cancellation = default) => AdministerAsync(async identityId =>
    {
        var group = RequireGroup();
        await AdoptAsync(identityId, await api.PutAsync(GroupPath(group, "owner"), new OwnerInput(memberIdentityId),
            ClientJson.Default.OwnerInput, ClientJson.Default.Group, cancellation));
    });

    public Task RemoveMemberAsync(string memberIdentityId, CancellationToken cancellation = default) => AdministerAsync(async identityId =>
    {
        var group = RequireGroup();
        await api.DeleteAsync(GroupPath(group, "members/" + Uri.EscapeDataString(memberIdentityId)), cancellation);
        await AdoptAsync(identityId, group with { Members = group.Members.Where(m => m.IdentityId != memberIdentityId).ToList() });
        await AdoptAsync(identityId, await api.GetAsync(GroupPath(group, null), ClientJson.Default.Group, cancellation));
    });

    /// <summary>Leaves the circle, or deletes it when <paramref name="deleteGroup"/> is set (owner only).</summary>
    public Task LeaveGroupAsync(bool deleteGroup = false, CancellationToken cancellation = default) => AdministerAsync(async identityId =>
    {
        var group = RequireGroup();
        await api.DeleteAsync(GroupPath(group, deleteGroup ? null : "membership"), cancellation);
        await AdoptAsync(identityId, null);
    });

    /// <summary>Withdraws visit and wishlist shares. The private diary and personal wishlist stay on this device.</summary>
    public Task WithdrawSharesAsync(CancellationToken cancellation = default) => AdministerAsync(async identityId =>
    {
        var group = RequireGroup();
        await api.DeleteAsync(GroupPath(group, "shares"), cancellation);
        await store.ClearSharedWishlistAsync(identityId);
        var me = await api.GetAsync("me", ClientJson.Default.Me, cancellation);
        if (me.IdentityId != identityId)
            throw new ApiException(HttpStatusCode.Unauthorized, "identity_changed", "Recover your identity to continue.");
        await AdoptAsync(identityId, me.Group);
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
        if (orphanIdentityId == scopeIdentityId) throw new InvalidOperationException("The active diary cannot be forgotten here.");
        await operation.WaitAsync();
        try { await store.DeleteIdentityDataAsync(orphanIdentityId); }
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
            Interlocked.Increment(ref generation);
            await action(identityId);
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            throw;
        }
        finally
        {
            operation.Release();
            await PublishSafelyAsync();
            RequestSync();
        }
    }

    private async Task AdoptAsync(string identityId, Group? group)
    {
        await store.AdoptGroupAsync(identityId, group);
        await PublishAsync();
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
