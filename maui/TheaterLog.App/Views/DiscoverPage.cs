using System.Collections.ObjectModel;
using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class DiscoverPage : ClientPage
{
    private readonly CollectionView movies = new() { SelectionMode = SelectionMode.Single, AutomationId = "SearchResults" };
    private readonly Button more;
    private readonly ObservableCollection<Movie> results = [];
    private readonly Label empty = Ui.Note("Search for a film, open its details, then record a viewing.");
    private string query = "";
    private int page;

    public DiscoverPage(ClientUi ui, LogPage log, Func<Task> openLog) : base(ui, "Discover")
    {
        var search = new SearchBar { Placeholder = "Search movie titles", AutomationId = "MovieSearch" };
        search.SearchButtonPressed += async (_, _) => await RunAsync(async () =>
        {
            var nextQuery = search.Text?.Trim() ?? "";
            var response = await Session.SearchAsync(nextQuery);
            query = nextQuery;
            page = response.Page;
            empty.Text = "No movies found. Try another title.";
            results.Clear();
            foreach (var movie in response.Items) results.Add(movie);
            UpdateResults(response.HasMore);
        });
        movies.EmptyView = empty;
        movies.ItemsSource = results;
        movies.ItemTemplate = new DataTemplate(() =>
        {
            var container = new ContentView();
            container.BindingContextChanged += (_, _) =>
            {
                if (container.BindingContext is Movie movie)
                    container.Content = Ui.MovieRow(movie, movie.Year());
            };
            return container;
        });
        movies.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not Movie movie) return;
            movies.SelectedItem = null;
            await RunAsync(async () =>
            {
                var details = await Session.MovieAsync(movie.Id);
                await Navigation.PushAsync(new MoviePage(ui, details, async () =>
                {
                    log.SelectMovie(details);
                    await Navigation.PopAsync();
                    await openLog();
                }));
            });
        };
        more = Ui.Action("More movies", "MoreMovies", () => RunAsync(async () =>
        {
            var response = await Session.SearchAsync(query, page + 1);
            page = response.Page;
            foreach (var movie in response.Items)
                if (results.All(result => result.Id != movie.Id)) results.Add(movie);
            UpdateResults(response.HasMore);
        }));
        more.IsVisible = false;
        Body.RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        Body.Add(search);
        Body.Add(movies, 0, 1);
        Body.Add(more, 0, 2);
    }

    private void UpdateResults(bool hasMore)
    {
        more.IsVisible = hasMore;
    }
}

internal sealed class MoviePage : ClientPage
{
    public MoviePage(ClientUi ui, Movie movie, Func<Task>? log = null) : base(ui, movie.Title)
    {
        var poster = Ui.Poster(movie, 200, 300);
        var children = new List<View>
        {
            poster, Ui.Heading(movie.Title),
            Ui.Note(string.Join(" | ", new[] { movie.Year(), movie.Runtime is { } minutes ? $"{minutes} min" : null }
                .Where(s => s is not null))),
            new Label { Text = movie.Overview },
            Ui.Note(movie.Genres is null ? "" : string.Join(", ", movie.Genres))
        };
        if (log is not null) children.Add(Ui.Action("Log a viewing", "LogMovie", () => RunAsync(log)));
        children.Add(Ui.Note("Movie information and artwork provided by TMDB. This product is not endorsed or certified by TMDB."));
        Form(children.ToArray());
    }
}
