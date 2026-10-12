using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class DiaryPage : ClientPage
{
    private bool started;

    public DiaryPage(ClientUi ui) : base(ui, "Diary") => Render();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Render();
        if (started) return;
        started = true;
        await RefreshAsync();
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        try
        {
            await Session.RefreshAsync();
            await HydrateMoviesAsync();
        }
        finally { Render(); }
    });

    private async Task HydrateMoviesAsync()
    {
        foreach (var id in Session.State.Diary.Select(v => v.MovieId).Distinct())
            await Session.MovieAsync(id);
    }

    private void Render()
    {
        Body.Clear();
        Body.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        Body.Add(Ui.Heading("Your movie memories"));
        Body.Add(Ui.Action("Refresh diary", "RefreshDiary", RefreshAsync), 0, 1);
        var entries = new CollectionView
        {
            ItemsSource = Session.State.Diary.OrderByDescending(v => v.SeenDate).ToArray(),
            SelectionMode = SelectionMode.Single, AutomationId = "DiaryEntries",
            EmptyView = Ui.Note("No visits loaded yet. Discover a film and log your first viewing, or refresh to load a recovered diary.")
        };
        entries.ItemTemplate = new DataTemplate(() =>
        {
            var container = new ContentView();
            container.BindingContextChanged += (_, _) =>
            {
                if (container.BindingContext is not Viewing entry) return;
                var movie = Session.State.Movies.GetValueOrDefault(entry.MovieId)
                    ?? new Movie(entry.MovieId, $"Movie #{entry.MovieId} (details not loaded)", "", null, null, null);
                var stack = new VerticalStackLayout { Spacing = 6 };
                stack.Add(Ui.MovieRow(movie, Ui.Details(entry.SeenDate, entry.RatingHalfStars, entry.Reaction, entry.Location)));
                stack.Add(Ui.Note(entry.GroupId is null ? "Private" : "Shared when recorded"));
                if (!string.IsNullOrEmpty(entry.Review)) stack.Add(new Label { Text = entry.Review });
                container.Content = stack;
            };
            return container;
        });
        entries.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not Viewing entry) return;
            entries.SelectedItem = null;
            await RunAsync(async () =>
            {
                var movie = await Session.MovieAsync(entry.MovieId);
                await Navigation.PushAsync(new MoviePage(UiContext, movie));
            });
        };
        Body.Add(entries, 0, 2);
        if (Session.DiaryCursor is not null)
            Body.Add(Ui.Action("More visits", "MoreDiary", () => RunAsync(async () =>
            {
                try
                {
                    await Session.LoadMoreDiaryAsync();
                    await HydrateMoviesAsync();
                }
                finally { Render(); }
            })), 0, 3);
    }
}
