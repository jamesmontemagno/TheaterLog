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
            (path, token) => api.DeleteAsync(path, ClientJson.Default.CommentsResult, token),
            "You can delete your own replies and replies on your visits.", "Couldn't delete the reply. Check your connection and try again.",
            cancellation);
    }

    private async Task<IReadOnlyList<FeedComment>> SendCommentAsync(FeedItem item, Group group, string commentId,
        Func<IReadOnlyList<FeedComment>, IReadOnlyList<FeedComment>> apply,
        Func<string, CancellationToken, Task<CommentsResult>> send, string forbidden, string offline, CancellationToken cancellation)
    {
        var identityId = RequireActive();
        var epoch = Interlocked.Read(ref generation);
        var expected = CheckItem(item);
        var signature = DiaryMath.SharingSignature(group);
        var key = new PreviewKey(identityId, expected.CircleRevision, item.IdentityId, item.Id, true);
        if (!previews.TryAdd(key, f => f with { Comments = apply(f.Comments) }))
            throw new InvalidOperationException("Wait for the previous reply to finish.");
        var path = $"groups/{Uri.EscapeDataString(group.Id)}/viewings/{Uri.EscapeDataString(item.IdentityId)}/" +
            $"{Uri.EscapeDataString(item.Id)}/comments/{Uri.EscapeDataString(commentId)}";
        try
        {
            await PublishAsync();
            GuardSelection(expected);
            Guard(epoch);
            var result = await send(path, cancellation);
            Guard(epoch);
            GuardSelection(expected);
            await store.UpdateFeedCommentsAsync(identityId, signature, expected.CircleRevision, item.IdentityId, item.Id, result.Comments);
            return result.Comments;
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
                    throw new InvalidOperationException(forbidden, error);
                case ApiException api:
                    throw new InvalidOperationException(api.Message, error);
                default:
                    if (ApiClient.IsTransient(error)) throw new InvalidOperationException(offline, error);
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
