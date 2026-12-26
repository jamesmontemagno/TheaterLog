using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TheaterLog.Client;

public sealed class ApiException(HttpStatusCode status, string code, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed class ApiClient
{
    public const int MovieBucketLimit = 60;
    private readonly HttpClient http;
    private readonly Uri baseUri;

    public ApiClient(HttpClient http, string endpoint, TimeProvider? clock = null, int movieBucketLimit = MovieBucketLimit)
    {
        this.http = http;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath.TrimEnd('/') != "/api/v1")
            throw new ArgumentException("Configure an HTTPS API URL ending in /api/v1. The placeholder is not a demo.", nameof(endpoint));
        baseUri = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
        MovieBudget = new RequestBudget(movieBucketLimit, TimeSpan.FromMinutes(1), clock);
    }

    public string? Credential { private get; set; }

    /// <summary>Shared pacing for the backend's 60-per-minute feed/statistics/movie/wishlist bucket.</summary>
    public RequestBudget MovieBudget { get; }

    /// <param name="budgetReserve">Background work passes a reserve so interactive requests keep headroom.</param>
    public Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellation = default, int budgetReserve = 0) =>
        SendAsync(HttpMethod.Get, path, null, type, true, cancellation, budgetReserve);

    public Task<T> PostAsync<B, T>(string path, B body, JsonTypeInfo<B> bodyType,
        JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(body, bodyType), type, true, cancellation);

    /// <summary>Identity creation and recovery never carry an existing bearer credential.</summary>
    public Task<T> PostAnonymousAsync<B, T>(string path, B body, JsonTypeInfo<B> bodyType,
        JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(body, bodyType), type, false, cancellation);

    public Task<T> PutAsync<B, T>(string path, B body, JsonTypeInfo<B> bodyType,
        JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Put, path, JsonContent.Create(body, bodyType), type, true, cancellation);

    public Task<T> DeleteAsync<B, T>(string path, B body, JsonTypeInfo<B> bodyType,
        JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Delete, path, JsonContent.Create(body, bodyType), type, true, cancellation);

    /// <summary>Administrative deletes return HTTP 204 without a JSON body.</summary>
    public async Task DeleteAsync(string path, CancellationToken cancellation = default)
    {
        using var response = await SendCoreAsync(HttpMethod.Delete, path, null, true, cancellation);
    }

    /// <summary>A bodiless delete that returns a JSON result.</summary>
    public Task<T> DeleteAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Delete, path, null, type, true, cancellation);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? body,
        JsonTypeInfo<T> type, bool authenticated, CancellationToken cancellation, int budgetReserve = 0)
    {
        using var response = await SendCoreAsync(method, path, body, authenticated, cancellation, budgetReserve);
        if (response.StatusCode == HttpStatusCode.NoContent)
            throw new JsonException("The API returned no content where a result was required.");
        return await response.Content.ReadFromJsonAsync(type, cancellation)
            ?? throw new JsonException("The API returned an empty response.");
    }

    private async Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string path, HttpContent? body,
        bool authenticated, CancellationToken cancellation, int budgetReserve = 0)
    {
        if (UsesMovieBucket(method, path) && !MovieBudget.TryAcquire(budgetReserve, out var wait))
            throw RateLimited(wait);
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = body };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (authenticated && Credential is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Credential);
        var response = await http.SendAsync(request, cancellation);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var retryAfter = RetryAfter(response);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && UsesMovieBucket(method, path))
                MovieBudget.BlockFor(retryAfter ?? TimeSpan.FromMinutes(1));
            ApiError? error = null;
            try { error = await response.Content.ReadFromJsonAsync(ClientJson.Default.ApiError, cancellation); }
            catch (JsonException) { /* A proxy can return a non-JSON error; retain the HTTP status. */ }
            catch (NotSupportedException) { /* Missing or unexpected content type. */ }
            throw new ApiException(response.StatusCode, error?.Code ?? "http_error",
                error?.Message ?? $"The server could not complete this request ({(int)response.StatusCode}).", retryAfter);
        }
    }

    public static bool IsTransient(Exception error) => error switch
    {
        ApiException api => (int)api.Status >= 500 || api.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout,
        HttpRequestException or TaskCanceledException or TimeoutException or IOException => true,
        _ => false
    };

    private static ApiException RateLimited(TimeSpan wait)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        return new ApiException(HttpStatusCode.TooManyRequests, "rate_limited",
            $"TheaterLog is pacing movie requests. Try again in {seconds} seconds.", wait);
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    private static bool UsesMovieBucket(HttpMethod method, string path)
    {
        var route = path.Split('?')[0].Split('/');
        if (route is ["groups", _, "wishlist"] or ["groups", _, "wishlist", _])
            return method == HttpMethod.Get || method == HttpMethod.Put;
        if (method != HttpMethod.Get) return false;
        return route[0] == "movies" || route is ["groups", _, "feed"] or ["groups", _, "matches"] or ["groups", _, "wrapped"] ||
            route is ["groups", _, "movies", _, "stats"];
    }
}
