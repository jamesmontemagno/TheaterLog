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
        await store.UpdateFeedReactionsAsync(identityId, item.IdentityId, item.Id,
            ReactionPresentation.Apply(item.Reactions, identityId, me, next));
        await PublishAsync();
        var path = $"groups/{Uri.EscapeDataString(group.Id)}/viewings/{Uri.EscapeDataString(item.IdentityId)}/{Uri.EscapeDataString(item.Id)}/reaction";
        try
        {
            var result = next is null
                ? await api.DeleteAsync(path, ClientJson.Default.ReactionsResult, cancellation)
                : await api.PutAsync(path, new ReactionInput(next), ClientJson.Default.ReactionInput, ClientJson.Default.ReactionsResult, cancellation);
            Guard(epoch);
            await store.UpdateFeedReactionsAsync(identityId, item.IdentityId, item.Id, result.Reactions);
            await PublishAsync();
            return result.Reactions;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (Interlocked.Read(ref generation) != epoch) throw;
            await store.UpdateFeedReactionsAsync(identityId, item.IdentityId, item.Id, item.Reactions);
            await PublishAsync();
            switch (error)
            {
                case ApiException { Status: HttpStatusCode.Unauthorized }:
                    await RevokeAndPublishAsync();
                    throw;
                case ApiException { Status: HttpStatusCode.NotFound }:
                    throw new InvalidOperationException("This visit is no longer shared with your circle. Refresh to update the feed.", error);
                case ApiException { Status: HttpStatusCode.Forbidden }:
                    throw new InvalidOperationException("You can only react to visits from your circle.", error);
                case ApiException api:
                    throw new InvalidOperationException(api.Message, error);
                default:
                    if (ApiClient.IsTransient(error))
                        throw new InvalidOperationException("Couldn't send your reaction. Check your connection and try again.", error);
                    throw;
            }
        }
    }
}
