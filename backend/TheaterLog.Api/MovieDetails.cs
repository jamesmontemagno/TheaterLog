using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TheaterLog;

public sealed partial class TmdbMovies
{
    public async Task<MovieDetails> Details(int id)
    {
        if (id <= 0) throw ApiException.Bad("movieId must be positive.");
        var key = "details_v1_" + id;
        var leaseKey = "details_lock_" + id;
        for (var attempt = 0; attempt < 48; attempt++)
        {
            var cached = await store.Get("movies", key);
            if (cached?.As<CacheValue>() is { } value && value.ExpiresAt > clock.GetUtcNow())
                return JsonSerializer.Deserialize<MovieDetails>(value.Json, Json.Options) ?? throw ApiException.Missing();

            var lease = await store.Get("movies", leaseKey);
            if (lease is not null && lease.As<CacheValue>().ExpiresAt > clock.GetUtcNow())
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250));
                continue;
            }
            var owner = Security.Id();
            try
            {
                await store.Commit("movies", [Write.Put(leaseKey,
                    new CacheValue(owner, clock.GetUtcNow().AddSeconds(30)), lease?.ETag)]);
            }
            catch (ApiException error) when (error.Status == 409) { continue; }

            // Re-read after acquiring the lease: another worker may have filled the cache
            // between our cache read and its lease release.
            var held = await store.Get("movies", leaseKey);
            if (held?.As<CacheValue>().Json != owner) continue;
            try
            {
                cached = await store.Get("movies", key);
                if (cached?.As<CacheValue>() is { } filled && filled.ExpiresAt > clock.GetUtcNow())
                    return JsonSerializer.Deserialize<MovieDetails>(filled.Json, Json.Options) ?? throw ApiException.Missing();
                MovieDetails? details;
                try { details = await FetchDetails(id); }
                catch (ApiException error) when (error.Status == 404) { details = null; }
                var write = Write.Put(key, new CacheValue(JsonSerializer.Serialize(details, Json.Options),
                    clock.GetUtcNow() + (details is null ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7))), cached?.ETag);
                if (write.Value!.Length > 30000)
                    throw UnavailableDetails("Movie details exceeded the cache size limit.");
                // The lease ETag fences a late worker whose lease has expired or been swept.
                for (var commitAttempt = 0; ; commitAttempt++)
                {
                    try
                    {
                        await store.Commit("movies", [write, Write.Delete(held)]);
                        break;
                    }
                    catch (ApiException error) when (error.Status == 409 && commitAttempt < 2)
                    {
                        var currentLease = await store.Get("movies", leaseKey);
                        if (currentLease?.ETag != held.ETag)
                            throw UnavailableDetails("Movie details changed while loading. Please try again.");
                        // The expiration sweep can delete the old cache while HTTP is in flight.
                        // Retry the same mapped result, not the upstream request.
                        cached = await store.Get("movies", key);
                        write = write with { ETag = cached?.ETag };
                    }
                }
                return details ?? throw ApiException.Missing();
            }
            finally
            {
                var current = await store.Get("movies", leaseKey);
                if (current?.As<CacheValue>().Json == owner)
                    try { await store.Commit("movies", [Write.Delete(current)]); }
                    catch (ApiException error) when (error.Status == 409) { }
            }
        }
        throw UnavailableDetails("Movie details are being loaded. Please try again.");
    }

    private async Task<MovieDetails> FetchDetails(int id)
    {
        await throttle.Check("tmdbUpstream", "global", 100);
        var token = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) throw UnavailableDetails("Movie lookup is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.themoviedb.org/3/movie/{id}?language=en-US&append_to_response=credits,release_dates,videos");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        HttpResponseMessage response;
        var span = RequestTrace.Upstream("details");
        try { response = await http.SendAsync(request, timeout.Token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            RequestTrace.Finish(span, 503);
            events?.Request("movies.details.upstream", 503);
            throw UnavailableDetails("Movie details are temporarily unavailable.");
        }
        RequestTrace.Finish(span, (int)response.StatusCode);
        using (response)
        {
            events?.Request("movies.details.upstream", (int)response.StatusCode);
            if (response.StatusCode == HttpStatusCode.NotFound) throw ApiException.Missing();
            if (!response.IsSuccessStatusCode) throw UnavailableDetails("Movie details are temporarily unavailable.");
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                if (json.RootElement.TryGetProperty("id", out var movieId) &&
                    (movieId.ValueKind != JsonValueKind.Number || !movieId.TryGetInt32(out var returnedId) || returnedId != id))
                    throw new JsonException();
                return MapDetails(id, json.RootElement, clock.GetUtcNow());
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or TaskCanceledException)
            { throw UnavailableDetails("Movie details returned an invalid response."); }
        }
    }

    private static ApiException UnavailableDetails(string message) => new(503, "movies_unavailable", message);

    private static MovieDetails MapDetails(int id, JsonElement root, DateTimeOffset now)
    {
        static JsonElement Child(JsonElement item, string name) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;
        static IEnumerable<JsonElement> Items(JsonElement item) =>
            item.ValueKind == JsonValueKind.Array ? item.EnumerateArray() : [];
        static int? Number(JsonElement item) =>
            item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number) ? number : null;
        static string? Text(JsonElement item, string name, int limit)
        {
            var field = Child(item, name);
            var text = field.ValueKind == JsonValueKind.String ? field.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(text)) return null;
            var length = Math.Min(text.Length, limit);
            if (char.IsHighSurrogate(text[length - 1])) length--;
            return text[..length];
        }
        var credits = Child(root, "credits");
        var directors = Items(Child(credits, "crew"))
            .Where(item => Text(item, "job", 80) == "Director")
            .Select(item => Text(item, "name", 80)).OfType<string>().Distinct().Take(5).ToArray();
        var cast = Items(Child(credits, "cast")).OrderBy(item =>
            Number(Child(item, "order")) ?? int.MaxValue)
            .Where(item => Text(item, "name", 80) is not null).Take(10)
            .Select(item => new MovieCast(Text(item, "name", 80)!, Text(item, "character", 120),
                SafeProfile(Text(item, "profile_path", 100)))).ToArray();
        var certification = Items(Child(Child(root, "release_dates"), "results"))
            .Where(item => Text(item, "iso_3166_1", 2) == "US")
            .SelectMany(item => Items(Child(item, "release_dates")))
            .OrderBy(item => Number(Child(item, "type")) is 3 ? 0 : 1)
            .Select(item => Text(item, "certification", 20)).OfType<string>().FirstOrDefault();
        var trailer = Items(Child(Child(root, "videos"), "results"))
            .Where(item => Text(item, "site", 20) == "YouTube" && Text(item, "type", 20) == "Trailer")
            .OrderByDescending(item => Child(item, "official").ValueKind == JsonValueKind.True)
            .ThenByDescending(item => Text(item, "iso_639_1", 2) == "en")
            .Select(item => Text(item, "key", 100))
            .FirstOrDefault(key => key is not null && Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{11}\z"));
        return new(id, 1, Text(root, "tagline", 240), Text(root, "original_title", 160),
            Text(root, "original_language", 10), certification, directors, cast, trailer, now);
    }

    private static string? SafeProfile(string? path) => path is not null &&
        Regex.IsMatch(path, @"\A/[A-Za-z0-9_-]+\.(jpg|png)\z") ? path : null;
}
