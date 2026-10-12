using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TheaterLog.Client;

public sealed class ApiException(HttpStatusCode status, string code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
}

public sealed class ApiClient
{
    private readonly HttpClient http;
    private readonly Uri baseUri;
    public string? Credential { private get; set; }

    public ApiClient(HttpClient http, string endpoint)
    {
        this.http = http;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath.TrimEnd('/') != "/api/v1")
            throw new ArgumentException("Configure an HTTPS API URL ending in /api/v1. The placeholder is not a demo.", nameof(endpoint));
        baseUri = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    public Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Get, path, null, type, cancellation);

    public Task<T> PostAsync<B, T>(string path, B body, JsonTypeInfo<B> bodyType,
        JsonTypeInfo<T> type, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(body, bodyType), type, cancellation);

    public Task<Viewing> PutViewingAsync(PendingViewing pending, CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Put, $"viewings/{Uri.EscapeDataString(pending.Id)}",
            JsonContent.Create(pending.Write, ClientJson.Default.PutViewing), ClientJson.Default.Viewing, cancellation);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? body,
        JsonTypeInfo<T> type, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = body };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (Credential is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Credential);
        using var response = await http.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            ApiError? error = null;
            try { error = await response.Content.ReadFromJsonAsync(ClientJson.Default.ApiError, cancellation); }
            catch (JsonException) { /* A proxy can return a non-JSON error; retain the HTTP status. */ }
            throw new ApiException(response.StatusCode, error?.Code ?? "http_error",
                error?.Message ?? $"The server could not complete this request ({(int)response.StatusCode}).");
        }
        return await response.Content.ReadFromJsonAsync(type, cancellation)
            ?? throw new JsonException("The API returned an empty response.");
    }
}
