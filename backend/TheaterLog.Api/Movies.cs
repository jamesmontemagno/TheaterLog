using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TheaterLog;

public interface IMovies
{
    Task<MoviePage> Search(string query, int page);
    Task<MoviePage> Upcoming(int page);
    Task<Movie> Get(int id);
    Task<MovieDetails> Details(int id);
}

public sealed partial class TmdbMovies(HttpClient http, IStore store, Throttle throttle, TimeProvider clock, IAppEvents? events = null) : IMovies
{
    public async Task<MoviePage> Search(string query, int page)
    {
        query = Security.Text(query, 120, true);
        if (page is < 1 or > 500) throw ApiException.Bad("page must be between 1 and 500.");
        var result = await Fetch<SearchResponse>("search_" + Security.Hash(query.ToLowerInvariant() + ":" + page),
            "search/movie?include_adult=false&query=" + Uri.EscapeDataString(query) + "&page=" + page, TimeSpan.FromMinutes(5));
        return new(result.Results.Select(Map).ToArray(), page, page < Math.Min(result.TotalPages, 500));
    }
    public async Task<MoviePage> Upcoming(int page)
    {
        if (page is < 1 or > 500) throw ApiException.Bad("page must be between 1 and 500.");
        var result = await Fetch<SearchResponse>("upcoming_us_" + page,
            "movie/upcoming?region=US&language=en-US&page=" + page, TimeSpan.FromDays(1));
        return new(result.Results.Select(Map).ToArray(), page, page < Math.Min(result.TotalPages, 500));
    }
    public async Task<Movie> Get(int id)
    {
        if (id <= 0) throw ApiException.Bad("movieId must be positive.");
        return Map(await Fetch<TmdbMovie>("movie_" + id, "movie/" + id, TimeSpan.FromHours(6)));
    }
    private async Task<T> Fetch<T>(string key, string path, TimeSpan ttl)
    {
        var cached = await store.Get("movies", key);
        var value = cached?.As<CacheValue>();
        if (value is not null && value.ExpiresAt > clock.GetUtcNow()) return JsonSerializer.Deserialize<T>(value.Json, Json.Options)!;
        await throttle.Check("tmdbUpstream", "global", 100);
        var token = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) throw new ApiException(503, "movies_unavailable", "Movie lookup is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.themoviedb.org/3/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response;
        var span = RequestTrace.Upstream(typeof(T).Name);
        try { response = await http.SendAsync(request); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            RequestTrace.Finish(span, 503);
            throw new ApiException(503, "movies_unavailable", "Movie lookup is temporarily unavailable.");
        }
        RequestTrace.Finish(span, (int)response.StatusCode);
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw ApiException.Missing();
            if (!response.IsSuccessStatusCode) throw new ApiException(503, "movies_unavailable", "Movie lookup is temporarily unavailable.");
            var json = await response.Content.ReadAsStringAsync();
            T result;
            try { result = JsonSerializer.Deserialize<T>(json, Json.Options) ?? throw new JsonException(); }
            catch (JsonException) { throw new ApiException(503, "movies_unavailable", "Movie lookup returned an invalid response."); }
            // Azure Tables limits a string property to 64 KiB of UTF-16 data.
            if (json.Length <= 30000)
                try { await store.Commit("movies", [Write.Put(key, new CacheValue(json, clock.GetUtcNow() + ttl), cached?.ETag)]); }
                catch (ApiException e) when (e.Status == 409) { }
            return result;
        }
    }
    private static Movie Map(TmdbMovie movie) => new(movie.Id, movie.Title ?? "", movie.Overview ?? "",
        DateOnly.TryParseExact(movie.ReleaseDate, "yyyy-MM-dd", out _) ? movie.ReleaseDate : null,
        movie.PosterPath, movie.BackdropPath, movie.Runtime,
        movie.Genres?.Select(genre => genre.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray());
    private sealed record TmdbMovie(int Id, string? Title, string? Overview,
        [property: JsonPropertyName("release_date")] string? ReleaseDate,
        [property: JsonPropertyName("poster_path")] string? PosterPath,
        [property: JsonPropertyName("backdrop_path")] string? BackdropPath,
        [property: JsonPropertyName("runtime")] int? Runtime, TmdbGenre[]? Genres);
    private sealed record TmdbGenre(int Id, string Name);
    private sealed record SearchResponse(TmdbMovie[] Results, [property: JsonPropertyName("total_pages")] int TotalPages);
}
