using System.Globalization;
using System.Runtime.CompilerServices;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Edge-to-edge film page: backdrop, logging, details and the circle's reactions.</summary>
public sealed class MovieDetailPage : AppPage, IQueryAttributable
{
    private readonly Artwork backdrop = new(0, 56);
    private readonly Artwork poster = Artwork.Poster(null, 114, 14);
    private readonly Label title = Ui.Text(null, TextRole.HeadlineMedium);
    private readonly Label year = Ui.Secondary(null, TextRole.BodyLarge);
    private readonly Button log;
    private readonly Button favorite;
    private readonly Label overview = Ui.Text(null, TextRole.BodyLarge, Palette.OnSurfaceVariant);
    private readonly HorizontalStackLayout seen;
    private readonly Label seenText = Ui.Text(null, TextRole.LabelLarge, Palette.Gold);
    private readonly VerticalStackLayout detailRows = new() { Spacing = 12 };
    private readonly View details;
    private readonly VerticalStackLayout circle = new() { Spacing = 16 };
    private readonly ImageButton wishlist;
    private readonly BoxView bar = new() { Color = Palette.SurfaceLow };
    private readonly Label barTitle = Ui.Text(null, TextRole.TitleLarge);
    private Movie movie = MoviePresentation.Placeholder(0);
    private CancellationTokenSource? loading;
    private string? statsKey;
    private string? statsScope;
    private string? statsContent;
    private MovieStats? stats;
    private readonly ReplyDrafts drafts = new();
    private string? statsMessage;
    private CircleInputs? renderedCircle;
    private readonly VerticalStackLayout extendedRows = new() { Spacing = 12, Padding = new Thickness(16, 0, 16, 16), IsVisible = false };
    private readonly Label extendedChevron = Icons.Glyph(Icons.ExpandMore, Palette.OnSurfaceVariant);
    private readonly PressableView extendedToggle = new(Theme.CardRadius);
    private CachedMovieDetails? extended;
    private string? extendedMessage;
    private string? extendedIdentity;
    private bool extendedOpen;
    private bool extendedLoading;
    private long extendedRequest;
    private readonly VerticalStackLayout wishlistSharing = new() { Spacing = 8 };
    private string? wishlistKey;
    private string? wishlistStateError;
    private string? renderedSharing;
    private string? wishlistRefresh;
    private IReadOnlyList<CircleWishlistChoice>? wishlistChoices;
    private int wishlistRead;
    private long statsRequest;

    public MovieDetailPage(SessionHost host) : base(host, "Movie", showStatus: false)
    {
        Shell.SetNavBarIsVisible(this, false);
        SafeAreaEdges = SafeAreaEdges.None;
        Root.SafeAreaEdges = SafeAreaEdges.None;
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);

        log = Ui.Button("Log a movie viewing", ButtonKind.Filled, Icons.Ticket, async (_, _) => await Nav.OpenEditor(movie));
        log.AutomationId = "LogViewing";
        favorite = Ui.Button("Add to Favorites", ButtonKind.Outlined, Icons.Favorite, async (_, _) => await ToggleFavorite());
        favorite.AutomationId = "ToggleFavorite";
        seen = new HorizontalStackLayout { Spacing = 8, Children = { Icons.Glyph(Icons.CheckCircle, Palette.Gold, 20, filled: true), seenText } };

