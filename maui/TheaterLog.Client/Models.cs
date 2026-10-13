using System.Text.Json.Serialization;

namespace TheaterLog.Client;

public static class MoviePresentation
{
    public static string Year(this Movie movie) =>
        movie.ReleaseDate is { Length: >= 4 } date ? date[..4] : "Unknown year";

    public static string? PosterUrl(this Movie movie) => ImageUrl(movie.PosterPath, "w500");

    public static string? BackdropUrl(this Movie movie) => ImageUrl(movie.BackdropPath, "w1280");

    private static string? ImageUrl(string? path, string size) => path is not null && path.StartsWith('/') &&
        !path.Contains("..") && !path.Contains('?') && !path.Contains('#') && !path.Contains('\\')
        ? $"https://image.tmdb.org/t/p/{size}{path}" : null;
}

public sealed record PendingViewing(string Id, PutViewing Write, Movie Movie);

public sealed class ClientState
{
    public string? IdentityId { get; set; }
    public Group? Group { get; set; }
    public List<Viewing> Diary { get; set; } = [];
    public string? SyncCursor { get; set; }
    public Dictionary<int, Movie> Movies { get; set; } = [];
    public PendingViewing? Pending { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(IdentityResult))]
[JsonSerializable(typeof(Me))]
[JsonSerializable(typeof(Group))]
[JsonSerializable(typeof(Movie))]
[JsonSerializable(typeof(MoviePage))]
[JsonSerializable(typeof(Viewing))]
[JsonSerializable(typeof(Page<Viewing>), TypeInfoPropertyName = "DiaryPage")]
[JsonSerializable(typeof(SyncPage))]
[JsonSerializable(typeof(Page<FeedItem>), TypeInfoPropertyName = "FeedPage")]
[JsonSerializable(typeof(PutViewing))]
[JsonSerializable(typeof(RecoverInput))]
[JsonSerializable(typeof(CreateGroupInput))]
[JsonSerializable(typeof(JoinInput))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(EmptyRequest))]
[JsonSerializable(typeof(ClientState))]
[JsonSerializable(typeof(PendingViewing))]
public partial class ClientJson : JsonSerializerContext;
