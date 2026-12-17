namespace TheaterLog;

public record PushConfiguration(bool Enabled);
public record PutPushDevice(string Platform, string Token, string? GroupId, string? MembershipId, bool Logs, bool Wishlist,
    bool Replies = false);