        details = Ui.Card(detailRows);
        var extendedHeader = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8, Padding = new Thickness(16, 14), MinimumHeightRequest = 56 };
        extendedHeader.Add(extendedChevron, 0);
        extendedHeader.Add(Ui.Text("More details", TextRole.TitleMedium), 1);
        extendedToggle.Body = extendedHeader;
        extendedToggle.AutomationId = "ExtendedDetailsDisclosure";
        SemanticProperties.SetDescription(extendedToggle, "More details, collapsed");
        extendedToggle.Clicked += async (_, _) =>
        {
            SetExtendedOpen(!extendedOpen);
            if (extendedOpen) await LoadExtended();
        };
        var extendedCard = Ui.Card(new VerticalStackLayout { Children = { extendedToggle, extendedRows } }, new Thickness(0));

        var hero = new Grid { HeightRequest = 310 };
        hero.Add(backdrop);
        hero.Add(new BoxView
        {
            Background = new LinearGradientBrush(
                [new GradientStop(Palette.Canvas.WithAlpha(0.35f), 0), new GradientStop(Colors.Transparent, 0.35f), new GradientStop(Palette.Canvas, 1)],
                new Point(0, 0), new Point(0, 1))
        });

        var heading = new Grid { ColumnDefinitions = [new(114), new(GridLength.Star)], ColumnSpacing = 16, Margin = new Thickness(0, -96, 0, 0) };
        heading.Add(poster, 0);
        heading.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.End, Children = { title, year } }, 1);

        var content = new VerticalStackLayout
        {
            Spacing = 20,
            Padding = new Thickness(Theme.PagePadding, 0, Theme.PagePadding, 32),
            Children = { heading, log, favorite, overview, seen, details, extendedCard, circle, wishlistSharing, Ui.Attribution() }
        };
        var scroll = new ScrollView
        {
            SafeAreaEdges = SafeAreaEdges.None,
            Content = new VerticalStackLayout { SafeAreaEdges = SafeAreaEdges.None, Children = { hero, content } }
        };

        var back = Ui.IconButton(Icons.ArrowBack, "Back", async (_, _) => await Nav.Back(), Palette.OnSurface, background: Palette.Canvas.WithAlpha(0.6f));
        wishlist = Ui.IconButton(Icons.Gift, "Save to private wishlist", async (_, _) => await ToggleWishlist(), Palette.OnSurface, background: Palette.Canvas.WithAlpha(0.6f));
        wishlist.AutomationId = "ToggleWishlist";
        barTitle.LineBreakMode = LineBreakMode.TailTruncation;
        barTitle.VerticalOptions = LayoutOptions.Center;
        barTitle.Margin = new Thickness(8, 0);
        barTitle.Opacity = 0;
        AutomationProperties.SetIsInAccessibleTree(barTitle, false);
        var actions = new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container),
            Padding = new Thickness(8, 8),
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            CascadeInputTransparent = false,
            InputTransparent = true
        };
        actions.Add(back, 0);
        actions.Add(barTitle, 1);
        actions.Add(wishlist, 2);

        // Collapsing top app bar: the scrim fades in once the backdrop scrolls under the status bar.
        bar.Opacity = 0;
        bar.InputTransparent = true;
        var chrome = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            VerticalOptions = LayoutOptions.Start,
            CascadeInputTransparent = false,
            InputTransparent = true,
            Children = { bar, actions }
        };
        scroll.Scrolled += (_, e) => SetBarProgress(Math.Clamp((e.ScrollY - 170) / 80, 0, 1));

        var page = new Grid { SafeAreaEdges = SafeAreaEdges.None };
        page.Add(scroll);
        page.Add(chrome);
        Body = page;
        Grid.SetRow(page, 0);
        Grid.SetRowSpan(page, 2);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("movie", out var value) && value is Movie selected)
        {
            ResetExtended();
            movie = Host.State.Movies.TryGetValue(selected.Id, out var cached) && cached.HasDetails() ? cached : selected;
            statsKey = null;
            ShowMovie();
        }
    }

    protected override void OnAppearing()
    {
        wishlistKey = null;
        base.OnAppearing();
        _ = LoadDetails();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        loading?.Cancel();
        loading = null;
        statsKey = null;
        extendedRequest++;
        extendedLoading = false;
        SetExtendedOpen(false);
    }

    protected override void Render(SessionState state)
    {
        if (extendedIdentity != state.IdentityId)
        {
            ResetExtended();
            extendedIdentity = state.IdentityId;
        }
        if (state.Movies.TryGetValue(movie.Id, out var cached) && cached.HasDetails() && cached != movie)
        {
            movie = cached;
            ShowMovie();
        }
        log.IsEnabled = state.CanEdit;
        favorite.IsEnabled = state.CanEdit;
        var isFavorite = state.Favorites.Contains(movie.Id);
        favorite.Text = isFavorite ? "Remove from Favorites" : "Add to Favorites";
        // Filled heart marks the selected state; set after IsEnabled, whose handler resets the image.
        favorite.ImageSource = Icons.Source(Icons.Favorite,
            !state.CanEdit ? Palette.DisabledContent : isFavorite ? Palette.Gold : ButtonStyles.ContentColor(ButtonKind.Outlined), 18, isFavorite);
        var saved = state.Wishlist.Contains(movie.Id);
        wishlist.Source = Icons.Source(Icons.Gift, saved ? Palette.Gold : Palette.OnSurface, 24, saved);
        SemanticProperties.SetDescription(wishlist, saved ? "Remove from private wishlist" : "Save to private wishlist");
        ToolTipProperties.SetText(wishlist, saved ? "On your wishlist" : "Wishlist");
        wishlist.IsEnabled = state.CanEdit;
        RenderWishlistSharing(state);

        var visits = state.Diary.Count(e => e.Value.MovieId == movie.Id && !e.Value.Deleted);
        seen.IsVisible = visits > 0;
        seenText.Text = $"You've seen this {visits} {(visits == 1 ? "time" : "times")}";

        var key = StatsKey(state);
        if (key != statsKey)
        {
            statsKey = key;
            _ = LoadStats(state, key);
        }
        RenderCircle(state);
    }

    private string StatsKey(SessionState state) => string.Join('|', movie.Id, CircleMatchPresentation.Scope(state),
        state.Sync.LastSyncedAt, state.Status, state.IsDemo ? RuntimeHelpers.GetHashCode(state.Feed) : 0);

    private void ShowMovie()
    {
        Title = movie.Title;
        title.Text = movie.Title;
        barTitle.Text = movie.Title;
        year.Text = movie.Year();
        poster.Url = movie.PosterUrl("w342");
        backdrop.Url = movie.BackdropUrl() ?? movie.PosterUrl("w780");
        overview.Text = movie.Overview;
        overview.IsVisible = !string.IsNullOrWhiteSpace(movie.Overview);
        detailRows.Clear();
        if (movie.ReleaseText() is { } release) detailRows.Add(DetailRow("Release date", release));
        if (movie.RuntimeText() is { } runtime) detailRows.Add(DetailRow("Runtime", runtime));
        if (movie.Genres?.Where(g => g.Length > 0).ToList() is { Count: > 0 } genres) detailRows.Add(DetailRow("Genres", string.Join(", ", genres)));
        details.IsVisible = detailRows.Count > 0;
    }

    private void SetBarProgress(double progress)
    {
        if (bar.Opacity == progress) return;
        bar.Opacity = barTitle.Opacity = progress;
        bar.InputTransparent = progress == 0;
    }

    private void ResetExtended()
    {
        extendedRequest++;
        extendedLoading = false;
        extended = null;
        extendedMessage = null;
        extendedRows.Clear();
        SetExtendedOpen(false);
    }

    private void SetExtendedOpen(bool open)
    {
        extendedOpen = open;
        extendedRows.IsVisible = open;
        extendedChevron.Text = open ? Icons.ExpandLess : Icons.ExpandMore;
        SemanticProperties.SetDescription(extendedToggle, open ? "More details, expanded" : "More details, collapsed");
    }

    private async Task LoadExtended()
    {
        if (extendedLoading || movie.Id <= 0) return;
        var id = movie.Id;
        var identityId = State.IdentityId;
        var request = ++extendedRequest;
        extendedLoading = true;
        extendedMessage = null;
        try
        {
            var saved = await Session.CachedDetailsAsync(id);
            if (request != extendedRequest || identityId != State.IdentityId || id != movie.Id) return;
            extended = saved;
            RenderExtended();
            var result = await Session.ExtendedDetailsAsync(id);
            if (request != extendedRequest || identityId != State.IdentityId || id != movie.Id) return;
            extended = result;
        }
        catch (Exception error)
        {
            if (request != extendedRequest || identityId != State.IdentityId || id != movie.Id) return;
            extendedMessage = (extended?.Details is null ? "" : "Showing saved details. ") + ClientSession.Describe(error);
        }
        finally
        {
            if (request == extendedRequest)
            {
                extendedLoading = false;
                RenderExtended();
            }
        }
    }

    private void RenderExtended()
    {
        extendedRows.Clear();
        if (extended?.Details is { } details)
        {
            if (details.Tagline is { } tagline) extendedRows.Add(Ui.Text(tagline, TextRole.BodyLarge, Palette.OnSurfaceVariant));
            if (details.OriginalTitle is { } original) extendedRows.Add(DetailRow("Original title", original));
            if (details.OriginalLanguage is { } language) extendedRows.Add(DetailRow("Original language", language));
            if (details.UsCertification is { } certification) extendedRows.Add(DetailRow("US certification", certification));
            if (details.Directors.Count > 0) extendedRows.Add(DetailRow("Directed by", string.Join(", ", details.Directors)));
            if (details.Cast.Count > 0)
            {
                extendedRows.Add(Ui.Text("Cast", TextRole.TitleMedium));
                foreach (var member in details.Cast)
                    extendedRows.Add(DetailRow(member.Name, member.Character ?? ""));
            }
            if (details.YoutubeTrailerKey is { } key &&
                System.Text.RegularExpressions.Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{11}\z"))
                extendedRows.Add(Ui.Button("Watch trailer on YouTube", ButtonKind.Outlined, Icons.OpenInNew,
                    async (_, _) => await Launcher.Default.OpenAsync(new Uri("https://www.youtube.com/watch?v=" + key))));
            if (details.Tagline is null && details.OriginalTitle is null && details.OriginalLanguage is null &&
                details.UsCertification is null && details.Directors.Count == 0 && details.Cast.Count == 0 &&
                details.YoutubeTrailerKey is null)
                extendedRows.Add(Ui.Secondary("No additional details are available for this movie."));
        }
        if (extended?.Unavailable == true) extendedRows.Add(Ui.Secondary("Additional details are unavailable."));
        if (extendedLoading) extendedRows.Add(Ui.Secondary(extended?.Details is null ? "Loading details..." : "Updating saved details..."));
        if (extendedMessage is { } message)
        {
            extendedRows.Add(Ui.Secondary(message));
            var retry = Ui.Button("Retry loading details", ButtonKind.Outlined, Icons.Refresh, async (_, _) => await LoadExtended());
            retry.AutomationId = "RetryExtendedDetails";
            retry.IsEnabled = !extendedLoading;
            extendedRows.Add(retry);
        }
    }

    private async Task LoadDetails()
    {
        if (movie.Id == 0 || movie.HasDetails()) return;
        loading?.Cancel();
        var cancel = loading = new CancellationTokenSource();
        try
        {
            if (await Session.MovieAsync(movie.Id, cancel.Token) is { } full && !cancel.IsCancellationRequested && full.Id == movie.Id)
            {
                movie = full;
                ShowMovie();
            }
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            // Details are optional; the cached summary stays on screen.
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Background syncs refresh the stats in place: the current reviews stay on screen until new data arrives, and the
    /// cards are only rebuilt when the server's answer actually changed.
    /// </summary>
    private async Task LoadStats(SessionState state, string key)
    {
        var request = ++statsRequest;
        var scope = $"{movie.Id}|{CircleMatchPresentation.Scope(state)}";
        if (scope != statsScope)
        {
            statsScope = scope;
            stats = null;
            statsContent = null;
            statsMessage = null;
        }
        if (state.Group is null || !state.CanEdit)
        {
            stats = null;
            statsContent = null;
            statsMessage = null;
            RenderCircle(state);
            return;
        }
        try
        {
            var result = await Session.StatsAsync(movie.Id);
            if (key != statsKey || request != statsRequest || key != StatsKey(State)) return;
            var content = result is null ? null : System.Text.Json.JsonSerializer.Serialize(result, ClientJson.Default.MovieStats);
            if (content is null || content != statsContent)
            {
                stats = result;
                statsContent = content;
            }
            statsMessage = null;
        }
        catch (Exception error)
        {
            if (key != statsKey || request != statsRequest || key != StatsKey(State)) return;
            // A failed background refresh keeps the reviews already shown.
            if (stats is null)
                statsMessage = State.Sync.IsOnline ? ClientSession.Describe(error) : "Connect to see current circle statistics.";
        }
        RenderCircle(State);
    }

    private void RenderCircle(SessionState state)
    {
        // Every published state change calls Render; rebuilding identical review cards each time makes them flicker.
        var inputs = new CircleInputs(stats, statsMessage, CircleMatchPresentation.Scope(state), state.Group is { } selected ? state.CircleLabel(selected) : null,
            state.IdentityId, stats is null && state.Sync.IsOnline);
        if (renderedCircle == inputs) return;
        renderedCircle = inputs;
        circle.Clear();
        circle.IsVisible = state.Group is not null;
        if (state.Group is not { } group) return;
        circle.Add(Ui.Heading($"In {state.CircleLabel(group)}", TextRole.HeadlineSmall, SemanticHeadingLevel.Level2));
        if (stats is null)
        {
            circle.Add(Ui.Secondary(statsMessage ?? (state.Sync.IsOnline ? "Loading circle reactions…" : "Connect to see current circle statistics."), TextRole.BodyMedium));
            return;
        }
        if (stats.AverageRating is { } average)
        {
            var value = average.ToString("0.0", CultureInfo.CurrentCulture);
            var number = Ui.Text(value, TextRole.Display, Palette.OnSurface);
            number.FontFamily = Fonts.Medium;
            number.FontSize = 46;
            var row = new HorizontalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    number,
                    Ui.Text("★ / 5", TextRole.TitleMedium, Palette.Gold).WithMargin(new Thickness(0, 0, 0, 10)),
                    Ui.Secondary("circle average", TextRole.BodySmall).WithMargin(new Thickness(0, 0, 0, 12))
                }
            };
            foreach (var child in row.Children.OfType<View>())
            {
                child.VerticalOptions = LayoutOptions.End;
                AutomationProperties.SetExcludedWithChildren(child, true);
            }
            AutomationProperties.SetIsInAccessibleTree(row, true);
            SemanticProperties.SetDescription(row, $"Circle average {value} out of 5 stars");
            circle.Add(row);
        }
        else circle.Add(Ui.Secondary("No ratings yet", TextRole.BodyMedium));
        circle.Add(Members("Seen it", Icons.Visibility, stats.Seen));
        circle.Add(Members("Not seen yet", Icons.VisibilityOff, stats.NotSeen));
        foreach (var review in stats.Reviews)
        {
            var card = new FeedCard(expandable: true, () => State.IdentityId, ReactToReview, ReplyToReview, DeleteReviewReply, drafts,
                () => CircleMatchPresentation.Scope(State));
            card.Show(review);
            circle.Add(card);
        }
    }

    /// <summary>Reactions on circle reviews update in place, then settle to the server's list or revert on failure.</summary>
    private async Task ReactToReview(FeedItem review, string kind)
    {
        var scope = CircleMatchPresentation.Scope(State);
        if (stats is null || State.IdentityId is not { } me || statsScope != $"{movie.Id}|{scope}" ||
            !stats.Reviews.Any(item => ReferenceEquals(item, review))) return;
        var name = State.Group?.Members.FirstOrDefault(m => m.IdentityId == me)?.DisplayName ?? "You";
        var original = stats;
        var optimistic = WithReactions(original, review.Id,
            ReactionPresentation.Apply(review.Reactions, me, name, ReactionPresentation.Toggle(review.Reactions, me, kind)));
        stats = optimistic;
        RenderCircle(State);
        IReadOnlyList<FeedReaction>? settled = null;
        await Run(async () => settled = await Session.ReactAsync(review, kind));
        if (!ReferenceEquals(stats, optimistic) || scope != CircleMatchPresentation.Scope(State)) return;
        stats = settled is null ? original : WithReactions(optimistic, review.Id, settled);
        RenderCircle(State);
    }

    private static MovieStats WithReactions(MovieStats value, string reviewId, IReadOnlyList<FeedReaction> reactions) =>
        value with { Reviews = value.Reviews.Select(r => r.Id == reviewId ? r with { Reactions = reactions } : r).ToList() };

    /// <summary>Replies on circle reviews appear in place, then settle to the server's thread or are withdrawn on failure.</summary>
    private Task<bool> ReplyToReview(FeedItem review, string text, string commentId)
    {
        var me = State.IdentityId ?? "";
        var name = State.Group?.Members.FirstOrDefault(m => m.IdentityId == me)?.DisplayName ?? "You";
        var pending = new FeedComment(commentId, me, name, text, DateTimeOffset.UtcNow);
        return UpdateReplies(review, CommentPresentation.Insert(review.Comments, pending), () => Session.CommentAsync(review, text, commentId));
    }

    private Task<bool> DeleteReviewReply(FeedItem review, FeedComment comment) =>
        UpdateReplies(review, CommentPresentation.Remove(review.Comments, comment.Id), () => Session.DeleteCommentAsync(review, comment));

    private async Task<bool> UpdateReplies(FeedItem review, IReadOnlyList<FeedComment> shown, Func<Task<IReadOnlyList<FeedComment>>> send)
    {
        var scope = CircleMatchPresentation.Scope(State);
        if (stats is null || State.IdentityId is null || statsScope != $"{movie.Id}|{scope}" ||
            !stats.Reviews.Any(item => ReferenceEquals(item, review))) return false;
        var original = stats;
        var optimistic = WithComments(original, review.Id, shown);
        stats = optimistic;
        RenderCircle(State);
        IReadOnlyList<FeedComment>? settled = null;
        var stored = await Run(async () => settled = await send());
        if (ReferenceEquals(stats, optimistic) && scope == CircleMatchPresentation.Scope(State))
        {
            stats = settled is null ? original : WithComments(optimistic, review.Id, settled);
            RenderCircle(State);
        }
        return stored;
    }

    private static MovieStats WithComments(MovieStats value, string reviewId, IReadOnlyList<FeedComment> comments) =>
        value with { Reviews = value.Reviews.Select(r => r.Id == reviewId ? r with { Comments = comments } : r).ToList() };

    /// <summary>What the circle section shows; stats compare by reference because each refresh only swaps them on change.</summary>
    private sealed record CircleInputs(MovieStats? Stats, string? Message, string Group, string? Name, string? IdentityId, bool LoadingOnline)
    {
        public bool Equals(CircleInputs? other) => other is not null && ReferenceEquals(Stats, other.Stats) && Message == other.Message
            && Group == other.Group && Name == other.Name && IdentityId == other.IdentityId && LoadingOnline == other.LoadingOnline;

        public override int GetHashCode() => HashCode.Combine(Message, Group, Name, IdentityId, LoadingOnline);
    }

    private async Task ToggleWishlist()
    {
        var saved = State.Wishlist.Contains(movie.Id);
        if (!await Run(() => Session.ToggleWishlistAsync(movie))) return;
        Toast(saved ? "Removed from your wishlist" : "Saved to your wishlist");
        if (saved || !State.Wishlist.Contains(movie.Id) || State.Groups.Count == 0 || !State.CanEdit) return;
        // Saving stays private unless the user explicitly picks circles to share it with.
        try { await WishlistCirclesPage.ShowAsync(this, Host, movie); }
        catch (Exception error) { await ShowError(error); }
    }

    private void RenderWishlistSharing(SessionState state)
    {
        var key = $"{CircleMatchPresentation.Scope(state)}|{movie.Id}|{string.Join(',', state.Groups.Select(DiaryMath.SharingSignature))}";
        if (wishlistKey != key)
        {
            wishlistKey = key;
            wishlistStateError = null;
            wishlistChoices = null;
            if (state.Groups.Count > 0 && state.CanEdit) _ = LoadWishlistSharing(key, movie.Id);
        }
        // Per-circle states live outside SessionState; re-read them whenever a share may have changed.
        var refresh = $"{key}|{state.PendingWishlistCount}|{state.Sync.LastSyncedAt?.UtcTicks}|{state.Sync.IsOnline}|{state.Sync.IsSyncing}";
        if (refresh != wishlistRefresh && wishlistChoices is not null && state.CanEdit)
        {
            wishlistRefresh = refresh;
            _ = ReadWishlistChoices(key);
        }
        var choices = wishlistChoices;
        var signature = string.Join('|', key, wishlistStateError, state.Sync.IsOnline,
            choices is null ? "" : string.Join(',', choices.Select(c => $"{c.Label}:{c.Shared}:{c.Status}:{c.Error}")));
        if (signature == renderedSharing) return;
        renderedSharing = signature;
        wishlistSharing.Clear();
        if (state.Groups.Count == 0 || !state.CanEdit)
        {
            wishlistSharing.Add(Ui.Secondary("Personal wishlist · Join a circle to share", TextRole.BodyMedium));
            return;
        }
        wishlistSharing.Add(Ui.Overline("Share wishlist movie with"));
        if (choices is null)
        {
            wishlistSharing.Add(Ui.Secondary(wishlistStateError ?? (state.Sync.IsOnline ? "Checking circle sharing…" : "Connect to check circle sharing"),
                TextRole.BodyMedium));
            return;
        }
        if (wishlistStateError is not null) wishlistSharing.Add(Ui.Text(wishlistStateError, TextRole.BodyMedium, Palette.Error));
        var picker = new CirclePicker { AutomationId = "ToggleCircleWishlist" };
        picker.SetOptions(choices.Select(c => new CirclePicker.Option(c.Group.Id, c.Label, c.Status)).ToList());
        picker.Select(choices.Where(c => c.Shared).Select(c => c.Group.Id));
        var target = movie;
        var displayed = choices.Select(c => c.Group).ToList();
        picker.Changed += async (_, _) =>
        {
            var chosen = choices.Where(c => picker.IsSelected(c.Group.Id)).Select(c => c.Group).ToList();
            if (!await Run(() => Session.ShareWishlistAsync(target, chosen, displayed)))
                picker.Select(choices.Where(c => c.Shared).Select(c => c.Group.Id));
            await ReadWishlistChoices(key);
        };
        wishlistSharing.Add(Ui.Card(picker, new Thickness(0, 4)));
        foreach (var choice in choices.Where(c => c.Error is not null))
        {
            var retry = Ui.Button("Retry", ButtonKind.Tonal, Icons.Refresh);
            retry.AutomationId = $"RetryWishlistAction-{choice.Group.Id}";
            SemanticProperties.SetDescription(retry, $"Retry wishlist action for {choice.Label}");
            retry.Clicked += async (_, _) =>
            {
                await Run(() => Session.RetryWishlistAsync(target.Id, choice.Group), retry);
                await ReadWishlistChoices(key);
            };
            wishlistSharing.Add(new VerticalStackLayout
            {
                Spacing = 8,
                Children = { Ui.Text($"{choice.Label}: {choice.Error}", TextRole.BodyMedium, Palette.Error), retry }
            });
        }
        wishlistSharing.Add(Ui.Secondary("Your personal wishlist stays private. Removing a share takes effect after confirmation; other devices may keep downloaded copies until reconnecting.", TextRole.BodySmall));
    }

    private async Task LoadWishlistSharing(string key, int movieId)
    {
        try { await Session.LoadWishlistStateAsync(movieId, allCircles: true); }
        catch (Exception error)
        {
            if (wishlistKey != key) return;
            wishlistStateError = ClientSession.Describe(error);
        }
        await ReadWishlistChoices(key);
    }

    private async Task ReadWishlistChoices(string key)
    {
        if (wishlistKey != key) return;
        var read = ++wishlistRead;
        try
        {
            var choices = await Session.WishlistCirclesAsync(movie.Id);
            if (wishlistKey != key || read != wishlistRead) return;
            wishlistChoices = choices;
        }
        catch (Exception error)
        {
            if (wishlistKey != key || read != wishlistRead) return;
            wishlistStateError = ClientSession.Describe(error);
        }
        RenderWishlistSharing(State);
    }

    private async Task ToggleFavorite()
    {
        var saved = State.Favorites.Contains(movie.Id);
        if (await Run(() => Session.ToggleFavoriteAsync(movie)))
            Toast(saved ? "Removed from Favorites" : "Added to Favorites");
    }

    /// <summary>White label on the left, secondary value on the right; long text wraps instead of clipping.</summary>
    private static View DetailRow(string label, string value)
    {
        var name = Ui.Text(label, TextRole.BodyLarge, Palette.OnSurface);
        name.LineBreakMode = LineBreakMode.WordWrap;
        var detail = Ui.Text(value, TextRole.BodyLarge, Palette.OnSurfaceVariant);
        detail.LineBreakMode = LineBreakMode.WordWrap;
        detail.HorizontalTextAlignment = TextAlignment.End;
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(new GridLength(1.5, GridUnitType.Star))], ColumnSpacing = 16 };
        row.Add(name, 0);
        row.Add(detail, 1);
        AutomationProperties.SetExcludedWithChildren(row, true);
        AutomationProperties.SetIsInAccessibleTree(row, true);
        SemanticProperties.SetDescription(row, string.IsNullOrEmpty(value) ? label : $"{label}: {value}");
        return row;
    }

    private static View Members(string title, string glyph, IReadOnlyList<Member> members)
    {
        var header = new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { Icons.Glyph(glyph, Palette.Gold, 18), Ui.Text($"{title} · {members.Count}", TextRole.TitleSmall) }
        };
        SemanticProperties.SetHeadingLevel(header, SemanticHeadingLevel.Level3);
        var names = members.Count == 0 ? "No one yet" : string.Join(", ", members.Select(m => m.DisplayName));
        return new VerticalStackLayout { Spacing = 6, Children = { header, Ui.Secondary(names, TextRole.BodyMedium) } };
    }
}
