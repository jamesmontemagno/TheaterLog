namespace TheaterLog;

public record PushConfiguration(bool Enabled);
public record PushSubscription(string GroupId, string MembershipId, bool Logs, bool Wishlist, bool Replies, bool Reactions);
public record PutPushDevice(string Platform, string Token, string? GroupId, string? MembershipId, bool Logs, bool Wishlist,
    bool Replies = false, bool Reactions = false, IReadOnlyList<PushSubscription>? Subscriptions = null)
{
    public bool HasEnabledAlerts() => Subscriptions?.Count > 0 || Logs || Wishlist || Replies || Reactions;
}
