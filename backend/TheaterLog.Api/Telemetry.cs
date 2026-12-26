using System.Globalization;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;

namespace TheaterLog;

public interface IAppEvents
{
    void Request(string operation, int status);
}

public sealed class AppEvents(TelemetryClient client) : IAppEvents
{
    public void Request(string operation, int status) =>
        client.TrackEvent("theaterlog.request", new Dictionary<string, string>
        {
            ["operation"] = operation,
            ["status"] = status.ToString(CultureInfo.InvariantCulture)
        });
}

// Fail closed: only our bounded, identifier-free event schema reaches ingestion.
// In particular, SDK requests/dependencies/exceptions/traces can contain URLs or credentials.
public sealed class SafeTelemetryProcessor(ITelemetryProcessor next) : ITelemetryProcessor
{
    public void Process(ITelemetry item)
    {
        if (item is not EventTelemetry { Name: "theaterlog.request" } telemetry) return;
        if (!telemetry.Properties.TryGetValue("operation", out var operation) || !Operations.Contains(operation) ||
            !telemetry.Properties.TryGetValue("status", out var status) ||
            !int.TryParse(status, NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is < 100 or > 599)
            return;
        telemetry.Properties.Clear();
        telemetry.Properties["operation"] = operation;
        telemetry.Properties["status"] = code.ToString(CultureInfo.InvariantCulture);
        telemetry.Metrics.Clear();
        telemetry.Context.GlobalProperties.Clear();
        telemetry.Context.User.Id = null;
        telemetry.Context.User.AuthenticatedUserId = null;
        telemetry.Context.User.AccountId = null;
        telemetry.Context.Session.Id = null;
        telemetry.Context.Location.Ip = null;
        telemetry.Context.Operation.Id = null;
        telemetry.Context.Operation.ParentId = null;
        telemetry.Context.Operation.Name = operation;
        telemetry.Context.Cloud.RoleName = "TheaterLog";
        next.Process(item);
    }

    private static readonly HashSet<string> Operations =
    [
        "identity.create", "identity.recover", "me.get", "me.delete", "groups.create", "groups.join",
        "groups.get", "groups.delete", "groups.leave", "groups.removeMember", "groups.owner", "groups.invite",
        "groups.unshare", "groups.feed", "groups.stats", "groups.wishlist", "groups.wishlist.get", "groups.wishlist.put",
        "groups.react", "groups.unreact", "groups.comment", "groups.uncomment", "movies.search", "movies.get", "movies.details", "movies.details.upstream",
        "notifications.configuration", "notifications.device", "notifications.delivery",
        "viewings.put", "viewings.delete", "diary.get", "sync.get", "unknown"
    ];

    public static string Operation(string method, string[] path) => (method, path) switch
    {
        ("POST", ["identity"]) => "identity.create",
        ("POST", ["identity", "recover"]) => "identity.recover",
        ("GET", ["me"]) => "me.get",
        ("DELETE", ["me"]) => "me.delete",
        ("POST", ["groups"]) => "groups.create",
        ("POST", ["groups", "join"]) => "groups.join",
        ("GET", ["groups", _]) => "groups.get",
        ("DELETE", ["groups", _]) => "groups.delete",
        ("DELETE", ["groups", _, "membership"]) => "groups.leave",
        ("DELETE", ["groups", _, "members", _]) => "groups.removeMember",
        ("PUT", ["groups", _, "owner"]) => "groups.owner",
        ("PUT", ["groups", _, "invite"]) => "groups.invite",
        ("DELETE", ["groups", _, "shares"]) => "groups.unshare",
        ("GET", ["groups", _, "feed"]) => "groups.feed",
        ("GET", ["groups", _, "matches"]) => "groups.matches",
        ("GET", ["groups", _, "wrapped"]) => "groups.wrapped",
        ("GET", ["groups", _, "wishlist"]) => "groups.wishlist",
        ("GET", ["groups", _, "wishlist", _]) => "groups.wishlist.get",
        ("PUT", ["groups", _, "wishlist", _]) => "groups.wishlist.put",
        ("GET", ["groups", _, "movies", _, "stats"]) => "groups.stats",
        ("PUT", ["groups", _, "viewings", _, _, "reaction"]) => "groups.react",
        ("DELETE", ["groups", _, "viewings", _, _, "reaction"]) => "groups.unreact",
        ("PUT", ["groups", _, "viewings", _, _, "comments", _]) => "groups.comment",
        ("DELETE", ["groups", _, "viewings", _, _, "comments", _]) => "groups.uncomment",
        ("GET", ["movies", "search"]) => "movies.search",
        ("GET", ["movies", _, "details"]) => "movies.details",
        ("GET", ["movies", _]) => "movies.get",
        ("PUT", ["viewings", _]) => "viewings.put",
        ("DELETE", ["viewings", _]) => "viewings.delete",
        ("GET", ["diary"]) => "diary.get",
        ("GET", ["sync"]) => "sync.get",
        ("GET", ["notifications", "configuration"]) => "notifications.configuration",
        ("PUT", ["notifications", "device"]) => "notifications.device",
        _ => "unknown"
    };
}
