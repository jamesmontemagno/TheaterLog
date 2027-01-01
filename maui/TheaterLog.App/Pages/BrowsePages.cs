using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public sealed class DiscoverPage(SessionHost host) : BrowsePage(host, logging: false);

public sealed class LogPage : BrowsePage
{
    public LogPage(SessionHost host) : base(host, logging: true)
    {
        Shell.SetNavBarIsVisible(this, true);
    }
}

/// <summary>
/// Film search shared by Discover and Log. Empty queries show upcoming releases, recent results, Circle Matches (for
/// circle members) or (in Log) the wishlist; typed queries show cached matches immediately, then debounced network results.
/// </summary>
public abstract class BrowsePage : DestinationPage
{
    private const double MinimumColumn = 140;
    private const int MatchesSection = 2;
    private static readonly string[] SoloSections = ["Upcoming", "Searches"];
    private static readonly string[] MemberSections = [.. SoloSections, "Circle Matches"];
    private readonly bool logging;
    private readonly Entry query;
    private readonly ImageButton clear;
    private readonly SegmentedControl sections = new(SoloSections);
    private readonly VerticalStackLayout intro;
    private readonly Button? refreshCrew;
    private readonly Label heading = Ui.Overline("");
    private readonly HorizontalStackLayout messageRow;
    private readonly Label message = Ui.Secondary(null, TextRole.BodySmall);
    private readonly HorizontalStackLayout finding;
    private readonly ActivityIndicator spinner = new() { WidthRequest = 20, HeightRequest = 20 };
    private readonly ContentView empty = new();
    private readonly Button more;
    private readonly CollectionView grid;
    private readonly GridItemsLayout layout = new(2, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 16, VerticalItemSpacing = 4 };
    private readonly ObservableCollection<Movie> results = [];
    private readonly WishlistCrewViewings crewViewings;
    private readonly HashSet<PosterCard> visibleCards = [];
    private bool pageVisible;
    private bool refreshingCrew;
    private bool refreshingCircle;
    private CancellationTokenSource? request;
    private int page = 1;
    private bool hasMore;
    private bool loading;
    private bool savedFallback;
    private readonly List<CircleMatch> matches = [];
    private readonly Dictionary<int, CircleMatch> matchById = [];
    private string? matchCursor;
    private string matchScope = "";
    private bool matchesLoaded;
    private string? matchError;

