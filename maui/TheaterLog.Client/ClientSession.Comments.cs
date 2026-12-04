using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    /// <summary>
    /// Replies to a shared visit in your circle, including your own. The reply shows in the cached feed immediately and
    /// is withdrawn if the server refuses or cannot be reached. Reuse <paramref name="commentId"/> to retry the same
    /// reply after a failure; the server then stores it at most once. Returns the replies now shown.
    /// </summary>
    public async Task<IReadOnlyList<FeedComment>> CommentAsync(FeedItem item, string text, string? commentId = null,
        CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var body = CommentPresentation.Normalize(text)
            ?? throw new ArgumentException($"Replies need 1 to {CommentLimits.MaxLength} characters.", nameof(text));
        if (State.Group is not { } group) throw new InvalidOperationException("Join a circle to reply to visits.");
        var id = commentId ?? Guid.NewGuid().ToString("D");
        var me = group.Members.FirstOrDefault(m => m.IdentityId == identityId)?.DisplayName ?? "You";
        var pending = new FeedComment(id, identityId, me, body, clock.GetUtcNow());
        return await SendCommentAsync(item, group, id,
            comments => CommentPresentation.Insert(comments, pending),
            comments => CommentPresentation.Remove(comments, id),
            (path, token) => api.PutAsync(path, new CommentInput(body), ClientJson.Default.CommentInput, ClientJson.Default.CommentsResult, token),
            "You can only reply to visits from your circle.", "Couldn't send your reply. Check your connection and try again.", cancellation);
    }

    /// <summary>Deletes your reply, or anyone's reply on your own visit. The reply disappears at once and returns on failure.</summary>
    public async Task<IReadOnlyList<FeedComment>> DeleteCommentAsync(FeedItem item, FeedComment comment, CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        if (!CommentPresentation.CanDelete(item, comment, identityId))
            throw new InvalidOperationException("You can delete your own replies and replies on your visits.");
        if (State.Group is not { } group) throw new InvalidOperationException("Join a circle to manage replies.");
        return await SendCommentAsync(item, group, comment.Id,
            comments => CommentPresentation.Remove(comments, comment.Id),
            comments => CommentPresentation.Insert(comments, comment),
            (path, token) => api.DeleteAsync(path, ClientJson.Default.CommentsResult, token),
            "You can delete your own replies and replies on your visits.", "Couldn't delete the reply. Check your connection and try again.",
            cancellation);
    }

    private async Task<IReadOnlyList<FeedComment>> SendCommentAsync(FeedItem item, Group group, string commentId,
        Func<IReadOnlyList<FeedComment>, IReadOnlyList<FeedComment>> apply, Func<IReadOnlyList<FeedComment>, IReadOnlyList<FeedComment>> revert,
        Func<string, CancellationToken, Task<CommentsResult>> send, string forbidden, string offline, CancellationToken cancellation)
    {
        var identityId = RequireActive();
        var epoch = Interlocked.Read(ref generation);
        await store.UpdateFeedCommentsAsync(identityId, item.IdentityId, item.Id, apply);
        await PublishAsync();
        var path = $"groups/{Uri.EscapeDataString(group.Id)}/viewings/{Uri.EscapeDataString(item.IdentityId)}/" +
            $"{Uri.EscapeDataString(item.Id)}/comments/{Uri.EscapeDataString(commentId)}";
        try
        {
            var result = await send(path, cancellation);
            Guard(epoch);
            await store.UpdateFeedCommentsAsync(identityId, item.IdentityId, item.Id, _ => result.Comments);
            await PublishAsync();
            return result.Comments;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (Interlocked.Read(ref generation) != epoch) throw;
            // Undo only this change, so a concurrent reply on the same visit stays visible.
            await store.UpdateFeedCommentsAsync(identityId, item.IdentityId, item.Id, revert);
            await PublishAsync();
            switch (error)
            {
                case ApiException { Status: HttpStatusCode.Unauthorized }:
                    await RevokeAndPublishAsync();
                    throw;
                case ApiException { Status: HttpStatusCode.NotFound }:
                    throw new InvalidOperationException("This visit is no longer shared with your circle. Refresh to update the feed.", error);
                case ApiException { Status: HttpStatusCode.Forbidden }:
                    throw new InvalidOperationException(forbidden, error);
                case ApiException api:
                    throw new InvalidOperationException(api.Message, error);
                default:
                    if (ApiClient.IsTransient(error)) throw new InvalidOperationException(offline, error);
                    throw;
            }
        }
    }
}
