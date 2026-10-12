namespace TheaterLog.Client;

public interface IIdentityVault
{
    Task<IdentityResult?> LoadAsync();
    Task SaveAsync(IdentityResult identity);
}

public interface IStateStore
{
    Task<ClientState?> LoadAsync();
    Task SaveAsync(ClientState state);
}

public sealed class ClientSession(ApiClient api, IIdentityVault vault, IStateStore store)
{
    public IdentityResult? Identity { get; private set; }
    public ClientState State { get; private set; } = new();
    public List<FeedItem> Feed { get; private set; } = [];
    public string? DiaryCursor { get; private set; }
    public string? FeedCursor { get; private set; }

    public async Task InitializeAsync()
    {
        Identity = await vault.LoadAsync();
        api.Credential = Identity?.Credential;
        var cached = await store.LoadAsync();
        State = Identity is not null && cached?.IdentityId == Identity.IdentityId
            ? cached : new ClientState { IdentityId = Identity?.IdentityId };
        await store.SaveAsync(State);
    }

    public async Task AuthenticateAsync(string? recoveryCode = null)
    {
        if (Identity is not null) throw new InvalidOperationException("An identity is already active.");
        var identity = recoveryCode is null
            ? await api.PostAsync("identity", new EmptyRequest(), ClientJson.Default.EmptyRequest, ClientJson.Default.IdentityResult)
            : await api.PostAsync("identity/recover", new RecoverInput(recoveryCode.Trim()),
                ClientJson.Default.RecoverInput, ClientJson.Default.IdentityResult);
        // Commit all secrets together before adopting any private data.
        await vault.SaveAsync(identity);
        Identity = identity;
        api.Credential = identity.Credential;
        State = new ClientState { IdentityId = identity.IdentityId };
        Feed = [];
        DiaryCursor = FeedCursor = null;
        await store.SaveAsync(State);
    }

    public async Task RefreshAsync()
    {
        RequireIdentity();
        Feed = [];
        FeedCursor = null;
        var me = await api.GetAsync("me", ClientJson.Default.Me);
        if (me.IdentityId != Identity!.IdentityId)
            throw new InvalidDataException("The server returned a different identity.");
        State.Group = me.Group;
        await store.SaveAsync(State);
        var diary = await api.GetAsync("diary?limit=50", ClientJson.Default.DiaryPage);
        State.Diary = diary.Items.Where(v => !v.Deleted).ToList();
        DiaryCursor = diary.NextCursor;
        await store.SaveAsync(State);
        await RefreshFeedAsync();
    }

    public async Task RefreshFeedAsync()
    {
        Feed = [];
        FeedCursor = null;
        if (State.Group is null) return;
        var page = await api.GetAsync($"groups/{Uri.EscapeDataString(State.Group.Id)}/feed?limit=30",
            ClientJson.Default.FeedPage);
        Feed = page.Items.ToList();
        FeedCursor = page.NextCursor;
    }

    public async Task LoadMoreDiaryAsync()
    {
        if (DiaryCursor is null) return;
        var page = await api.GetAsync($"diary?limit=50&cursor={Uri.EscapeDataString(DiaryCursor)}", ClientJson.Default.DiaryPage);
        State.Diary = State.Diary.Concat(page.Items).Where(v => !v.Deleted).DistinctBy(v => v.Id).ToList();
        DiaryCursor = page.NextCursor;
        await store.SaveAsync(State);
    }

    public async Task LoadMoreFeedAsync()
    {
        if (FeedCursor is null || State.Group is null) return;
        var page = await api.GetAsync($"groups/{Uri.EscapeDataString(State.Group.Id)}/feed?limit=30&cursor={Uri.EscapeDataString(FeedCursor)}",
            ClientJson.Default.FeedPage);
        Feed = Feed.Concat(page.Items).DistinctBy(v => v.Id).ToList();
        FeedCursor = page.NextCursor;
    }

    public Task<MoviePage> SearchAsync(string query, int page = 1)
    {
        RequireIdentity();
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Enter a movie title.");
        return api.GetAsync($"movies/search?q={Uri.EscapeDataString(query.Trim())}&page={page}", ClientJson.Default.MoviePage);
    }

    public async Task<Movie> MovieAsync(int id)
    {
        if (State.Movies.TryGetValue(id, out var cached)) return cached;
        var movie = await api.GetAsync($"movies/{id}", ClientJson.Default.Movie);
        State.Movies[id] = movie;
        await store.SaveAsync(State);
        return movie;
    }

    public async Task CreateGroupAsync(string name, string displayName)
    {
        RequireIdentity();
        State.Group = await api.PostAsync("groups", new CreateGroupInput(name.Trim(), displayName.Trim()),
            ClientJson.Default.CreateGroupInput, ClientJson.Default.Group);
        await store.SaveAsync(State);
        await RefreshFeedAsync();
    }

    public async Task JoinGroupAsync(string code, string displayName)
    {
        RequireIdentity();
        State.Group = await api.PostAsync("groups/join", new JoinInput(code.Trim(), displayName.Trim()),
            ClientJson.Default.JoinInput, ClientJson.Default.Group);
        await store.SaveAsync(State);
        await RefreshFeedAsync();
    }

    public async Task SaveViewingAsync(Movie movie, DateTimeOffset seenDate, int? rating, string? reaction,
        string? review, string? location, bool share)
    {
        RequireIdentity();
        if (State.Pending is not null)
            throw new InvalidOperationException("Retry or discard the pending visit before recording another.");
        if (movie.Id <= 0 || seenDate.Year < 1900 || seenDate > DateTimeOffset.UtcNow.AddDays(1))
            throw new ArgumentException("Choose a valid movie and viewing date.");
        if (rating is < 1 or > 10) throw new ArgumentException("Choose a rating between half a star and five stars.");
        if (reaction is not (null or "amazing" or "liked" or "fine" or "disliked"))
            throw new ArgumentException("Choose a valid reaction.");
        if (review?.Length > 4000 || location?.Length > 160)
            throw new ArgumentException("Reviews can contain 4,000 characters and venues 160 characters.");
        if (share && State.Group is null) throw new InvalidOperationException("Join a circle before sharing.");
        State.Pending = new PendingViewing(Guid.NewGuid().ToString(), new PutViewing(movie.Id, seenDate.ToUniversalTime(),
            rating, reaction, Clean(review), Clean(location), share ? State.Group!.Id : null,
            share ? State.Group!.MembershipId : null, null, Guid.NewGuid().ToString()), movie);
        await store.SaveAsync(State);
        await RetryPendingAsync();
    }

    public async Task RetryPendingAsync()
    {
        RequireIdentity();
        var pending = State.Pending ?? throw new InvalidOperationException("There is no pending visit.");
        await store.SaveAsync(State);
        var result = await api.PutViewingAsync(pending);
        State.Diary.RemoveAll(v => v.Id == result.Id);
        if (!result.Deleted) State.Diary.Insert(0, result);
        State.Movies[pending.Movie.Id] = pending.Movie;
        State.Pending = null;
        await store.SaveAsync(State);
    }

    public async Task DiscardPendingAsync()
    {
        State.Pending = null;
        await store.SaveAsync(State);
    }

    private void RequireIdentity()
    {
        if (Identity is null) throw new InvalidOperationException("Create or recover your diary first.");
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