    protected BrowsePage(SessionHost host, bool logging) : base(host, logging ? "Log" : "Discover")
    {
        this.logging = logging;
        crewViewings = new WishlistCrewViewings(Session);
        crewViewings.Changed += (_, _) => Dispatcher.Dispatch(() => UpdateCrewViewings(State));
        query = new Entry
        {
            Placeholder = logging ? "Search for a title" : "Search movies",
            ReturnType = ReturnType.Search,
            ClearButtonVisibility = ClearButtonVisibility.Never,
            BackgroundColor = Colors.Transparent,
            VerticalOptions = LayoutOptions.Center,
            MaxLength = ClientSession.MaxQueryLength,
            AutomationId = logging ? "LogSearch" : "DiscoverSearch"
        };
        SemanticProperties.SetDescription(query, query.Placeholder);
        query.TextChanged += (_, _) => { clear!.IsVisible = !string.IsNullOrEmpty(query.Text); Search(); };
        query.Completed += (_, _) => query.Unfocus();
        clear = Ui.IconButton(Icons.Close, "Clear search", (_, _) => query.Text = "");
        clear.IsVisible = false;
        sections.SelectionChanged += (_, _) => Search();

        var title = Ui.Text(logging ? "What did you see?" : "Find your next\nbig-screen memory.", TextRole.HeadlineLarge);
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        intro = new VerticalStackLayout { Spacing = 12, Children = { title } };
        if (logging)
        {
            intro.Add(Ui.Secondary("Choose a saved film or search for a title. Every log creates a separate cinema visit.", TextRole.BodyLarge));
            refreshCrew = Ui.Button("Refresh crew viewings", ButtonKind.Text, Icons.Refresh, async (_, _) => await RefreshCrewViewings());
            refreshCrew.AutomationId = "RefreshCrewViewings";
            refreshCrew.HorizontalOptions = LayoutOptions.Start;
            SemanticProperties.SetHint(refreshCrew, "Refreshes circle membership and checks visible wishlist films.");
            intro.Add(refreshCrew);
        }
        else intro.Add(sections);

        messageRow = new HorizontalStackLayout { Spacing = 8, Children = { Icons.Glyph(Icons.Info, Palette.OnSurfaceVariant, 18), message } };
        message.MaximumWidthRequest = 1000;
        finding = new HorizontalStackLayout
        {
            Spacing = 12,
            HorizontalOptions = LayoutOptions.Center,
            Children = { spinner, Ui.Secondary("Finding films…") }
        };
        more = Ui.Button("More films", ButtonKind.Tonal, Icons.ExpandMore, async (_, _) => await LoadMore());
        more.Margin = new Thickness(0, 8, 0, 24);

        grid = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemsLayout = layout,
            ItemsSource = results,
            Margin = new Thickness(Theme.PagePadding, 0),
            Header = new VerticalStackLayout { Spacing = 16, Padding = new Thickness(0, 8, 0, 12), Children = { intro, heading, messageRow, finding, empty } },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new PosterCard();
                card.Clicked += async (_, _) => { if (card.BindingContext is Movie movie) await Nav.OpenMovie(movie); };
                if (logging)
                {
                    card.Loaded += (_, _) => { visibleCards.Add(card); UpdateCrewViewings(State); };
                    card.Unloaded += (_, _) => { visibleCards.Remove(card); UpdateCrewViewings(State); };
                    card.MovieChanged += (_, _) => UpdateCrewViewings(State);
                }
                else
                {
                    card.Loaded += (_, _) => { visibleCards.Add(card); UpdateMatchNote(card); };
                    card.Unloaded += (_, _) => visibleCards.Remove(card);
                    card.MovieChanged += (_, _) => UpdateMatchNote(card);
                }
                return card;
            }),
            Footer = more
        };
        grid.SizeChanged += (_, _) =>
        {
            if (grid.Width <= 0) return;
            var span = Math.Max(2, (int)((grid.Width + layout.HorizontalItemSpacing) / (MinimumColumn + layout.HorizontalItemSpacing)));
            if (span != layout.Span) layout.Span = span;
        };

        var searchIcon = Icons.Glyph(Icons.Search, Palette.OnSurfaceVariant);
        var bar = new Border
        {
            BackgroundColor = Palette.SurfaceHigh,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(28) },
            HeightRequest = 56,
            Padding = new Thickness(16, 0, 4, 0),
            Margin = new Thickness(Theme.PagePadding - 4, 8, Theme.PagePadding - 4, 8),
            Content = new Grid
            {
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
                ColumnSpacing = 12,
                Children = { searchIcon, Column(query, 1), Column(clear, 2) }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => query.Focus();
        bar.GestureRecognizers.Add(tap);

        var body = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        body.Add(bar, 0, 0);
        body.Add(grid, 0, 1);
        Body = body;
    }

    private string Term => query.Text?.Trim() ?? "";

    private bool ShowingRecent => !logging && sections.SelectedIndex == 1;

    private bool ShowingMatches => !logging && sections.SelectedIndex == MatchesSection;

    protected override void OnAppearing()
    {
        pageVisible = true;
        _ = crewViewings.UpdateAsync(State, [], refresh: true);
        base.OnAppearing();
        if (results.Count == 0 && !loading) Search();
    }

    protected override void OnDisappearing()
    {
        pageVisible = false;
        UpdateCrewViewings(State);
        base.OnDisappearing();
    }

    protected override void Render(SessionState state)
    {
        // Losing the circle drops the third segment; the control then moves the selection to Upcoming and reloads.
        if (!logging) sections.SetOptions(CircleMatchPresentation.Scope(state).Length > 0 ? MemberSections : SoloSections);
        if (Term.Length == 0 && (logging || ShowingRecent)) Replace(Saved(state));
        else if (Term.Length == 0 && ShowingMatches)
        {
            if (CircleMatchPresentation.Scope(state) != matchScope) Search();
            else ShowMatches(state);
        }
        UpdateCrewViewings(state);
        UpdateChrome();
    }

    private void UpdateCrewViewings(SessionState state) => _ = UpdateCrewViewingsAsync(state);

    private Task UpdateCrewViewingsAsync(SessionState state, bool refresh = false)
    {
        if (!logging) return Task.CompletedTask;
        var showingWishlist = pageVisible && Term.Length == 0;
        var cards = visibleCards.ToList();
        var pending = crewViewings.UpdateAsync(state, showingWishlist && !refreshingCircle
            ? cards.Select(c => c.BindingContext).OfType<Movie>().Select(m => m.Id).ToList() : [], refresh);
        foreach (var card in cards)
            card.SetCrewViewings(showingWishlist && card.BindingContext is Movie movie ? crewViewings.For(movie.Id) : null);
        return pending;
    }

    private async Task RefreshCrewViewings()
    {
        if (refreshingCrew || State.Sync.IsSyncing || !State.CanEdit || State.Group is null) return;
        refreshingCrew = refreshingCircle = true;
        try
        {
            await Run(async () =>
            {
                try { await Session.SyncAsync(); }
                finally
                {
                    refreshingCircle = false;
                    await UpdateCrewViewingsAsync(State, refresh: true);
                }
            }, refreshCrew, "Refreshing…");
        }
        finally
        {
            refreshingCrew = refreshingCircle = false;
            UpdateChrome();
        }
    }

    private IReadOnlyList<Movie> Saved(SessionState state) =>
        (logging ? state.Wishlist : state.RecentResults).Select(state.MovieOrPlaceholder).ToList();

    private async void Search()
    {
        request?.Cancel();
        var cancel = request = new CancellationTokenSource();
        var term = Term;
        UpdateCrewViewings(State);
        page = 1;
        hasMore = false;
        savedFallback = false;
        message.Text = null;
        if (term.Length == 0 && (logging || ShowingRecent))
        {
            loading = false;
            Replace(Saved(State));
            UpdateChrome();
            return;
        }
        if (term.Length == 0 && ShowingMatches)
        {
            matches.Clear();
            matchById.Clear();
            matchCursor = null;
            matchesLoaded = false;
            matchScope = CircleMatchPresentation.Scope(State);
            Replace([]);
            await LoadMatchesAsync(cancel);
            return;
        }
        try
        {
            Replace(term.Length == 0 ? [] : await Session.CachedSearchAsync(term));
            loading = true;
            UpdateChrome();
            if (term.Length > 0) await Task.Delay(350, cancel.Token);
            var response = term.Length == 0 ? await Session.UpcomingAsync(1, cancel.Token) : await Session.SearchAsync(term, 1, cancel.Token);
            if (cancel.IsCancellationRequested || term != Term) return;
            Replace(term.Length == 0 ? Upcoming(response.Items) : response.Items);
            page = response.Page;
            hasMore = response.HasMore;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (cancel.IsCancellationRequested || term != Term) return;
            if (term.Length == 0)
            {
                Replace(Upcoming(State.Movies.Values.OrderBy(m => m.ReleaseDate)));
                savedFallback = true;
            }
            var text = ClientSession.Describe(error);
            message.Text = results.Count == 0 ? text : $"{(term.Length == 0 ? "Showing saved films" : "Showing saved matches")}. {text}";
        }
        finally
        {
            if (cancel == request)
            {
                loading = false;
                UpdateChrome();
            }
        }
    }

    private async Task LoadMore()
    {
        if (loading) return;
        if (Term.Length == 0 && ShowingMatches)
        {
            if (matchCursor is not null) await LoadMatchesAsync(request ??= new CancellationTokenSource());
            return;
        }
        var cancel = request ??= new CancellationTokenSource();
        var term = Term;
        loading = true;
        UpdateChrome();
        try
        {
            var response = term.Length == 0 ? await Session.UpcomingAsync(page + 1, cancel.Token) : await Session.SearchAsync(term, page + 1, cancel.Token);
            if (cancel.IsCancellationRequested || term != Term) return;
            var known = results.Select(m => m.Id).ToHashSet();
            foreach (var movie in term.Length == 0 ? Upcoming(response.Items) : response.Items)
                if (known.Add(movie.Id)) results.Add(movie);
            page = response.Page;
            hasMore = response.HasMore;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (term == Term) message.Text = ClientSession.Describe(error);
        }
        finally
        {
            if (cancel == request)
            {
                loading = false;
                UpdateChrome();
            }
        }
    }

    private IReadOnlyList<Movie> Upcoming(IEnumerable<Movie> movies) =>
        Host.IsDemo ? movies.ToList() : MovieReleaseDate.FilterCurrentAndUpcoming(movies, DateTimeOffset.Now, TimeZoneInfo.Local);

    /// <summary>Loads the next Circle Matches page (the first when nothing is loaded) for the current circle access.</summary>
    private async Task LoadMatchesAsync(CancellationTokenSource cancel)
    {
        var scope = matchScope;
        loading = true;
        matchError = null;
        message.Text = null;
        UpdateChrome();
        bool Stale() => cancel.IsCancellationRequested || scope != matchScope || scope != CircleMatchPresentation.Scope(State) ||
            !ShowingMatches || Term.Length > 0;
        try
        {
            var page = await Session.CircleMatchesAsync(matchCursor, cancel.Token);
            if (Stale()) return;
            foreach (var match in page?.Items ?? [])
                if (matchById.TryAdd(match.Movie.Id, match)) matches.Add(match);
            matchCursor = page?.NextCursor;
            matchesLoaded = true;
            ShowMatches(State);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (Stale()) return;
            matchError = ClientSession.Describe(error);
            // Keep matches already shown; only an empty list switches to the retry state.
            if (matches.Count > 0) message.Text = $"Couldn't load more matches. {matchError}";
        }
        finally
        {
            if (cancel == request)
            {
                loading = false;
                UpdateChrome();
            }
        }
    }

    private void ShowMatches(SessionState state) =>
        Replace(CircleMatchPresentation.Unlogged(matches, state).Select(match => match.Movie).ToList());

    private void UpdateMatchNote(PosterCard card)
    {
        if (!logging && ShowingMatches && Term.Length == 0 && card.BindingContext is Movie movie &&
            matchById.TryGetValue(movie.Id, out var match))
            card.SetNote(CircleMatchPresentation.Attribution(match), CircleMatchPresentation.AccessibilityText(match));
        else card.SetNote(null, null);
    }

    private void Replace(IReadOnlyList<Movie> movies)
    {
        if (!results.Select(m => m.Id).SequenceEqual(movies.Select(m => m.Id)) || !results.SequenceEqual(movies))
        {
            results.Clear();
            foreach (var movie in movies) results.Add(movie);
        }
        if (!logging) foreach (var card in visibleCards) UpdateMatchNote(card);
    }

    private void UpdateChrome()
    {
        var term = Term;
        intro.IsVisible = term.Length == 0;
        if (refreshCrew is not null)
        {
            refreshCrew.IsVisible = State.Group is not null;
            refreshCrew.IsEnabled = State.CanEdit && !State.Sync.IsSyncing && !refreshingCrew;
        }
        Ui.SetOverline(heading, logging ? "On your radar"
            : ShowingRecent ? "Recent search results"
            : ShowingMatches ? "Rated 4+ by your circle"
            : Host.IsDemo ? "Sample films"
            : savedFallback ? "Saved films" : "Upcoming in theaters");
        heading.IsVisible = term.Length == 0;
        messageRow.IsVisible = message.Text is not null && (term.Length > 0 || !ShowingRecent);
        finding.IsVisible = spinner.IsRunning = loading && results.Count == 0;
        more.IsVisible = term.Length > 0 || (!ShowingRecent && !ShowingMatches) ? hasMore : ShowingMatches && matchCursor is not null;
        more.IsEnabled = !loading;
        more.Text = loading ? "Loading…" : "More films";

        View? state = null;
        if (logging && term.Length == 0 && results.Count == 0)
            state = Ui.EmptyState(Icons.Gift, "Nothing on your radar yet",
                "Search above to find a movie and log a visit. To save one for later, open its details and tap Wishlist.");
        else if (!loading && term.Length > 0 && results.Count == 0 && message.Text is null)
            state = Ui.EmptyState(Icons.Search, $"No results for \u201C{term}\u201D", "Check the spelling or try a new search.");
        else if (ShowingRecent && term.Length == 0 && results.Count == 0)
            state = Ui.EmptyState(Icons.History, "No recent searches", "Search for a film to see it here later.");
        else if (ShowingMatches && term.Length == 0 && results.Count == 0 && !loading && matchError is not null)
            state = Ui.EmptyState(Icons.Info, "Couldn't load circle matches", matchError,
                Ui.Button("Try again", ButtonKind.Tonal, Icons.Refresh, (_, _) => Search()));
        else if (ShowingMatches && term.Length == 0 && results.Count == 0 && !loading && matchesLoaded)
            state = Ui.EmptyState(Icons.Groups, "No circle matches yet",
                "Films someone in your circle rates 4 stars or higher show up here until you log them yourself.");
        empty.Content = state;
        empty.IsVisible = state is not null;
    }

    private static View Column(View view, int column)
    {
        Grid.SetColumn(view, column);
        return view;
    }
}
