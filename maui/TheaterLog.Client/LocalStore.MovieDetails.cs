using SQLite;

namespace TheaterLog.Client;

public sealed record CachedMovieDetails(MovieDetails? Details, bool Unavailable, DateTimeOffset ExpiresAt)
{
    public bool IsFresh(DateTimeOffset now) => ExpiresAt > now;
}

public sealed partial class LocalStore
{
    public static readonly TimeSpan ExtendedDetailsLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan ExtendedDetailsRetention = TimeSpan.FromDays(180);

    public Task<CachedMovieDetails?> MovieDetailsAsync(string identityId, int movieId) =>
        ReadWriteAsync("read-movie-details", db =>
        {
            PruneExpiredDetails(db);
            var row = db.Find<MovieDetailsRow>(Key(identityId, movieId.ToString()));
            if (row is null || row.SchemaVersion != 1) return null;
            row.LastAccessAt = Now();
            db.Update(row);
            return new CachedMovieDetails(row.Json is null ? null : Read(row.Json, ClientJson.Default.MovieDetails),
                row.Unavailable, DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresAt));
        });

    public Task CacheMovieDetailsAsync(string identityId, int movieId, MovieDetails? details) =>
        WriteAsync("cache-movie-details", db =>
        {
            if (details is not null && (details.MovieId != movieId || details.SchemaVersion != 1 ||
                details.Directors is null || details.Cast is null))
                throw new InvalidDataException("Movie details have an unsupported version or movie ID.");
            var key = Key(identityId, movieId.ToString());
            var existing = db.Find<MovieDetailsRow>(key);
            db.InsertOrReplace(new MovieDetailsRow
            {
                Key = key, IdentityId = identityId, MovieId = movieId, SchemaVersion = 1,
                Json = details is null ? existing?.Json : Json(details, ClientJson.Default.MovieDetails),
                FetchedAt = details?.FetchedAt.ToUnixTimeMilliseconds() ?? existing?.FetchedAt ?? Now(),
                ExpiresAt = details is null ? Now() + (long)TimeSpan.FromDays(1).TotalMilliseconds :
                    (details.FetchedAt + ExtendedDetailsLifetime).ToUnixTimeMilliseconds(),
                LastAccessAt = Now(), Unavailable = details is null
            });
            PruneDetails(db, identityId);
        });

    private void PruneExpiredDetails(SQLiteConnection db)
    {
        var cutoff = Now() - (long)ExtendedDetailsRetention.TotalMilliseconds;
        db.Execute("DELETE FROM movie_details WHERE FetchedAt <= ? AND (Unavailable = 0 OR ExpiresAt <= ?)", cutoff, Now());
        db.Execute("UPDATE movie_details SET Json = NULL WHERE Json IS NOT NULL AND FetchedAt <= ?", cutoff);
    }

    private void PruneDetails(SQLiteConnection db, string identityId)
    {
        PruneExpiredDetails(db);
        var protectedIds = db.Query<MovieRef>(
            "SELECT MovieId FROM viewings WHERE IdentityId = ? AND Deleted = 0 " +
            "UNION SELECT MovieId FROM outbox WHERE IdentityId = ? " +
            "UNION SELECT MovieId FROM wishlist WHERE IdentityId = ? " +
            "UNION SELECT MovieId FROM favorites WHERE IdentityId = ? " +
            "UNION SELECT MovieId FROM drafts WHERE IdentityId = ?",
            identityId, identityId, identityId, identityId, identityId).Select(row => row.MovieId).ToHashSet();
        foreach (var row in db.Table<MovieDetailsRow>().Where(row => row.IdentityId == identityId)
            .OrderByDescending(row => row.LastAccessAt).ThenBy(row => row.MovieId).ToList()
            .Where(row => !protectedIds.Contains(row.MovieId)).Skip(MetadataCacheLimit))
            db.Delete<MovieDetailsRow>(row.Key);
    }
}

[Table("movie_details")]
internal sealed class MovieDetailsRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
    public int SchemaVersion { get; set; }
    public string? Json { get; set; }
    public bool Unavailable { get; set; }
    public long FetchedAt { get; set; }
    public long ExpiresAt { get; set; }
    public long LastAccessAt { get; set; }
}
