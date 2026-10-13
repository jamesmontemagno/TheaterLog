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
        var children = new List<View>
        {
            Header(movie)
        };
        if (log is not null)
            children.Add(Ui.Action("Log a viewing", "LogMovie", () => RunAsync(log), AppIcons.Ticket));
        children.Add(new Label { Text = movie.Overview, LineHeight = 1.25 });
        children.Add(Ui.Note(movie.Genres is null ? "" : string.Join(", ", movie.Genres)));
        children.Add(Ui.Note("Movie information and artwork provided by TMDB. This product is not endorsed or certified by TMDB."));
        Form(children.ToArray());
    }

    private static View Header(Movie movie)
    {
        var backdropUrl = movie.BackdropUrl();
        var header = new Grid
        {
            AutomationId = "MovieHeader", BackgroundColor = Ui.Canvas,
            RowDefinitions = { new(backdropUrl is null ? 0 : 128), new(GridLength.Auto) }
        };
        if (backdropUrl is not null)
        {
            var backdrop = new Image
            {
                Source = backdropUrl, Aspect = Aspect.AspectFill, InputTransparent = true,
                AutomationId = "MovieBackdrop"
            };
            AutomationProperties.SetIsInAccessibleTree(backdrop, false);
            header.Add(backdrop);
            Grid.SetRowSpan(backdrop, 2);
            var scrim = new BoxView
            {
                InputTransparent = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb("#20090A0F"), 0),
                        new GradientStop(Color.FromArgb("#E6090A0F"), 0.38f),
                        new GradientStop(Ui.Canvas, 1)
                    }
                }
            };
            AutomationProperties.SetIsInAccessibleTree(scrim, false);
            header.Add(scrim);
            Grid.SetRowSpan(scrim, 2);
        }
        var identity = new Grid
        {
            ColumnDefinitions = { new(104), new(GridLength.Star) }, ColumnSpacing = 16,
            Padding = new Thickness(0, 16, 0, 8)
        };
        var poster = new Border
        {
            StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = Ui.Poster(movie, 104, 156), VerticalOptions = LayoutOptions.End
        };
        identity.Add(poster);
        var title = Ui.Heading(movie.Title);
        title.Margin = 0;
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        var copy = new VerticalStackLayout
        {
            Spacing = 8, VerticalOptions = LayoutOptions.End,
            Children =
            {
                title,
                Ui.Note(string.Join(" | ", new[] { movie.Year(), movie.Runtime is { } minutes ? $"{minutes} min" : null }
                    .Where(s => s is not null)))
            }
        };
        identity.Add(copy, 1);
        header.Add(identity, 0, 1);
        return header;
    }
}
