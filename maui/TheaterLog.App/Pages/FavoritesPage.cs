using System.Collections.ObjectModel;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>
/// Every favorited movie once, logged or not. Private to this device's identity; opening a movie uses movie details.
/// This is separate from the diary's "Favorites first" sort, which only reorders visits.
/// </summary>
public sealed class FavoritesPage : AppPage
{
    private const double MinimumColumn = 140;
    private readonly GridItemsLayout layout = new(2, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 16, VerticalItemSpacing = 4 };
    private readonly ObservableCollection<Movie> movies = [];
    private readonly HashSet<int> hydrating = [];

    public FavoritesPage(SessionHost host) : base(host, "Favorites")
    {
        var grid = new CollectionView
        {
            AutomationId = "FavoritesList",
            SelectionMode = SelectionMode.None,
            ItemsLayout = layout,
            ItemsSource = movies,
            Margin = new Thickness(Theme.PagePadding, 0),
            Header = new VerticalStackLayout
            {
                Padding = new Thickness(0, 16, 0, 12),
                Children = { Ui.Secondary("Private to you on this device. Favorites aren't shared with your circle.", TextRole.BodyMedium) }
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new PosterCard();
                card.Clicked += async (_, _) => { if (card.BindingContext is Movie movie) await Nav.OpenMovie(movie); };
                return card;
            }),
            EmptyView = Ui.EmptyState(Icons.Favorite, "No Favorites yet",
                "Open any movie and tap Add to Favorites to keep it here, whether or not you've logged a visit."),
            Footer = new VerticalStackLayout { Padding = new Thickness(0, 16, 0, 32), Children = { Ui.Attribution() } }
        };
        grid.SizeChanged += (_, _) =>
        {
            if (grid.Width <= 0) return;
            var span = Math.Max(2, (int)((grid.Width + layout.HorizontalItemSpacing) / (MinimumColumn + layout.HorizontalItemSpacing)));
            if (span != layout.Span) layout.Span = span;
        };
        Body = grid;
    }

    protected override void Render(SessionState state)
    {
        var next = FavoritesPresentation.Movies(state);
        if (!movies.SequenceEqual(next))
        {
            movies.Clear();
            foreach (var movie in next) movies.Add(movie);
        }
        foreach (var movie in next.Where(m => m.IsPlaceholder() && hydrating.Add(m.Id)))
            _ = Hydrate(movie.Id);
    }

    private async Task Hydrate(int movieId)
    {
        // Best effort: the cached placeholder stays visible offline and movie details can retry.
        try { await Session.MovieAsync(movieId); }
        catch (Exception) { }
    }
}
