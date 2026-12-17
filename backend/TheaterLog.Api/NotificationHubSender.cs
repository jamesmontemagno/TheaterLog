using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TheaterLog;

public interface IPushSender
{
    bool Enabled { get; }
    Task Send(PutPushDevice device, PushEvent notification);
}

public sealed class PushDeliveryException(int status) : Exception("The push provider could not accept the notification.")
{
    public int Status { get; } = status;
}

public sealed class NotificationHubSender : IPushSender, IDisposable
{
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly Uri? resource;
    private readonly string? keyName;
    private readonly byte[]? key;
    private readonly bool ownsClient;

    public NotificationHubSender(TimeProvider clock) : this(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) },
        clock, Environment.GetEnvironmentVariable("PUSH_ENABLED") == "true",
        Environment.GetEnvironmentVariable("NOTIFICATION_HUB_CONNECTION_STRING"),
        Environment.GetEnvironmentVariable("NOTIFICATION_HUB_NAME"))
    {
        ownsClient = true;
    }

    public NotificationHubSender(HttpClient http, TimeProvider clock, bool enabled, string? connection, string? hubName)
    {
        this.http = http;
        this.clock = clock;
        Enabled = enabled;
        if (!enabled) return;
        const string error = "Configure a valid Notification Hubs connection string and hub name before enabling push.";
        if (string.IsNullOrEmpty(hubName) || hubName.Length > 100 ||
            hubName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new InvalidOperationException(error);
        var parts = (connection ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToArray();
        if (parts.Any(p => p.Length != 2) || parts.Select(p => p[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != parts.Length)
            throw new InvalidOperationException(error);
        var values = parts.ToDictionary(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue("Endpoint", out var endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "sb" || !uri.Host.EndsWith(".servicebus.windows.net", StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            !values.TryGetValue("SharedAccessKeyName", out keyName) || string.IsNullOrEmpty(keyName) ||
            !values.TryGetValue("SharedAccessKey", out var secret) ||
            (values.TryGetValue("EntityPath", out var entityPath) && entityPath != hubName))
            throw new InvalidOperationException(error);
        try { _ = Convert.FromBase64String(secret); }
        catch (FormatException) { throw new InvalidOperationException(error); }
        key = Encoding.UTF8.GetBytes(secret);
        if (key.Length == 0) throw new InvalidOperationException(error);
        resource = new Uri("https://" + uri.Host + "/" + hubName);
    }

    public bool Enabled { get; }

    public async Task Send(PutPushDevice device, PushEvent notification)
    {
        if (!Enabled) throw new PushDeliveryException(503);
        var escaped = Uri.EscapeDataString(resource!.AbsoluteUri.ToLowerInvariant());
        var expires = clock.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Uri.EscapeDataString(Convert.ToBase64String(HMACSHA256.HashData(key!,
            Encoding.UTF8.GetBytes(escaped + "\n" + expires))));
        using var request = new HttpRequestMessage(HttpMethod.Post, resource.AbsoluteUri + "/messages?api-version=2020-06&direct");
        request.Headers.Add("Authorization", $"SharedAccessSignature sr={escaped}&sig={signature}&se={expires}&skn={Uri.EscapeDataString(keyName!)}");
        request.Headers.Add("ServiceBusNotification-Format", device.Platform);
        request.Headers.Add("ServiceBusNotification-DeviceHandle", device.Token);
        if (device.Platform == "apple")
        {
            request.Headers.Add("apns-push-type", "alert");
            request.Headers.Add("apns-collapse-id", notification.Id);
            request.Headers.Add("apns-expiration", notification.CreatedAt.AddHours(24).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }
        request.Content = new StringContent(Payload(device.Platform, notification, clock.GetUtcNow()), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new PushDeliveryException((int)response.StatusCode);
    }

    public static string Payload(string platform, PushEvent notification, DateTimeOffset now)
    {
        var body = notification.Kind switch
        {
            "log" => "Someone logged a movie in your circle. Open TheaterLog to catch up.",
            "wishlist" => "Someone added a movie to your circle wishlist. Open TheaterLog to catch up.",
            "reply" => "Someone replied to a movie log in your circle. Open TheaterLog to catch up.",
            _ => throw new ArgumentOutOfRangeException(nameof(notification), "Unknown notification kind.")
        };
        if (platform == "apple")
            return JsonSerializer.Serialize(new
            {
                aps = new { alert = new { title = "TheaterLog", body }, sound = "default" },
                eventId = notification.Id, kind = notification.Kind
            }, Json.Options);
        var seconds = Math.Clamp((int)(notification.CreatedAt.AddHours(24) - now).TotalSeconds, 0, 86400);
        return JsonSerializer.Serialize(new
        {
            message = new
            {
                notification = new { title = "TheaterLog", body },
                data = new { eventId = notification.Id, kind = notification.Kind },
                android = new
                {
                    ttl = seconds.ToString(CultureInfo.InvariantCulture) + "s",
                    notification = new { channel_id = "circle_activity", tag = notification.Id, icon = "ic_stat_ticket" }
                }
            }
        }, Json.Options);
    }

    public void Dispose()
    {
        if (ownsClient) http.Dispose();
    }
}
