using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    /// <summary>
    /// Toggles your emoji on a friend's log: the same emoji clears it, another swaps it. The cached feed updates
    /// immediately and reverts if the server refuses or cannot be reached. Returns the reactions now shown.
    /// </summary>
    public async Task<IReadOnlyList<FeedReaction>> ReactAsync(FeedItem item, string kind, CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        if (!ReactionKinds.All.Contains(kind)) throw new ArgumentException("Choose one of the circle's reactions.", nameof(kind));
        if (item.IdentityId == identityId) throw new InvalidOperationException("You can react to friends' visits, not your own.");
        if (State.Group is not { } group) throw new InvalidOperationException("Join a circle to react to friends' visits.");
        var me = group.Members.FirstOrDefault(m => m.IdentityId == identityId)?.DisplayName ?? "You";
        var next = ReactionPresentation.Toggle(item.Reactions, identityId, kind);
        var epoch = Interlocked.Read(ref generation);
        var expected = CheckItem(item);
        var signature = DiaryMath.SharingSignature(group);
        var key = new PreviewKey(identityId, expected.CircleRevision, item.IdentityId, item.Id, false);
        if (!previews.TryAdd(key, f => f with { Reactions = ReactionPresentation.Apply(f.Reactions, identityId, me, next) }))
            throw new InvalidOperationException("Wait for the previous reaction to finish.");
        var path = $"groups/{Uri.EscapeDataString(group.Id)}/viewings/{Uri.EscapeDataString(item.IdentityId)}/{Uri.EscapeDataString(item.Id)}/reaction";
        try
        {
            await PublishAsync();
            GuardSelection(expected);
            Guard(epoch);
            var result = next is null
                ? await api.DeleteAsync(path, ClientJson.Default.ReactionsResult, cancellation)
                : await api.PutAsync(path, new ReactionInput(next), ClientJson.Default.ReactionInput, ClientJson.Default.ReactionsResult, cancellation);
            Guard(epoch);
            GuardSelection(expected);
            await store.UpdateFeedReactionsAsync(identityId, signature, expected.CircleRevision, item.IdentityId, item.Id, result.Reactions);
            return result.Reactions;
        }
        catch (Exception error)
        {
            Guard(epoch);
            GuardSelection(expected);
            switch (error)
            {
                case ApiException { Status: HttpStatusCode.Unauthorized }:
                    await RevokeAndPublishAsync();
                    throw;
                case ApiException { Status: HttpStatusCode.NotFound }:
                    throw new InvalidOperationException("This visit is no longer shared with your circle. Refresh to update the feed.", error);
                case ApiException { Status: HttpStatusCode.Forbidden }:
                    await RefreshDirectoryAsync(identityId, epoch, cancellation);
                    throw new InvalidOperationException("You can only react to visits from your circle.", error);
                case ApiException api:
                    throw new InvalidOperationException(api.Message, error);
                default:
                    if (ApiClient.IsTransient(error))
                        throw new InvalidOperationException("Couldn't send your reaction. Check your connection and try again.", error);
                    throw;
            }
        }
        finally
        {
            previews.TryRemove(key, out _);
            await PublishSafelyAsync();
        }
    }
}
