namespace TheaterLog;

public record PushConfiguration(bool Enabled);
public record PutPushDevice(string Platform, string Token, string? GroupId, string? MembershipId, bool Logs, bool Wishlist,
    bool Replies = false, bool Reactions = false)
{
    public bool HasEnabledAlerts() => Logs || Wishlist || Replies || Reactions;
}
