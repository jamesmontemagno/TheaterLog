using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public sealed class DiscoverPage(SessionHost host) : BrowsePage(host, logging: false);

public sealed class LogPage(SessionHost host) : BrowsePage(host, logging: true);

/// <summary>
/// Film search shared by Discover and Log. Empty queries show upcoming releases, recent results or (in Log) the
/// wishlist; typed queries show cached matches immediately, then debounced network results.
/// </summary>
public abstract class BrowsePage : DestinationPage
{
    private const double MinimumColumn = 140;
    private readonly bool logging;
    private readonly Entry query;
    private readonly ImageButton clear;
    private readonly SegmentedControl sections = new("Upcoming", "Recent Searches");
    private readonly VerticalStackLayout intro;
    private readonly Label heading = Ui.Overline("");
    private readonly HorizontalStackLayout messageRow;
    private readonly Label message = Ui.Secondary(null, TextRole.BodySmall);
    private readonly HorizontalStackLayout finding;
    private readonly ContentView empty = new();
    private readonly Button more;
    private readonly CollectionView grid;
    private readonly GridItemsLayout layout = new(2, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 16, VerticalItemSpacing = 4 };
    private readonly ObservableCollection<Movie> results = [];
    private CancellationTokenSource? request;
    private int page = 1;
    private bool hasMore;
    private bool loading;
    private bool savedFallback;

    protected BrowsePage(SessionHost host, bool logging) : base(host, logging ? "Log" : "Discover")
    {
        this.logging = logging;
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
        if (logging) intro.Add(Ui.Secondary("Choose a saved film or search for a title. Every log creates a separate cinema visit.", TextRole.BodyLarge));
        else intro.Add(sections);

        messageRow = new HorizontalStackLayout { Spacing = 8, Children = { Icons.Glyph(Icons.Info, Palette.OnSurfaceVariant, 18), message } };
        message.MaximumWidthRequest = 1000;
        finding = new HorizontalStackLayout
        {
            Spacing = 12,
            HorizontalOptions = LayoutOptions.Center,
            Children = { new ActivityIndicator { IsRunning = true, WidthRequest = 20, HeightRequest = 20 }, Ui.Secondary("Finding films…") }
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
            StrokeShape = new RoundRectangle { CornerRadius = 28 },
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

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (results.Count == 0 && !loading) Search();
    }

    protected override void Render(SessionState state)
    {
        if (Term.Length == 0 && (logging || ShowingRecent)) Replace(Saved(state));
        UpdateChrome();
    }

    private IReadOnlyList<Movie> Saved(SessionState state) =>
        (logging ? state.Wishlist : state.RecentResults).Select(state.MovieOrPlaceholder).ToList();

    private async void Search()
    {
        request?.Cancel();
        var cancel = request = new CancellationTokenSource();
        var term = Term;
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

    private void Replace(IReadOnlyList<Movie> movies)
    {
        if (results.Select(m => m.Id).SequenceEqual(movies.Select(m => m.Id)) && results.SequenceEqual(movies)) return;
        results.Clear();
        foreach (var movie in movies) results.Add(movie);
    }

    private void UpdateChrome()
    {
        var term = Term;
        intro.IsVisible = term.Length == 0;
        heading.Text = logging ? "ON YOUR RADAR"
            : term.Length > 0 ? "RESULTS"
            : ShowingRecent ? "RECENT SEARCH RESULTS"
            : Host.IsDemo ? "SAMPLE FILMS"
            : savedFallback ? "SAVED FILMS" : "UPCOMING IN THEATERS";
        heading.IsVisible = term.Length == 0 || results.Count > 0;
        messageRow.IsVisible = message.Text is not null && (term.Length > 0 || !ShowingRecent);
        finding.IsVisible = loading && results.Count == 0;
        more.IsVisible = hasMore && (term.Length > 0 || !ShowingRecent);
        more.IsEnabled = !loading;
        more.Text = loading ? "Loading…" : "More films";

        View? state = null;
        if (logging && term.Length == 0 && results.Count == 0)
            state = Ui.EmptyState(Icons.Favorite, "Nothing on your radar yet", "Search for a movie, open its details, and tap Wishlist to save it here.");
        else if (!loading && term.Length > 0 && results.Count == 0 && message.Text is null)
            state = Ui.EmptyState(Icons.Search, $"No results for \u201C{term}\u201D", "Check the spelling or try a new search.");
        else if (ShowingRecent && term.Length == 0 && results.Count == 0)
            state = Ui.EmptyState(Icons.History, "No recent searches", "Search for a film to see it here later.");
        empty.Content = state;
        empty.IsVisible = state is not null;
    }

    private static View Column(View view, int column)
    {
        Grid.SetColumn(view, column);
        return view;
    }
}
